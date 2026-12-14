using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

internal static class Program
{
    private const uint WmChar = 0x0102, WmImeStartComposition = 0x010D, WmImeEndComposition = 0x010E;
    private const uint WmImeComposition = 0x010F, WmImeChar = 0x0286;
    private const uint GcsCompStr = 8, GcsResultStr = 0x800;
    private const ushort Space = 0x20, Escape = 0x1B;
    private const string Candidate = "\u5927";

    private enum TargetKind { Edit, TextBox, Custom }

    [STAThread]
    private static int Main(string[] args)
    {
        using var log = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "text-trace.log")) { AutoFlush = true };
        try
        {
            if (args is ["--sandbox-cleanup", var id, var imageName, var originalHash])
            {
                RequireSandbox();
                if (!System.Text.RegularExpressions.Regex.IsMatch(id, "\\AE0[89A-F][0-9A-F]0804\\z") ||
                    !System.Text.RegularExpressions.Regex.IsMatch(imageName, "\\AXX[0-9a-f]{6}\\.ime\\z"))
                {
                    throw new ArgumentException("Expected a temporary layout ID and image name from the trace.");
                }
                using var layouts = OpenLayouts();
                VerifyCleanup(layouts, id, imageName, originalHash, log);
                return 0;
            }
            if (RuntimeInformation.ProcessArchitecture != Architecture.X86)
            {
                throw new PlatformNotSupportedException("Publish and run this trace for win-x86.");
            }
            log.WriteLine($"Process architecture={RuntimeInformation.ProcessArchitecture}");
            if (args.Contains("--sandbox-build"))
            {
                return RunSandboxBuild(log, args.Contains("--isolate"));
            }
            return RunLayout("E0200804", "XiaoXiIme.ime", log, args.Contains("--verify"), args.Contains("--isolate"));
        }
        catch (Exception error)
        {
            log.WriteLine($"STOP {error}");
            return 2;
        }
    }

    private static int RunLayout(string id, string imageName, TextWriter log, bool verify, bool isolate)
    {
        var previous = GetKeyboardLayout(0);
        var layout = LoadKeyboardLayoutW(id, 0);
        var loadError = Marshal.GetLastPInvokeError();
        try
        {
            var file = new StringBuilder(260);
            ImmGetIMEFileNameW(layout, file, (uint)file.Capacity);
            if (layout == 0 || !file.ToString().Equals(imageName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Cannot load {id}: HWND layout=0x{layout:X}, error={loadError}, image='{file}', expected='{imageName}'.");
            }

            var path = Path.Combine(Environment.SystemDirectory, file.ToString());
            using (var image = File.OpenRead(path))
            {
                log.WriteLine($"IME sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image))}");
            }

            var passed = true;
            foreach (var kind in new[] { TargetKind.Custom, TargetKind.Edit, TargetKind.TextBox })
            {
                passed &= Run(kind, "single-space", [Space], layout, log, verify);
                passed &= Run(kind, "two-identical-commits", [Space, Space], layout, log, verify);
                passed &= Run(kind, "cancel", [Escape], layout, log, verify);
            }

            if (isolate)
            {
                Run(TargetKind.Custom, "isolate-ime-char", [Space], layout, log, skip: WmImeChar);
                Run(TargetKind.Custom, "isolate-char", [Space], layout, log, skip: WmChar);
                Run(TargetKind.Custom, "isolate-end", [Space], layout, log, skip: WmImeEndComposition);
                Run(TargetKind.TextBox, "isolate-ime-char", [Space], layout, log, skip: WmImeChar);
                Run(TargetKind.TextBox, "isolate-end", [Space], layout, log, skip: WmImeEndComposition);
            }

            log.WriteLine(!verify ? "TRACE COMPLETE" : passed ? "PASS window verification" : "FAIL window verification");
            return passed ? 0 : 1;
        }
        finally
        {
            if (id != "E0200804" && unchecked((uint)layout) == Convert.ToUInt32(id, 16))
            {
                var restored = GetKeyboardLayout(0) == previous || ActivateKeyboardLayout(previous, 0) != 0;
                var unloaded = UnloadKeyboardLayout(layout);
                log.WriteLine($"CLEANUP layout={id} restored={restored} unloaded={unloaded} error={Marshal.GetLastPInvokeError()}");
            }
        }
    }

    private static int RunSandboxBuild(TextWriter log, bool isolate)
    {
        RequireSandbox();
        using var layouts = OpenLayouts();
        using var template = layouts.OpenSubKey("E0200804") ?? throw new InvalidOperationException("Test layout template unavailable.");
        // Windows can cache an unloaded layout after its registry entry has been removed.
        var id = Enumerable.Range(0x80, 0x7F).Select(value => $"E0{value:X2}0804")
            .First(value => !layouts.GetSubKeyNames().Contains(value, StringComparer.OrdinalIgnoreCase) &&
                ImmGetIMEFileNameW(unchecked((nint)(int)Convert.ToUInt32(value, 16)), new StringBuilder(260), 260) == 0);
        var imageName = $"XX{Guid.NewGuid():N}"[..8] + ".ime";
        var destination = Path.Combine(Environment.SystemDirectory, imageName);
        var originalPath = Path.Combine(Environment.SystemDirectory, "XiaoXiIme.ime");
        var originalHash = HashImage(originalPath);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "XiaoXiIme.ime"), destination);
        log.WriteLine($"REGISTER layout={id} image={imageName} original sha256={originalHash}");
        try
        {
            using (var entry = layouts.CreateSubKey(id))
            {
                foreach (var name in template.GetValueNames())
                {
                    entry.SetValue(name, template.GetValue(name)!, template.GetValueKind(name));
                }
                entry.SetValue("Ime File", imageName);
            }
            return RunLayout(id, imageName, log, verify: true, isolate: isolate);
        }
        finally
        {
            layouts.DeleteSubKey(id, throwOnMissingSubKey: false);
            VerifyCleanup(layouts, id, imageName, originalHash, log);
        }
    }

    private static void RequireSandbox()
    {
        if (!Environment.MachineName.Equals("DESKTOP-6BGIATF", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Changing test layouts is restricted to the dedicated sandbox.");
        }
    }

    private static Microsoft.Win32.RegistryKey OpenLayouts() =>
        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts", writable: true)
        ?? throw new InvalidOperationException("Keyboard layouts unavailable.");

    private static void VerifyCleanup(Microsoft.Win32.RegistryKey layouts, string id, string imageName, string originalHash, TextWriter log)
    {
        using var remaining = layouts.OpenSubKey(id);
        var originalUnchanged = HashImage(Path.Combine(Environment.SystemDirectory, "XiaoXiIme.ime")) == originalHash;
        log.WriteLine($"CLEANUP layout={id} image={imageName} registryRemoved={remaining is null} originalUnchanged={originalUnchanged}");
        if (remaining is not null || !originalUnchanged)
        {
            throw new InvalidOperationException("Temporary layout cleanup verification failed.");
        }
        var destination = Path.Combine(Environment.SystemDirectory, imageName);
        if (File.Exists(destination) && HashImage(destination) != HashImage(Path.Combine(AppContext.BaseDirectory, "XiaoXiIme.ime")))
        {
            throw new InvalidOperationException("Temporary image does not match the test payload.");
        }
        File.Delete(destination);
        log.WriteLine($"CLEANUP imageRemoved={!File.Exists(destination)}");
    }

    private static string HashImage(string path)
    {
        using var image = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image));
    }

    private static bool Run(TargetKind kind, string scenario, ushort[] terminals, nint layout, TextWriter log, bool verify = false, uint skip = 0)
    {
        var lifecycle = new List<uint>();
        var results = new List<string?>();
        var depth = 0;
        var passed = true;
        var native = kind == TargetKind.Edit;
        var box = new TextBox();
        var custom = kind == TargetKind.Custom ? new TextInputSurface(log) : null;
        FrameworkElement input = custom is null ? box : custom;
        var window = new Window { Title = $"Owned IMM32 trace {kind}", Width = 420, Height = 140, Topmost = true };
        if (custom is not null)
        {
            window.Content = custom;
        }
        else if (!native)
        {
            window.Content = box;
            box.TextChanged += (_, _) => log.WriteLine($"WPF TextChanged {JsonSerializer.Serialize(box.Text)}");
            TextCompositionManager.AddPreviewTextInputStartHandler(box, (_, e) => TraceComposition("start", e));
            TextCompositionManager.AddPreviewTextInputUpdateHandler(box, (_, e) => TraceComposition("update", e));
            TextCompositionManager.AddPreviewTextInputHandler(box, (_, e) => TraceComposition("input", e));
        }

        void TraceComposition(string phase, TextCompositionEventArgs e)
        {
            log.WriteLine($"WPF {phase} comp={JsonSerializer.Serialize(e.TextComposition.CompositionText)} result={JsonSerializer.Serialize(e.Text)}");
            if (phase == "input") log.WriteLine(new System.Diagnostics.StackTrace(1));
        }

        log.WriteLine($"BEGIN {kind} {scenario}");
        window.Show();
        var root = new WindowInteropHelper(window).Handle;
        var target = native ? CreateWindowExW(0, "EDIT", "", 0x50800080, 10, 10, 360, 30, root, 0, 0, 0) : root;
        SubclassProc observer = (hwnd, msg, wParam, lParam, _, _) =>
        {
            if (msg is not (WmImeComposition or WmImeStartComposition or WmImeEndComposition or WmImeChar or WmChar))
            {
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }
            var state = ReadIme(hwnd);
            if (msg is WmImeStartComposition or WmImeEndComposition)
            {
                lifecycle.Add(msg);
            }
            if (msg == WmImeComposition && (lParam & GcsResultStr) != 0)
            {
                lifecycle.Add(msg);
                results.Add(state.Result.Text);
            }
            log.WriteLine($"enter depth={depth} msg=0x{msg:X4} w=0x{wParam:X} l=0x{lParam:X} {state}");
            if (msg == skip)
            {
                log.WriteLine($"diagnostic: blocked 0x{msg:X4}");
                return 0;
            }
            depth++;
            try
            {
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }
            finally
            {
                depth--;
                log.WriteLine($"leave depth={depth} msg=0x{msg:X4} {ReadIme(hwnd)}");
            }
        };

        void TraceQueuedCharacter(ref MSG message, ref bool handled)
        {
            if (message.hwnd == target && (uint)message.message is WmChar or WmImeChar)
            {
                log.WriteLine($"queued msg=0x{message.message:X4} w=0x{message.wParam:X} l=0x{message.lParam:X} handled={handled}");
                if ((uint)message.message == skip)
                {
                    log.WriteLine($"diagnostic: blocked queued 0x{skip:X4}");
                    handled = true;
                }
            }
        }

        var subclassed = target != 0 && SetWindowSubclass(target, observer, 1, 0);
        ComponentDispatcher.ThreadFilterMessage += TraceQueuedCharacter;
        nint ownedContext = 0, previousContext = 0;
        var associated = false;
        try
        {
            if (!subclassed)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            window.Activate();
            Pump();
            if (GetForegroundWindow() != root)
            {
                ClickOwnedTarget(target, root);
                Pump();
            }
            if (native) SetFocus(target); else input.Focus();
            if (ActivateKeyboardLayout(layout, 0) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            Pump();
            if (custom is not null)
            {
                ownedContext = ImmCreateContext();
                if (ownedContext == 0) throw new InvalidOperationException("Could not create a HIMC.");
                previousContext = ImmAssociateContext(target, ownedContext);
                associated = true;
                if (!ImmSetOpenStatus(ownedContext, true))
                {
                    throw new InvalidOperationException("Could not open the custom window's HIMC.");
                }
                Pump();
                log.WriteLine($"Custom IME suspended={InputMethod.GetIsInputMethodSuspended(custom)} owned HIMC=0x{ownedContext:X}");
            }

            (string Text, ImeState Ime) Snapshot(string phase)
            {
                var text = new StringBuilder(256);
                if (native) GetWindowTextW(target, text, text.Capacity);
                var value = native ? text.ToString() : custom?.Text ?? box.Text;
                var ime = ReadIme(target);
                log.WriteLine($"{phase} text={JsonSerializer.Serialize(value)} {ime}");
                return (value, ime);
            }

            void Check(bool condition, string detail)
            {
                if (verify && !condition)
                {
                    passed = false;
                    log.WriteLine($"FAIL {detail}");
                }
            }

            void Key(ushort vk)
            {
                if (GetForegroundWindow() != root || GetFocus() != target || (!native && !input.IsKeyboardFocused) || GetKeyboardLayout(0) != layout)
                {
                    throw new InvalidOperationException($"Owned target is not focused or layout is inactive. Foreground=0x{GetForegroundWindow():X}; root=0x{root:X}; focus=0x{GetFocus():X}; target=0x{target:X}.");
                }
                var context = ImmGetContext(target);
                if (context == 0) throw new InvalidOperationException("No HIMC on the owned target.");
                try
                {
                    if (ownedContext != 0 && context != ownedContext)
                    {
                        throw new InvalidOperationException("The custom window lost its owned HIMC.");
                    }
                    if (!ImmGetOpenStatus(context))
                    {
                        throw new InvalidOperationException("The owned target's IME is closed.");
                    }
                }
                finally { ImmReleaseContext(target, context); }
                log.WriteLine($"KEY 0x{vk:X}");
                keybd_event((byte)vk, 0, 0, 0);
                keybd_event((byte)vk, 0, 2, 0);
                Pump();
            }

            Check(Snapshot("before").Text.Length == 0, "The scenario must start with an empty window.");
            var expectedText = "";
            for (var index = 0; index < terminals.Length; index++)
            {
                var round = index + 1;
                lifecycle.Clear();
                results.Clear();
                var textInputsBefore = custom?.NonEmptyTextInputCount ?? 0;
                Key(0x44);
                Key(0x41);
                var (_, preedit) = Snapshot($"round {round} preedit");
                Check(preedit.Composition.Text == "da" && lifecycle.SequenceEqual([WmImeStartComposition]),
                    $"Round {round}: expected an active 'da' composition with no result or end.");

                var terminal = terminals[index];
                Key(terminal);
                var (text, ime) = Snapshot($"round {round} final");
                var committed = terminal == Space;
                if (committed) expectedText += Candidate;
                if (custom is not null)
                {
                    var textInputs = custom.NonEmptyTextInputCount - textInputsBefore;
                    var expectedTextInputs = committed ? 1 : 0;
                    Check(textInputs == expectedTextInputs,
                        $"Round {round}: expected {expectedTextInputs} nonempty TextInput events, got {textInputs}.");
                }
                uint[] expectedLifecycle = committed
                    ? [WmImeStartComposition, WmImeComposition, WmImeEndComposition]
                    : [WmImeStartComposition, WmImeEndComposition];
                Check(lifecycle.SequenceEqual(expectedLifecycle) && results.SequenceEqual(committed ? [Candidate] : []),
                    $"Round {round}: unexpected lifecycle [{string.Join(", ", lifecycle.Select(message => $"0x{message:X4}"))}] or result payloads {JsonSerializer.Serialize(results)}.");
                Check(ime.Composition.ByteCount is 0 or -1, $"Round {round}: preedit was not cleared ({ime}).");
                Check(text == expectedText,
                    $"Round {round}: expected text={JsonSerializer.Serialize(expectedText)}, actual={JsonSerializer.Serialize(text)}.");
            }

            if (verify) log.WriteLine($"{(passed ? "PASS" : "FAIL")} {kind} {scenario}");
            return passed;
        }
        finally
        {
            ComponentDispatcher.ThreadFilterMessage -= TraceQueuedCharacter;
            if (subclassed) RemoveWindowSubclass(target, observer, 1);
            if (associated) ImmAssociateContext(target, previousContext);
            window.Close();
            if (ownedContext != 0 && !ImmDestroyContext(ownedContext))
            {
                throw new InvalidOperationException("Could not destroy the custom window's HIMC.");
            }
            GC.KeepAlive(observer);
        }
    }

    private sealed class TextInputSurface : FrameworkElement
    {
        private readonly TextWriter _log;
        private readonly StringBuilder _text = new();

        internal TextInputSurface(TextWriter log)
        {
            _log = log;
            Focusable = true;
            InputMethod.SetIsInputMethodSuspended(this, true);
        }

        internal string Text => _text.ToString();
        internal int NonEmptyTextInputCount { get; private set; }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            _text.Append(e.Text);
            if (!string.IsNullOrEmpty(e.Text)) NonEmptyTextInputCount++;
            _log.WriteLine($"Custom OnTextInput count={NonEmptyTextInputCount} text={JsonSerializer.Serialize(e.Text)} total={JsonSerializer.Serialize(Text)}");
            _log.WriteLine(new System.Diagnostics.StackTrace(1));
            InvalidateVisual();
        }

        protected override void OnRender(System.Windows.Media.DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            drawingContext.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(RenderSize));
            drawingContext.DrawText(new System.Windows.Media.FormattedText(Text,
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection,
                new System.Windows.Media.Typeface("Segoe UI"), 20, System.Windows.Media.Brushes.Black,
                System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(8, 8));
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private readonly record struct ImeString(int ByteCount, string? Text)
    {
        public override string ToString() => Text is null ? ByteCount.ToString() : JsonSerializer.Serialize(Text);
    }

    private readonly record struct ImeState(ImeString Composition, ImeString Result)
    {
        public override string ToString() => $"GCS_COMPSTR={Composition} GCS_RESULTSTR={Result}";
    }

    private static ImeState ReadIme(nint window)
    {
        var context = ImmGetContext(window);
        if (context == 0) return new(new(-2, null), new(-2, null));
        try
        {
            return new(Read(GcsCompStr), Read(GcsResultStr));
        }
        finally { ImmReleaseContext(window, context); }

        ImeString Read(uint index)
        {
            var length = ImmGetCompositionStringW(context, index, null, 0);
            if (length <= 0) return new(length, null);
            var bytes = new byte[length];
            var actual = ImmGetCompositionStringW(context, index, bytes, (uint)length);
            return actual > 0 && actual <= length && actual % sizeof(char) == 0
                ? new(actual, Encoding.Unicode.GetString(bytes, 0, actual))
                : new(actual, null);
        }
    }

    private static void ClickOwnedTarget(nint target, nint root)
    {
        var point = new ScreenPoint { X = 24, Y = 18 };
        if (!ClientToScreen(target, ref point) || WindowFromPoint(point) != target || !GetCursorPos(out var previous))
        {
            throw new InvalidOperationException("The owned window is not the visible click target.");
        }
        try
        {
            if (!SetCursorPos(point.X, point.Y) || !GetCursorPos(out var actual) ||
                actual.X != point.X || actual.Y != point.Y || WindowFromPoint(actual) != target ||
                GetAncestor(target, 2) != root)
            {
                throw new InvalidOperationException("The cursor is not over the owned window.");
            }
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { internal int X, Y; }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);

    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern nint LoadKeyboardLayoutW(string klid, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnloadKeyboardLayout(nint layout);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint ActivateKeyboardLayout(nint layout, uint flags);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern nint CreateWindowExW(uint exStyle, string windowClass, string text, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int capacity);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint ImmGetIMEFileNameW(nint layout, StringBuilder text, uint capacity);
    [DllImport("imm32.dll")] private static extern nint ImmGetContext(nint hwnd);
    [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(nint hwnd, nint context);
    [DllImport("imm32.dll")] private static extern bool ImmGetOpenStatus(nint context);
    [DllImport("imm32.dll")] private static extern bool ImmSetOpenStatus(nint context, bool open);
    [DllImport("imm32.dll")] private static extern nint ImmCreateContext();
    [DllImport("imm32.dll")] private static extern nint ImmAssociateContext(nint hwnd, nint context);
    [DllImport("imm32.dll")] private static extern bool ImmDestroyContext(nint context);
    [DllImport("imm32.dll", ExactSpelling = true)] private static extern int ImmGetCompositionStringW(nint context, uint index, [Out] byte[]? bytes, uint length);
}
