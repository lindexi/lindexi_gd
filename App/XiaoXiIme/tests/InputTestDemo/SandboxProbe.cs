using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Win32;

namespace InputTestDemo;

internal static class SandboxProbe
{
    internal static async Task<int> RunAsync(Window window, TextBox editor, CancellationToken token)
    {
        var output = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "evidence")).FullName;
        var trace = new List<string>();
        var clock = Stopwatch.StartNew();
        void Log(string line) => trace.Add($"{clock.ElapsedMilliseconds,6} {line}");
        var hwnd = window.TryGetPlatformHandle()?.Handle ?? 0;
        Win32Properties.AddWndProcHookCallback(window, (nint handle, uint msg, nint w, nint l, ref bool handled) =>
        {
            if (msg is 0x10D or 0x10E or 0x10F or 0x286 or 0x100 or 0x101 or 0x102)
                Log($"msg={msg:X4} w={w:X} l={l:X}");
            return 0;
        });
        editor.AddHandler(InputElement.TextInputEvent, (_, e) => Log($"TextInput=[{e.Text}]"), RoutingStrategies.Tunnel, true);
        editor.TextChanged += (_, _) => Log($"TextChanged=[{editor.Text}]");
        try
        {
            window.Activate();
            await Task.Delay(600, token);
            using var layouts = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts")
                ?? throw new InvalidOperationException("Missing layouts");
            var id = layouts.GetSubKeyNames().Single(name =>
            {
                using var key = layouts.OpenSubKey(name);
                return string.Equals(key?.GetValue("Ime File") as string, "XiaoXiIme.ime", StringComparison.OrdinalIgnoreCase);
            });
            var layout = LoadKeyboardLayout(id, 1);
            await Task.Delay(1200, token);
            if (GetForegroundWindow() != hwnd)
            {
                window.Topmost = true;
                await Task.Delay(300, token);
                var center = editor.PointToScreen(new Avalonia.Point(editor.Bounds.Width / 2, editor.Bounds.Height / 2));
                if (WindowFromPoint(center) == hwnd && SetCursorPos(center.X, center.Y))
                    Win32KeyboardInput.Click();
                await Task.Delay(300, token);
            }
            CheckFocus();
            using var process = Process.GetCurrentProcess();
            var module = process.Modules.Cast<ProcessModule>().Single(m => string.Equals(m.ModuleName, "XiaoXiIme.ime", StringComparison.OrdinalIgnoreCase));
            using var file = File.OpenRead(module.FileName);
            Log($"HKL={layout:X} IME={module.FileName} SHA256={Convert.ToHexString(SHA256.HashData(file))}");
            var results = new List<string>();
            var hold = 0;
            await CaseAsync("quick-comma", "，", 0xBC);
            await CaseAsync("quick-repeat", "，，，", 0xBC, 0xBC, 0xBC);
            hold = 80;
            await CaseAsync("comma", "，", 0xBC);
            await CaseAsync("period", "。", 0xBE);
            await CaseAsync("repeat", "，，，", 0xBC, 0xBC, 0xBC);
            await CaseAsync("ni-space", null, 0x4E, 0x49, 0x20);
            var word = editor.Text;
            if (string.IsNullOrEmpty(word) || !word.Any(c => c is >= '\u4e00' and <= '\u9fff'))
                throw new InvalidOperationException("Chinese control failed");
            await CaseAsync("ni-comma", word + "，", 0x4E, 0x49, 0xBC);
            await CaseAsync("ni-space-comma", word + "，", 0x4E, 0x49, 0x20, 0xBC);
            await File.WriteAllLinesAsync(Path.Combine(output, "results.txt"), results, token);
            return results.Any(r => r.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;

            void CheckFocus()
            {
                if (hwnd == 0 || GetForegroundWindow() != hwnd || !editor.IsFocused || layout == 0 || GetKeyboardLayout(0) != layout)
                    throw new InvalidOperationException($"Focus/layout mismatch: editor={editor.IsFocused} foreground={GetForegroundWindow():X} hwnd={hwnd:X} HKL={GetKeyboardLayout(0):X} expected={layout:X}");
            }

            async Task CaseAsync(string name, string? expected, params ushort[] keys)
            {
                editor.Clear();
                await Task.Delay(250, token);
                Log(name);
                foreach (var key in keys)
                {
                    CheckFocus();
                    Log($"send={key:X} hold={hold}ms");
                    if (hold == 0)
                    {
                        Win32KeyboardInput.Send((key, false), (key, true));
                    }
                    else
                    {
                        Win32KeyboardInput.Send((key, false));
                        try
                        {
                            await Task.Delay(hold, token);
                        }
                        finally
                        {
                            Win32KeyboardInput.Send((key, true));
                        }
                    }
                    await Task.Delay(450, token);
                }
                await Task.Delay(600, token);
                CheckFocus();
                var status = expected is null ? "CONTROL" : editor.Text == expected ? "PASS" : "FAIL";
                results.Add($"{status} {name} expected=[{expected}] actual=[{editor.Text}]");
                Log(results[^1]);
                File.WriteAllLines(Path.Combine(output, "trace.txt"), trace);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Log(error.ToString());
            return 2;
        }
        finally
        {
            File.WriteAllLines(Path.Combine(output, "trace.txt"), trace);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadKeyboardLayout(string id, uint flags);
    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
}
