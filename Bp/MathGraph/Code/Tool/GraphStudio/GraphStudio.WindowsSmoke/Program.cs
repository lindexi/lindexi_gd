using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GraphStudio;

namespace GraphStudio.WindowsSmoke;

internal static class Program
{
    private const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010,
        MiddleDown = 0x0020, MiddleUp = 0x0040, Wheel = 0x0800;
    private static readonly List<string> Results = [];

    [STAThread]
    private static int Main()
    {
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            try
            {
                await PauseAsync();
                var window = (MainWindow)app.MainWindow;
                window.Topmost = true;
                await VerifyAsync(window);
                await VerifyCloseAsync(window);
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Results.Add(error.ToString());
                app.Shutdown(1);
            }
            finally { File.WriteAllLines("ui-results.txt", Results); }
        };
        return app.Run();
    }

    private static async Task VerifyAsync(MainWindow window)
    {
        await PauseAsync();
        var canvas = (FrameworkElement)((Border)window.FindName("CanvasHost")).Child;
        Check("window starts and canvas lays out", window.IsVisible && canvas.ActualWidth > 500);
        var hwnd = new WindowInteropHelper(window).Handle;
        int backdropResult = DwmGetWindowAttribute(hwnd, 38, out int backdrop, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && !SystemParameters.HighContrast)
            Check("DWM reports system Mica backdrop", backdropResult == 0 && backdrop == 2);
        else Results.Add($"Mica not tested on Windows {Environment.OSVersion.Version}; high contrast={SystemParameters.HighContrast}");

        var a = new Point(140, 180);
        var b = new Point(390, 180);
        await ClickAsync(Tool("Vertex"));
        await ClickAsync(canvas, a);
        await ClickAsync(canvas, b);
        Check("continuous vertex placement consumes A and B", Texts(window).Any(text => text.Contains("C、D、E", StringComparison.Ordinal)));

        await ClickAsync(Tool("Select"));
        await VerifyAlignmentAsync(canvas, a);

        await ClickAsync(Tool("Directed"));
        await DragAsync(canvas, a, b);
        await AtAsync(canvas, a);
        SendMouse(LeftDown);
        await AtAsync(canvas, b);
        SendKey(0x1B);
        await PauseAsync();
        SendMouse(LeftUp);
        await PauseAsync();
        await DragAsync(canvas, a, new Point(270, 250));
        await ClickAsync(Tool("Undirected"));
        await DragAsync(canvas, b, a);
        await ClickAsync(Tool("Select"));

        await DragAsync(canvas, new Point(243, 134), new Point(286, 226));
        Check("path-only box selects two edges; Escape/blank release added none", Count(0, 2));
        await ClickAsync(canvas, new Point(265, 190));
        Check("one parallel lane can be selected separately", Count(0, 1));
        await DragAsync(canvas, new Point(93, 120), new Point(421, 229));
        Check("box selects both vertices and edges", Count(2, 2));
        var shift = new Vector(63, 130);
        await DragAsync(canvas, a, a + shift);
        Check("multi-selection is retained during drag", Count(2, 2));
        await AtAsync(canvas, b + shift);
        SendMouse(Wheel, 120);
        await PauseAsync();
        await DragAsync(canvas, new Point(580, 410), new Point(606, 430), RightDown, RightUp);
        Check("right-button pan preserves selection", Count(2, 2));
        await DragAsync(canvas, new Point(580, 410), new Point(554, 390), MiddleDown, MiddleUp);
        Check("middle-button pan preserves selection", Count(2, 2));
        await ClickAsync(canvas, new Point(600, 450));
        await ClickAsync(canvas, b + shift);
        Check("zoom anchor still hits moved second vertex", Count(1, 0));

        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create("ui-canvas.png")) png.Save(stream);

        SendKey(0x2E);
        await PauseAsync();
        await ClickAsync(canvas, new Point(153, 310));
        Check("remaining vertex is present after deleting second vertex", Count(1, 0));
        await DragAsync(canvas, new Point(110, 263), new Point(510, 355));
        Check("deleted vertex leaves no incident edges", Count(1, 0));

        await VerifyObjectsAsync(window, canvas, new Point(153, 310));

        FrameworkElement Tool(string key) => Descendants(window).OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == key);
        bool Count(int vertices, int edges) => Texts(window).Contains($"{vertices} 个顶点 · {edges} 条边");
    }

    private static async Task VerifyObjectsAsync(MainWindow window, FrameworkElement canvas, Point parent)
    {
        FrameworkElement Control(string id) => Descendants(window).OfType<FrameworkElement>()
            .Single(element => AutomationProperties.GetAutomationId(element) == id);

        await ClickAsync(Control("ConvertContainer"));
        await ClickAsync(Control("DashedBorder"));
        Check("container conversion keeps editable border style", ((CheckBox)Control("DashedBorder")).IsChecked == true);

        var outside = new Point(400, 380);
        var inside = parent + new Vector(50, 32);
        await ClickAsync(Control("Vertex"));
        await ClickAsync(canvas, outside);
        await ClickAsync(Control("Select"));
        await DragAsync(canvas, outside, inside);
        await ClickAsync(canvas, parent + new Vector(-126, -78));
        await ClickAsync(canvas, inside);
        Check("closed container hides dropped member", Texts(window).Any(text => text.Contains("接下来：", StringComparison.Ordinal)));
        await ClickAsync(canvas, parent + new Vector(0, 18));
        await ClickAsync(canvas, inside);
        Check("reopening restores dropped member selection", Texts(window).Contains("1 个顶点 · 0 条边"));

        await ClickAsync(Control("TextTool"));
        await ClickAsync(canvas, new Point(475, 290));
        SendKey(0x47);
        SendKey(0x0D);
        await PauseAsync();
        Check("in-place text commits as a document object", Texts(window).Contains("0 个顶点 · 0 条边 · 1 段文本"));
        await ClickAsync(Control("Undo"));
        Check("undo removes newly typed text in one step", !Texts(window).Contains("0 个顶点 · 0 条边 · 1 段文本"));
        await ClickAsync(Control("Redo"));
        await ClickAsync(Control("Select"));
        await ClickAsync(canvas, new Point(480, 300));
        Check("redo restores selectable text", Texts(window).Contains("0 个顶点 · 0 条边 · 1 段文本"));
    }

    private static async Task VerifyAlignmentAsync(FrameworkElement canvas, Point start)
    {
        const ushort leftAlt = 0xA4, rightAlt = 0xA5;
        await AtAsync(canvas, start);
        SendKeyState(leftAlt, 0);
        await PauseAsync();
        SendMouse(LeftDown);
        await PauseAsync();
        await AtAsync(canvas, start + new Vector(20, 4));
        Check("Alt already held at drag start bypasses the guide", !HasHorizontalGuide(canvas, start));
        SendKeyState(leftAlt, 2);
        await PauseAsync();
        Check("releasing Alt with stationary pointer displays snapped guide", HasHorizontalGuide(canvas, start));

        SendKeyState(rightAlt, 1);
        await PauseAsync();
        Check("right Alt clears the guide with stationary pointer", !HasHorizontalGuide(canvas, start));
        SendKeyState(leftAlt, 0);
        SendKeyState(rightAlt, 3);
        await PauseAsync();
        Check("releasing only one Alt leaves snapping bypassed", !HasHorizontalGuide(canvas, start));
        SendKeyState(leftAlt, 2);
        await PauseAsync();
        Check("releasing last Alt resumes snapping", HasHorizontalGuide(canvas, start));
        SendMouse(LeftUp);
        await PauseAsync();
        Check("mouse release removes the guide", !HasHorizontalGuide(canvas, start));
        await DragAsync(canvas, start + new Vector(20, 0), start);
    }

    private static bool HasHorizontalGuide(FrameworkElement canvas, Point start)
    {
        var dpi = VisualTreeHelper.GetDpi(canvas);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(canvas.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(canvas.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var area = new Int32Rect((int)((start.X + 90) * dpi.DpiScaleX), (int)((start.Y - 2) * dpi.DpiScaleY),
            (int)(50 * dpi.DpiScaleX), (int)Math.Ceiling(4 * dpi.DpiScaleY));
        var pixels = new byte[area.Width * area.Height * 4];
        bitmap.CopyPixels(area, pixels, area.Width * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] - pixels[i + 2] > 30 && pixels[i + 1] - pixels[i + 2] > 15) return true;
        return false;
    }

    private static async Task VerifyCloseAsync(MainWindow window)
    {
        var closing = window.Dispatcher.InvokeAsync(window.Close);
        await PauseAsync();
        var prompt = window.OwnedWindows.Cast<Window>().Single(dialog => dialog.IsVisible);
        await ClickAsync(Descendants(prompt).OfType<Button>().Single(button => button.IsCancel));
        await closing;
        Check("cancel keeps the unsaved document open", window.IsVisible);

        closing = window.Dispatcher.InvokeAsync(window.Close);
        await PauseAsync();
        prompt = window.OwnedWindows.Cast<Window>().Single(dialog => dialog.IsVisible);
        await ClickAsync(Descendants(prompt).OfType<Button>().Single(button => !button.IsCancel && !button.IsDefault));
        await closing;
        Check("discard closes the unsaved document", !window.IsVisible);
    }

    private static IEnumerable<string> Texts(DependencyObject root) => Descendants(root).OfType<TextBlock>().Select(text => text.Text);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static Task ClickAsync(FrameworkElement element) => ClickAsync(element, new Point(element.ActualWidth / 2, element.ActualHeight / 2));

    private static async Task ClickAsync(FrameworkElement element, Point point)
    {
        await AtAsync(element, point);
        SendMouse(LeftDown);
        await PauseAsync();
        SendMouse(LeftUp);
        await PauseAsync();
    }

    private static async Task DragAsync(FrameworkElement element, Point from, Point to, uint down = LeftDown, uint up = LeftUp)
    {
        await AtAsync(element, from);
        SendMouse(down);
        await PauseAsync();
        await AtAsync(element, from + (to - from) / 2);
        await AtAsync(element, to);
        SendMouse(up);
        await PauseAsync();
    }

    private static Task AtAsync(FrameworkElement element, Point position)
    {
        var point = element.PointToScreen(position);
        if (!SetCursorPos((int)Math.Round(point.X), (int)Math.Round(point.Y))) throw new InvalidOperationException("SetCursorPos failed");
        return PauseAsync();
    }

    private static Task PauseAsync() => Task.Delay(110);

    private static void Check(string name, bool result)
    {
        if (!result) throw new InvalidOperationException(name);
        Results.Add($"PASS {name}");
    }

    private static void SendMouse(uint flags, uint data = 0)
    {
        var input = new Input { Mouse = new MouseInput { Flags = flags, Data = data } };
        Send(input);
    }

    private static void SendKey(ushort key)
    {
        SendKeyState(key, 0);
        SendKeyState(key, 2);
    }

    private static void SendKeyState(ushort key, uint flags) =>
        Send(new Input { Type = 1, Keyboard = new KeyboardInput { Key = key, Flags = flags } });

    private static void Send(Input input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException($"SendInput failed: {Marshal.GetLastWin32Error()}");
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int size);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(8)] internal MouseInput Mouse;
        [FieldOffset(8)] internal KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal nuint Extra;
    }
}
