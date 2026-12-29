using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;

const string ime = "Imm32AotThreadExitRepro.ime";
if (args.Length != 1 || args[0].Length != 8 || !args[0].All(char.IsAsciiHexDigit))
{
    Console.Error.WriteLine("Usage: Host.exe <installed test KLID>");
    return 2;
}

string klid = args[0].ToUpperInvariant();
string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Keyboard Layouts\" + klid;
string path = Path.Combine(Environment.SystemDirectory, ime);
if (!string.Equals(Registry.GetValue(key, "Ime File", null) as string, ime, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
{
    Console.Error.WriteLine($"Setup incomplete: {klid} must refer to {path}");
    return 2;
}

bool ready = false;
var worker = new Thread(Run);
worker.SetApartmentState(ApartmentState.STA);
worker.Start();
worker.Join();
if (!ready) return 2;
Console.WriteLine("GUI thread exited.");
return 0;

void Run()
{
    Console.WriteLine($"PID={Environment.ProcessId} TID={GetCurrentThreadId()} KLID={klid}");
    nint window = CreateWindowExW(0, "STATIC", "IMM32", 0x10CF0000, 100, 100, 480, 140, 0, 0, 0, 0);
    nint edit = CreateWindowExW(0, "EDIT", "", 0x50800080, 16, 32, 400, 32, window, 0, 0, 0);
    if (window == 0 || edit == 0)
    {
        Console.Error.WriteLine($"CreateWindowExW failed: Window={window} Edit={edit}");
        return;
    }
    SetFocus(edit);
    if (GetFocus() != edit)
    {
        Console.Error.WriteLine("EDIT did not receive focus.");
        return;
    }
    nint layout = LoadKeyboardLayoutW(klid, 1);
    nint context = ImmGetContext(edit);
    bool released = context != 0 && ImmReleaseContext(edit, context);
    var active = new StringBuilder(9);
    nint hkl = GetKeyboardLayout(0);
    nint module = GetModuleHandleW(path);
    ready = layout != 0 && layout == hkl && GetKeyboardLayoutNameW(active) && active.ToString() == klid
        && released && module != 0 && GetFocus() == edit;
    Console.WriteLine($"Ready={ready} Loaded={layout:X} HKL={hkl:X} Active={active} HIMC={context:X} Released={released} Module={module:X} Path={path}");
    // Leave the EDIT and layout active for Windows to clean up on thread exit.
}

[DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
[DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string path);
[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint exStyle, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
[DllImport("user32.dll")] static extern nint SetFocus(nint window);
[DllImport("user32.dll")] static extern nint GetFocus();
[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern nint LoadKeyboardLayoutW(string klid, uint flags);
[DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint threadId);
[DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern bool GetKeyboardLayoutNameW(StringBuilder name);
[DllImport("imm32.dll")] static extern nint ImmGetContext(nint window);
[DllImport("imm32.dll")] static extern bool ImmReleaseContext(nint window, nint context);
