using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DllNotificationDemo;

public partial class MainWindow : Window
{
    private readonly DllMonitor _monitor;
    private readonly DispatcherTimer _timer;
    private readonly ModuleLog _log;
    private readonly Thread _worker;
    private readonly ConcurrentQueue<(ModuleNotification Notification, string? Result)> _display = new();
    private readonly ConcurrentQueue<ModuleRow> _manualReleases = new();
    private volatile bool _closed;
    private readonly ObservableCollection<ModuleRow> _rows = [];
    private readonly Dictionary<nint, ModuleRow> _active = [];
    private readonly Dictionary<nint, ModuleRow> _snapshotRows = [];
    private readonly string[] _ignoredDirectories =
    [
        AppContext.BaseDirectory,
        RuntimeEnvironment.GetRuntimeDirectory(),
        Path.GetDirectoryName(typeof(Window).Assembly.Location) ?? string.Empty
    ];
    private readonly string _rulesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DllNotificationDemo", "auto-unload.json");
    private volatile HashSet<string> _rules = new(StringComparer.OrdinalIgnoreCase);
    private string? _settingsError;
    private ICollectionView? _view;
    private long _sequence;

    internal MainWindow(DllMonitor monitor)
    {
        _monitor = monitor;
        _log = new ModuleLog(Path.Combine(Path.GetDirectoryName(_rulesPath)!, "logs"));
        InitializeComponent();
        _log.Write("开始监听 DLL 通知");
        LoadRules();
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = item => item is ModuleRow row && MatchesSearch(row);
        Modules.ItemsSource = _view;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
        _timer.Tick += DrainNotifications;
        _worker = new Thread(ProcessNotifications)
        {
            IsBackground = true,
            Name = "DLL notification worker"
        };
        UpdateStatus();
        _timer.Start();
        _worker.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _timer.Stop();
        _monitor.WakeWorker();
        _worker.Join();
        try
        {
            _monitor.Dispose();
        }
        catch (InvalidOperationException ex)
        {
            _log.Write(ex.Message);
            Trace.TraceError(ex.Message);
        }
        finally
        {
            _log.Complete();
        }
        base.OnClosed(e);
    }

