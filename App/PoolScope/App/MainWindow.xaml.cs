using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PoolScope;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<Sample> _history = [];
    private readonly Dictionary<string, IReadOnlyList<DriverCandidate>> _driverResults = new(StringComparer.Ordinal);
    private TimeSpan _window = TimeSpan.FromSeconds(30);
    private string _sort = "Bytes";
    private ListSortDirection _direction = ListSortDirection.Descending;
    private bool _refreshing, _sampling, _searchingDrivers;
    private Task _driverSearch = Task.CompletedTask;
    private string? _searchError;
    private PoolKey? _selectedKey;

    public MainWindow()
    {
        InitializeComponent();
        Interval.SelectionChanged += (_, _) => _timer.Interval = TimeSpan.FromSeconds(Interval.SelectedIndex switch { 1 => 2, 2 => 5, _ => 1 });
        _timer.Tick += async (_, _) => await SampleAsync();
        Loaded += async (_, _) =>
        {
            _timer.Start();
            await SampleAsync();
            if (Environment.GetCommandLineArgs() is [_, "--capture"])
            {
                await Task.Delay(TimeSpan.FromSeconds(31));
                Capture("PoolScope.png");
                DetailsTabs.SelectedItem = DriversTab;
                await _driverSearch;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture("PoolScope-Drivers.png");
                Close();
            }
        };
        Closed += (_, _) => _timer.Stop();
        Tags.Columns[2].SortDirection = _direction;
        UpdateHeaders();
    }

    private async void ToggleLive(object sender, RoutedEventArgs e)
    {
        if (Live.IsChecked == true)
        {
            _timer.Start();
            await SampleAsync();
        }
        else
        {
            _timer.Stop();
            UpdateStatus();
        }
    }

    private async Task SampleAsync()
    {
        if (_sampling)
            return;

        _sampling = true;
        try
        {
            var values = await Task.Run(PoolData.Read);
            var now = DateTime.UtcNow;
            _history.Add(new(now, values));
            var cutoff = now.AddMinutes(-30);
            while (_history.Count >= 2 && _history[1].Time <= cutoff)
                _history.RemoveAt(0);

            // Keep one point per five seconds outside the short window to bound memory use.
            var recentCutoff = now.AddSeconds(-35);
            for (var i = _history.Count - 2; i >= 2; i--)
            {
                if (_history[i].Time > recentCutoff)
                    continue;
                if (_history[i - 1].Time.Ticks / (5 * TimeSpan.TicksPerSecond) == _history[i].Time.Ticks / (5 * TimeSpan.TicksPerSecond))
                    _history.RemoveAt(i);
            }

            RefreshRows();
            UpdateStatus();
        }
        catch (InvalidOperationException ex)
        {
            Status.Text = $"采样失败：{ex.Message}";
        }
        catch (Win32Exception ex)
        {
            Status.Text = $"采样失败：{ex.Message}";
        }
        finally
        {
            _sampling = false;
        }
    }

    private void UpdateStatus() => Status.Text = _history.Count == 0 ? "等待采样…" :
        $"{(Live.IsChecked == true ? "最近采样" : "已暂停 · 最近采样")}：{_history[^1].Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}";

    private void FiltersChanged(object sender, RoutedEventArgs e) => RefreshRows();

    private void WindowChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string seconds })
            return;
        _window = TimeSpan.FromSeconds(int.Parse(seconds, CultureInfo.InvariantCulture));
        UpdateHeaders();
        RefreshRows();
    }

    private void UpdateHeaders()
    {
        var label = _window.TotalSeconds == 30 ? "30 秒" : $"{_window.TotalMinutes:0} 分钟";
        DeltaColumn.Header = $"窗口增量（近 {label}）";
        AllocColumn.Header = $"分配增量（近 {label}）";
        FreeColumn.Header = $"释放增量（近 {label}）";
    }

    private void SortTags(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var member = e.Column.SortMemberPath;
        _direction = member == _sort && _direction == ListSortDirection.Ascending
            ? ListSortDirection.Descending : ListSortDirection.Ascending;
        _sort = member;
        foreach (var column in Tags.Columns)
            column.SortDirection = column == e.Column ? _direction : null;
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (_history.Count == 0)
            return;

        var current = _history[^1];
        var cutoff = current.Time - _window;
        var baseline = _history.FindLast(sample => sample.Time <= cutoff) ?? _history[0];
        var filter = PoolFilter.SelectedIndex;
        var search = Search.Text.Trim();
        var rows = new List<PoolRow>();
        foreach (var (key, value) in current.Values)
        {
            if ((filter == 1 && key.Paged) || (filter == 2 && !key.Paged) ||
                !key.Tag.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;

            var old = baseline.Values.GetValueOrDefault(key);
            rows.Add(new(key, value.Bytes, value.Bytes - old.Bytes,
                unchecked(value.Allocs - old.Allocs), unchecked(value.Frees - old.Frees)));
        }

        rows.Sort((a, b) =>
        {
            var order = _sort switch
            {
                "Tag" => StringComparer.OrdinalIgnoreCase.Compare(a.Key.Tag, b.Key.Tag),
                "Pool" => a.Key.Paged.CompareTo(b.Key.Paged),
                "Delta" => a.Delta.CompareTo(b.Delta),
                "Allocs" => a.Allocs.CompareTo(b.Allocs),
                "Frees" => a.Frees.CompareTo(b.Frees),
                _ => a.Bytes.CompareTo(b.Bytes)
            };
            if (order != 0)
                return _direction == ListSortDirection.Ascending ? order : -Math.Sign(order);
            order = StringComparer.Ordinal.Compare(a.Key.Tag, b.Key.Tag);
            return order != 0 ? order : a.Key.Paged.CompareTo(b.Key.Paged);
        });

        _refreshing = true;
        var selected = (Tags.SelectedItem as PoolRow)?.Key;
        Tags.ItemsSource = rows;
        Tags.SelectedItem = rows.Find(row => row.Key == selected) ?? rows.FirstOrDefault();
        _refreshing = false;
        UpdateDetails();
    }

    private void TagChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && _history.Count != 0)
            UpdateDetails();
    }

    private void UpdateDetails()
    {
        var last = _history[^1].Time;
        var row = Tags.SelectedItem as PoolRow;
        var tagChanged = _selectedKey?.Tag != row?.Key.Tag;
        if (tagChanged)
            _searchError = null;
        _selectedKey = row?.Key;
        if (tagChanged && DriversTab.IsSelected)
            StartDriverSearch();
        UpdateDrivers();
        if (row is null)
        {
            SummaryTitle.Text = "未选择标签";
            Summary.Text = "";
            ChartTitle.Text = "池占用趋势";
            Chart.Update([], last.ToLocalTime(), _window);
            return;
        }

        SummaryTitle.Text = $"标签：{row.Key.Tag}";
        Summary.Text = $"池类型：    {row.Pool}\n当前占用：{row.Size}\n窗口增量：{row.DeltaText}\n分配增量：{row.AllocText}\n释放增量：{row.FreeText}";
        ChartTitle.Text = $"{row.Key.Tag} · 池占用趋势";
        var points = _history.Where(sample => sample.Time >= last - _window)
            .Select(sample => (sample.Time.ToLocalTime(), sample.Values.GetValueOrDefault(row.Key).Bytes)).ToArray();
        Chart.Update(points, last.ToLocalTime(), _window);
    }

    private void DetailsTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender) && DriversTab?.IsSelected == true)
            StartDriverSearch();
    }

    private void StartDriverSearch()
    {
        if (!_searchingDrivers && _selectedKey is not null)
            _driverSearch = FindSelectedDriversAsync();
    }

    private async Task FindSelectedDriversAsync()
    {
        _searchingDrivers = true;
        _searchError = null;
        try
        {
            while (DriversTab.IsSelected && _selectedKey is { } key)
            {
                UpdateDrivers();
                try
                {
                    _driverResults[key.Tag] = await Task.Run(() => PoolData.FindDrivers(key.Tag));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Security.SecurityException)
                {
                    if (_selectedKey?.Tag == key.Tag)
                        _searchError = $"查找失败：{ex.Message}";
                }

                if (_selectedKey?.Tag == key.Tag)
                    break;
            }
        }
        finally
        {
            _searchingDrivers = false;
            UpdateDrivers();
        }
    }

    private void UpdateDrivers()
    {
        var tag = _selectedKey?.Tag;
        var results = tag is null ? null : _driverResults.GetValueOrDefault(tag);
        Drivers.ItemsSource = results;
        DriverStatus.Text = tag is null ? "请选择标签" : _searchingDrivers ? "查找中…" : _searchError ?? (results is null
            ? $"标签：{tag}" : $"标签：{tag} · {results.Count} 个候选");
    }

    private void Capture(string fileName)
    {
        var dpi = VisualTreeHelper.GetDpi(Root);
        var width = (int)Math.Ceiling(Root.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(Root.ActualHeight * dpi.DpiScaleY);
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var bounds = new Rect(Root.RenderSize);
            context.DrawRectangle(Background, null, bounds);
            context.DrawRectangle(new VisualBrush(Root), null, bounds);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var output = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "screenshots"));
        using var file = File.Create(Path.Combine(output.FullName, fileName));
        encoder.Save(file);
    }

    private sealed record Sample(DateTime Time, Dictionary<PoolKey, PoolValue> Values);

    private sealed record PoolRow(PoolKey Key, long Bytes, long Delta, uint Allocs, uint Frees)
    {
        public string Tag => Key.Tag;
        public string Pool => Key.Paged ? "分页池" : "非分页池";
        public string Size => FormatBytes(Bytes);
        public string DeltaText => (Delta > 0 ? "+" : "") + FormatBytes(Delta);
        public string AllocText => Allocs.ToString("+#,0;−#,0;0");
        public string FreeText => Frees.ToString("+#,0;−#,0;0");

        private static string FormatBytes(long bytes) => Math.Abs((double)bytes) switch
        {
            >= 1L << 30 => $"{bytes / (double)(1L << 30):N2} GiB",
            >= 1L << 20 => $"{bytes / (double)(1L << 20):N2} MiB",
            >= 1L << 10 => $"{bytes / 1024d:N2} KiB",
            _ => $"{bytes:N0} B"
        };
    }
}
