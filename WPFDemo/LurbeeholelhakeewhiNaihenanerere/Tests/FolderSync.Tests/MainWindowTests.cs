using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace FolderSync.Tests;

public class MainWindowTests(ITestOutputHelper output)
{
    [Fact]
    public async Task StartSyncShowsConfirmationAndLiveProgress()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        output.WriteLine(root);
        var left = Directory.CreateDirectory(Path.Combine(root, "工作资料")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(root, "本地副本")).FullName;
        File.WriteAllText(Path.Combine(right, "过期清单.csv"), "old");
        File.WriteAllText(Path.Combine(right, "项目说明.txt"), "v1");
        File.WriteAllText(Path.Combine(left, "项目说明.txt"), "version 2");
        foreach (var name in new[] { ".git", ".github", "build", "docs" })
        {
            Directory.CreateDirectory(Path.Combine(left, name));
            Directory.CreateDirectory(Path.Combine(right, name));
        }
        foreach (var name in new[] { ".gitignore", "Directory.Build.props", "Directory.Packages.props", "DotNetCampus.ModelContextProtocol.slnx" })
        {
            var file = Path.Combine(left, name);
            File.WriteAllBytes(file, new byte[7916]);
            File.Copy(file, Path.Combine(right, name));
        }
        Directory.CreateDirectory(Path.Combine(right, ".vs"));
        Directory.CreateDirectory(Path.Combine(right, "artifacts"));
        var docs = Directory.CreateDirectory(Path.Combine(left, "产品设计")).FullName;
        File.WriteAllBytes(Path.Combine(docs, "界面规范.pdf"), new byte[80534]);
        File.WriteAllBytes(Path.Combine(docs, "流程图.png"), new byte[123456]);
        var archive = Directory.CreateDirectory(Path.Combine(left, "资料归档")).FullName;
        for (var i = 0; i < 1200; i++) File.WriteAllText(Path.Combine(archive, $"记录-{i:D4}.txt"), "data");

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var task = dispatcher.InvokeAsync(() => CaptureAsync(root, left, right)).Task.Unwrap();
            task.GetAwaiter().OnCompleted(() =>
            {
                done.TrySetFromTask(task);
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal("version 2", File.ReadAllText(Path.Combine(right, "项目说明.txt")));
        Assert.False(File.Exists(Path.Combine(right, "过期清单.csv")));
    }

    private async Task CaptureAsync(string root, string left, string right)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        await Dispatcher.Yield(DispatcherPriority.Background);
        app.InitializeComponent();
        var window = new MainWindow(Path.Combine(root, "settings.json")) { ShowActivated = false, ShowInTaskbar = false };
        T Get<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.Show();
        try
        {
            await UntilAsync(() => Get<DockPanel>("Page").IsEnabled);
            Get<TextBox>("LeftPath").Text = left;
            Get<TextBox>("RightPath").Text = right;
            Get<ToggleButton>("Settings").IsChecked = true;
            Get<TextBox>("Rules").Text = "*\\缓存\\*\nobj";
            Click("Compare");
            await UntilAsync(() => Get<Button>("Apply").IsEnabled);
            var tree = Get<TreeView>("Tree");
            Get<ToggleButton>("Settings").IsChecked = false;
            tree.UpdateLayout();
            ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(1)).IsSelected = true;
            await SaveAsync(window, "tree");
            AssertColumns(window);
            var selection = Get<CheckBox>("SelectVisible");
            Assert.True(selection.IsChecked);
            var equal = tree.Items.Cast<Core.SyncItem>().First(item => item.Action == Core.Change.Equal);
            equal.Selected = false;
            Assert.Null(selection.IsChecked);
            var menu = Get<Button>("ActionHeader").ContextMenu;
            var hideSame = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, Core.Change.Equal));
            hideSame.IsChecked = false;
            hideSame.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(selection.IsChecked);
            Assert.DoesNotContain(equal, tree.Items.Cast<Core.SyncItem>());
            await SaveAsync(window, "filtered");
            ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Null(selection.IsChecked);
            equal.Selected = true;
            tree.UpdateLayout();
            var folder = tree.Items.Cast<Core.SyncItem>().Single(item => item.Name == "产品设计");
            var container = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(folder);
            container.IsExpanded = true;
            Get<ToggleButton>("Settings").IsChecked = true;
            tree.UpdateLayout();
            var child = (TreeViewItem)container.ItemContainerGenerator.ContainerFromIndex(1);
            child.BringIntoView();
            tree.UpdateLayout();
            await SaveAsync(window, "comparison");
            AssertColumns(window);
            Get<ToggleButton>("Settings").IsChecked = false;
            var width = window.Width;
            window.Width = window.MinWidth;
            await UntilAsync(() => window.ActualWidth <= window.MinWidth + 1);
            await SaveAsync(window, "compact");
            AssertColumns(window);
            window.Width = width;
            Click("Apply");
            Assert.True(Get<Grid>("Overlay").IsVisible);
            await SaveAsync(window, "confirmation");
            Click("ConfirmSync");
            await UntilAsync(() => Get<TextBlock>("CurrentPath").Text.StartsWith(@"资料归档\", StringComparison.Ordinal) && Get<ProgressBar>("Meter").Value > 0);
            Assert.True(Get<StackPanel>("Work").IsVisible);
            await SaveAsync(window, "progress");
            await UntilAsync(() => Get<TextBlock>("ResultSummary").IsVisible);
            Assert.True(Get<Grid>("Overlay").IsVisible);
            await SaveAsync(window, "completed");
            Click("Dismiss");
            Assert.False(Get<Grid>("Overlay").IsVisible);
            Assert.Contains(folder, tree.Items.Cast<Core.SyncItem>());
            Assert.Equal(Core.Change.Equal, folder.Action);
            Assert.DoesNotContain(tree.Items.Cast<Core.SyncItem>(), item => item.Name == "过期清单.csv");
            await SaveAsync(window, "after-sync");
            Assert.True(((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(folder)).IsExpanded);
            Assert.False(Get<Button>("Apply").IsEnabled);
            Assert.True(Get<Button>("Compare").IsEnabled);
            Click("Compare");
            await UntilAsync(() => tree.Items.Count > 0);
            Assert.False(Get<Button>("Apply").IsEnabled);
        }
        finally { window.Close(); }
    }

    private static void AssertColumns(Window window)
    {
        var header = (Button)window.FindName("ActionHeader");
        var expected = header.TranslatePoint(default, window).X;
        Assert.InRange(expected, 59, 61);
        var cells = FindActions(window).ToArray();
        Assert.NotEmpty(cells);
        foreach (var cell in cells)
            Assert.InRange(cell.TranslatePoint(default, window).X, expected - 1, expected + 1);
    }

    private static IEnumerable<TextBlock> FindActions(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock { Name: "RowAction", IsVisible: true } action) yield return action;
            foreach (var descendant in FindActions(child)) yield return descendant;
        }
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (!ready()) await Task.Delay(15, timeout.Token);
    }

    private async Task SaveAsync(Window window, string name)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
        var view = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var bounds = new Rect(view.RenderSize);
            drawing.DrawRectangle(SystemColors.WindowBrush, null, bounds);
            drawing.DrawRectangle(new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null, bounds);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Screenshots"));
        var path = Path.Combine(directory.FullName, name + ".png");
        output.WriteLine(path);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