    private bool MatchesSearch(ModuleRow row)
    {
        var search = SearchBox.Text.Trim();
        return row.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               row.Path.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => _view?.Refresh();

    private async void PickClickedAsync(object sender, RoutedEventArgs e)
    {
        PickButton.IsEnabled = false;
        try
        {
            var path = await PickFileAsync();
            if (!_closed && path is not null)
                _log.Write($"Pick | {path}");
        }
        catch (SystemException ex) when (ex is COMException or Win32Exception or IOException or InvalidOperationException)
        {
            if (!_closed)
                MessageBox.Show(this, ex.Message, "文件选择失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (!_closed)
                PickButton.IsEnabled = true;
        }
    }

    private static Task<string?> PickFileAsync()
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dialog = new OpenFileDialog();
                result.SetResult(dialog.ShowDialog() == true ? dialog.FileName : null);
            }
            catch (SystemException ex) when (ex is COMException or Win32Exception or IOException or InvalidOperationException)
            {
                result.SetException(ex);
            }
        }) { IsBackground = true, Name = "File picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private void RestartClicked(object sender, RoutedEventArgs e)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            MessageBox.Show(this, "无法获取当前程序的路径。", "重启失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false });
            if (process is null)
            {
                MessageBox.Show(this, "未能启动新实例。", "重启失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, ex.Message, "重启失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Application.Current.Shutdown();
    }

    private void ProcessNotifications()
    {
        while (!_closed)
        {
            while (!_closed && _monitor.TryRead(out var notification))
            {
                var hasAutoUnloadRule = notification.CompletePath && _rules.Contains(notification.Path);
                if (!hasAutoUnloadRule && IsIgnored(notification.Path))
                    continue;

                _log.Write($"{(notification.Loaded ? "加载通知" : "卸载通知")} | 0x{notification.Address:X} | {notification.Name} | {notification.Path}");
                string? result = null;
                if (notification.Loaded && hasAutoUnloadRule && !_closed)
                    result = ReleaseModule(notification.Path, notification.Address, "自动释放");

                _display.Enqueue((notification, result));
            }

            if (!_closed && _manualReleases.TryDequeue(out var row))
            {
                var result = ReleaseModule(row.Path, row.Address, "手动释放");
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () => row.EndUnload(result));
                continue;
            }

            if (!_closed)
                _monitor.WaitForWork();
        }
    }

    private string ReleaseModule(string path, nint address, string trigger)
    {
        _log.Write($"{trigger}开始 | 0x{address:X} | {path}");
        var result = ModuleRelease.Release(path, address);
        _log.Write($"{trigger}结果 | 0x{address:X} | {path} | {result}");
        return result;
    }

    private void DrainNotifications(object? sender, EventArgs e)
    {
        for (var i = 0; i < 256 && _display.TryDequeue(out var item); i++)
        {
            var notification = item.Notification;
            if (_snapshotRows.TryGetValue(notification.Address, out var snapshotRow) &&
                (notification.Loaded || string.Equals(snapshotRow.Path, notification.Path, StringComparison.OrdinalIgnoreCase)))
            {
                _snapshotRows.Remove(notification.Address);
                _rows.Remove(snapshotRow);
            }

            if (!notification.Loaded && _active.TryGetValue(notification.Address, out var existing) &&
                string.Equals(existing.Path, notification.Path, StringComparison.OrdinalIgnoreCase))
            {
                _active.Remove(notification.Address);
                existing.MarkUnloaded();
                continue;
            }

            var row = new ModuleRow(++_sequence, notification,
                notification.CompletePath && _rules.Contains(notification.Path));
            if (notification.Loaded)
            {
                if (_active.TryGetValue(row.Address, out var previous))
                    previous.MarkReplaced();
                _active[row.Address] = row;
                if (item.Result is { } result)
                    row.EndUnload(result);
            }
            _rows.Add(row);
        }

        UpdateStatus();
    }

    private bool IsIgnored(string path) => _ignoredDirectories.Any(directory => directory.Length != 0 &&
        path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private void LoadRules()
    {
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_rulesPath));
            _rules = new HashSet<string>(paths ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (SystemException ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settingsError = $"读取自动释放规则失败：{ex.Message}";
        }
        catch (JsonException ex)
        {
            _settingsError = $"自动释放规则格式无效：{ex.Message}";
        }
    }

    private void AutoUnloadClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ModuleRow row } checkBox)
            return;

        var enabled = checkBox.IsChecked == true;
        var next = new HashSet<string>(_rules, StringComparer.OrdinalIgnoreCase);
        if (enabled)
            next.Add(row.Path);
        else
            next.Remove(row.Path);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_rulesPath)!);
            var tempPath = _rulesPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(next));
            File.Move(tempPath, _rulesPath, overwrite: true);
            _rules = next;
            foreach (var item in _rows.Where(item => item.CanConfigure && string.Equals(item.Path, row.Path, StringComparison.OrdinalIgnoreCase)))
                item.SetAutoUnload(enabled);
            _settingsError = null;
        }
        catch (SystemException ex) when (ex is IOException or UnauthorizedAccessException)
        {
            row.SetAutoUnload(!enabled);
            _settingsError = $"保存自动释放规则失败：{ex.Message}";
        }
        UpdateStatus();
    }

    private async void RefreshAllClickedAsync(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        try
        {
            var snapshot = await Task.Run(ReadModuleSnapshot);
            if (!_closed)
                ApplyModuleSnapshot(snapshot);
        }
        catch (Win32Exception ex)
        {
            if (!_closed)
                MessageBox.Show(this, ex.Message, "刷新模块列表失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (!_closed)
                RefreshButton.IsEnabled = true;
        }
    }

    private static Dictionary<nint, ModuleNotification> ReadModuleSnapshot()
    {
        using var process = Process.GetCurrentProcess();
        var snapshot = new Dictionary<nint, ModuleNotification>();
        foreach (ProcessModule module in process.Modules)
        {
            using (module)
            {
                var address = module.BaseAddress;
                var path = module.FileName;
                snapshot[address] = new ModuleNotification(true, address, (uint)module.ModuleMemorySize,
                    module.ModuleName, path, Path.IsPathFullyQualified(path));
            }
        }
        return snapshot;
    }

    private void ApplyModuleSnapshot(Dictionary<nint, ModuleNotification> snapshot)
    {
        foreach (var (address, row) in _snapshotRows.ToArray())
        {
            if (!snapshot.TryGetValue(address, out var module) ||
                !string.Equals(module.Path, row.Path, StringComparison.OrdinalIgnoreCase))
            {
                _snapshotRows.Remove(address);
                _rows.Remove(row);
            }
        }

        foreach (var (address, module) in snapshot)
        {
            if (_snapshotRows.ContainsKey(address) ||
                (_active.TryGetValue(address, out var active) &&
                 string.Equals(active.Path, module.Path, StringComparison.OrdinalIgnoreCase)))
                continue;

            var row = new ModuleRow(++_sequence, module,
                module.CompletePath && _rules.Contains(module.Path), snapshotOnly: true);
            _snapshotRows.Add(address, row);
            _rows.Add(row);
        }

        var loadedPaths = new HashSet<string>(snapshot.Values.Select(module => module.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            var atOriginalAddress = snapshot.TryGetValue(row.Address, out var module) &&
                                    string.Equals(module.Path, row.Path, StringComparison.OrdinalIgnoreCase);
            row.SetLoadCheckStatus(atOriginalAddress ? "仍在原基址" :
                !row.HasCompletePath ? "路径不完整，无法查询" :
                loadedPaths.Contains(row.Path) ? "已加载，基址不同" : "未加载");
        }
        UpdateStatus();
    }

    private async void RefreshModuleClickedAsync(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ModuleRow row } || row.LoadCheckStatus == "查询中…")
            return;

        if (!row.HasCompletePath)
        {
            row.SetLoadCheckStatus("路径不完整，无法查询");
            return;
        }

        row.SetLoadCheckStatus("查询中…");
        var status = await Task.Run(() => ModuleRelease.CheckLoadState(row.Path, row.Address));
        row.SetLoadCheckStatus(status);
    }

    private void ManualUnloadClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || sender is not Button { DataContext: ModuleRow row } || !row.CanUnload ||
            (!_active.TryGetValue(row.Address, out var active) || active != row) &&
            (!_snapshotRows.TryGetValue(row.Address, out var snapshot) || snapshot != row))
            return;

        row.BeginUnload(automatic: false);
        _manualReleases.Enqueue(row);
        _monitor.WakeWorker();
    }

    private void UpdateStatus()
    {
        Status.Text = $"记录：{_rows.Count}    已丢弃通知：{_monitor.DroppedCount}    自动释放规则：{_rules.Count}（仅对后续加载生效）" +
                      (_settingsError is null ? string.Empty : $"    {_settingsError}") +
                      $"\n日志：{_log.FilePath}" + (_log.Error is { } error ? $"    日志写入失败：{error}" : string.Empty);
    }
}
