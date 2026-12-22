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
        var saved = Path.Combine(root, "example.foldersync");
        new Core.SyncConfiguration("代码仓库备份").Save(saved);
        Core.XmlFile.Write(Path.Combine(root, "Workspace.xml"), new System.Xml.Linq.XElement("Workspace",
            new System.Xml.Linq.XAttribute("Version", 1), new System.Xml.Linq.XAttribute("Width", 240),
            new System.Xml.Linq.XElement("Task", new System.Xml.Linq.XAttribute("File", saved))));
        var window = new MainWindow(Path.Combine(root, "Workspace.xml")) { ShowActivated = false, ShowInTaskbar = false };
        T Get<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.Show();
        try
        {
            await UntilAsync(() => Get<DockPanel>("Page").IsEnabled);
            var open = Get<Button>("OpenTask");
            var tip = new ToolTip { Content = open.ToolTip, PlacementTarget = open, Placement = PlacementMode.Bottom };
            open.ToolTip = tip;
            tip.IsOpen = true;
            try
            {
                await UntilAsync(() => tip.ActualWidth > 0);
                Assert.Equal("打开任务", tip.Content);
                Assert.NotEqual("Segoe Fluent Icons", open.FontFamily.Source);
                Assert.NotEqual("Segoe Fluent Icons", tip.FontFamily.Source);
                await SaveAsync(window, "open-task", tip);
            }
            finally { tip.IsOpen = false; }
            var tasks = Get<ListBox>("Tasks");
            Click("NewTask");
            Get<TextBox>("LeftPath").Text = "D:\\Photos";
            tasks.UpdateLayout();
            var row = (ListBoxItem)tasks.ItemContainerGenerator.ContainerFromIndex(1);
            row.ContextMenu.PlacementTarget = row;
            row.ContextMenu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var rename = (MenuItem)row.ContextMenu.Items[3];
            rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            row.ContextMenu.IsOpen = false;
            Get<TextBox>("NameInput").Text = "照片归档";
            Click("AcceptTask");
            Assert.Equal("照片归档", Get<TextBlock>("TaskTitle").Text);
            var workspace = Path.Combine(root, "Workspace.xml");
            await UntilAsync(() => Core.XmlFile.Read(workspace).Descendants("Name").Any(n => n.Value == "照片归档"));
            var draft = Core.XmlFile.Read(workspace).Elements("Task").Last();
            Assert.Null(draft.Attribute("File"));
            Assert.Equal(@"D:\Photos", Core.SyncConfiguration.FromXml(draft.Element("FolderSync")!).Source);
            Click("NewTask");
            tasks.SelectedIndex = 0;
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
            tasks.SelectedIndex = 1;
            Assert.Equal("D:\\Photos", Get<TextBox>("LeftPath").Text);
            Assert.False(Get<Grid>("Overlay").IsVisible);
            await SaveAsync(window, "switched");
            tasks.SelectedIndex = 0;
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
        await UntilAsync(() => !window.IsVisible);
        var restored = new MainWindow(Path.Combine(root, "Workspace.xml")) { ShowActivated = false, ShowInTaskbar = false };
        restored.Show();
        await UntilAsync(() => restored.IsEnabled && ((Grid)restored.FindName("Shell")).IsEnabled);
        Assert.Equal(3, ((ListBox)restored.FindName("Tasks")).Items.Count);
        Assert.Equal(left, ((TextBox)restored.FindName("LeftPath")).Text);
        Assert.Empty(((TreeView)restored.FindName("Tree")).Items);
        Assert.Empty(Core.SyncConfiguration.Load(saved).Source);
        var list = (ListBox)restored.FindName("Tasks");
        list.UpdateLayout();
        var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        first.ContextMenu.PlacementTarget = first;
        first.ContextMenu.IsOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var taskMenu = first.ContextMenu.Items.OfType<MenuItem>();
        taskMenu.Single(i => Equals(i.Header, "创建计划任务…")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        first.ContextMenu.IsOpen = false;
        var shell = (Grid)restored.FindName("Shell");
        var overlay = shell.Children.OfType<UserControl>().Single();
        await SaveAsync(restored, "schedule");
        Assert.Equal("保存并创建计划", ((Button)overlay.FindName("Create")).Content);
        var repeat = (ComboBox)overlay.FindName("Repeat");
        repeat.SelectedIndex = 1;
        Assert.True(((ComboBox)overlay.FindName("Weekday")).IsVisible);
        repeat.SelectedIndex = 2;
        ((TextBox)overlay.FindName("Amount")).Text = "0";
        ((Button)overlay.FindName("Export")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(((TextBlock)overlay.FindName("Error")).IsVisible);
        repeat.SelectedIndex = 3;
        Assert.False(((Border)overlay.FindName("TimeRow")).IsVisible);
        ((Button)overlay.FindName("Cancel")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.DoesNotContain(overlay, shell.Children.Cast<UIElement>());
        first.ContextMenu.IsOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        taskMenu.Single(i => Equals(i.Header, "从列表移除")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        first.ContextMenu.IsOpen = false;
        await SaveAsync(restored, "remove");
        ((Button)restored.FindName("Discard")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(2, list.Items.Count);
        Assert.True(File.Exists(saved));
        restored.Close();
        await UntilAsync(() => !restored.IsVisible);
        await VerifyStartupAsync(root);
    }

    private static async Task VerifyStartupAsync(string root)
    {
        var workspace = Path.Combine(root, "startup.xml");
        var task = Path.Combine(root, "同步 任务.xml");
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        var copied = Path.Combine(target, "nested", "copy.txt");
        var retained = Path.Combine(target, "retained.txt");
        var sourceFolder = Directory.CreateDirectory(Path.Combine(source, "nested"));
        File.WriteAllText(Path.Combine(sourceFolder.FullName, "copy.txt"), "data");
        File.WriteAllText(retained, "keep");
        new Core.SyncConfiguration("startup", source, target, Excluded: new HashSet<Core.Change> { Core.Change.Delete }).Save(task);
        var opened = new MainWindow(workspace, DotNetCampus.Cli.CommandLine.Parse(new[] { "--task-file", task }).As<StartupOptions>());
        opened.Show();
        await UntilAsync(() => ((Grid)opened.FindName("Shell")).IsEnabled);
        Assert.Single(((ListBox)opened.FindName("Tasks")).Items.Cast<object>());
        Assert.False(File.Exists(copied));
        opened.Close();
        await UntilAsync(() => !opened.IsVisible);

        var options = DotNetCampus.Cli.CommandLine.Parse(new[] { "--auto-sync", "true", "--task-file", task }).As<StartupOptions>();
        var automatic = new MainWindow(workspace, options);
        automatic.Show();
        await UntilAsync(() => ((TextBlock)automatic.FindName("ResultSummary")).IsVisible);
        Assert.Equal("data", File.ReadAllText(copied));
        Assert.Equal("keep", File.ReadAllText(retained));
        Assert.Single(((ListBox)automatic.FindName("Tasks")).Items.Cast<object>());
        automatic.Close();
        await UntilAsync(() => !automatic.IsVisible);

        File.Delete(copied);
        var restored = new MainWindow(workspace);
        restored.Show();
        await UntilAsync(() => ((Grid)restored.FindName("Shell")).IsEnabled);
        Assert.True(((Button)restored.FindName("Compare")).IsEnabled);
        Assert.False(File.Exists(copied));
        restored.Close();
        await UntilAsync(() => !restored.IsVisible);

        var overlappingTask = Path.Combine(root, "overlap.xml");
        new Core.SyncConfiguration("overlap", target, target).Save(overlappingTask);
        var invalidOptions = DotNetCampus.Cli.CommandLine.Parse(new[] { "--auto-sync", "true", "--task-file", overlappingTask }).As<StartupOptions>();
        var invalid = new MainWindow(workspace, invalidOptions);
        invalid.Show();
        await UntilAsync(() => ((TextBlock)invalid.FindName("Status")).Text.Contains("相互包含", StringComparison.Ordinal));
        Assert.Equal("keep", File.ReadAllText(retained));
        invalid.Close();
        await UntilAsync(() => !invalid.IsVisible);
    }

    private static void AssertColumns(Window window)
    {
        var header = (Button)window.FindName("ActionHeader");
        var expected = header.TranslatePoint(default, window).X;
        var origin = ((DockPanel)window.FindName("Page")).TranslatePoint(default, window).X;
        Assert.InRange(expected - origin, 35, 37);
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

    private async Task SaveAsync(Window window, string name, ToolTip? tip = null)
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
            // ToolTip 位于独立的 HWND，按实际屏幕坐标合成到客户区截图。
            if (tip != null)
                drawing.DrawRectangle(new VisualBrush(tip), null, new Rect(view.PointFromScreen(tip.PointToScreen(default)), tip.RenderSize));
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
