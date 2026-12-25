using System.Runtime.InteropServices;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeModule;

internal static unsafe class ImeLifecycleDiagnostics
{
    private static readonly Lock SyncRoot = new();

    // The failure reporter itself must never throw back into the native caller.
    internal static void RecordBoundaryFailure(string source, Exception exception) => RecordFailure(source, exception);

    internal static void RecordFailure(string source, Exception? exception = null, int errorCode = 0)
    {
        try
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(localData))
            {
                return;
            }

            // The shared boundary file may be full or held by another process.
            ImeFocusDiagnostics.Record("boundary-failure", $"source={source} type={exception?.GetType().Name} code=0x{(exception?.HResult ?? errorCode):X8} stack={exception?.StackTrace?.ReplaceLineEndings(" ")}");
            var directory = Path.Combine(localData, "XiaoXiIme", "Logs");
            Directory.CreateDirectory(directory);
            lock (SyncRoot)
            {
                using var stream = new FileStream(Path.Combine(directory, "ime-boundary.log"), FileMode.Append,
                    FileAccess.Write, FileShare.Read);
                if (stream.Length >= 256 * 1024)
                {
                    return;
                }

                using var writer = new StreamWriter(stream);
                writer.WriteLine($"{DateTimeOffset.UtcNow:O} PID={Environment.ProcessId} {source} " +
                                 $"{exception?.GetType().FullName} Code=0x{(exception?.HResult ?? errorCode):X8}\n{exception?.StackTrace}");
            }
        }
        catch (Exception)
        {
            // Do not report logger failures through another potentially throwing sink.
        }
    }

    internal static void RecordFocusEvent(string stage, string fields)
    {
        ImeFocusDiagnostics.Record(stage, $"{fields} focus=0x{GetFocus():X} foreground=0x{GetForegroundWindow():X}");
    }

    internal static void RecordDigitRoute(HImc himc, string classification, bool handled, ImeModuleRuntime.KeyRoute route)
    {
        try
        {
            var session = route.Session.IsUnspecified ? ImeInputIdentity.ReadExisting(himc) : route.Session;
            var localComposing = route.LocalComposing ?? (session.IsUnspecified ? (bool?)null : ImeModuleRuntime.GetLocalComposing(session));
            var pending = route.Pending ?? (session.IsUnspecified ? (bool?)null : AsyncImmInput.HasPending(session));
            bool? suspended = session.IsUnspecified ? null : AsyncImmInput.IsSuspended(session);
            RecordFocusEvent("ime-process-key-digit",
                $"himc=0x{himc.Value:X} session={session.Value ?? "unknown"} localComposing={localComposing?.ToString() ?? "unknown"} pending={pending?.ToString() ?? "unknown"} suspended={suspended?.ToString() ?? "unknown"} classification={classification} reason={route.Reason} handled={handled}");
        }
        catch (Exception exception)
        {
            // Diagnostics must not change the native return value.
            System.Diagnostics.Debug.WriteLine($"IME digit route diagnostic failed: {exception.GetType().Name}");
        }
    }

    internal static void Record(string source, nint himc, int parameter, string phase)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG");
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            nint hwnd = 0;
            uint compositionLength = 0;
            var context = (InputContext*)Imm32Methods.ImmLockIMC(new HImc(himc));
            if (context != null)
            {
                try
                {
                    hwnd = context->Hwnd.Value;
                    var composition = (CompositionString*)Imm32Methods.ImmLockIMCC(context->HCompStr);
                    if (composition != null)
                    {
                        try
                        {
                            compositionLength = composition->CompStrLength;
                        }
                        finally
                        {
                            Imm32Methods.ImmUnlockIMCC(context->HCompStr);
                        }
                    }
                }
                finally
                {
                    Imm32Methods.ImmUnlockIMC(new HImc(himc));
                }
            }

            var session = ImeInputIdentity.Resolve(new HImc(himc));
            var snapshot = ImeModuleRuntime.GetSnapshotForTesting(session);
            var line =
                $"{DateTimeOffset.UtcNow:O}|{source}|{phase}|parameter={parameter}|himc=0x{himc:X}|hwnd=0x{hwnd:X}|focus=0x{GetFocus():X}|foreground=0x{GetForegroundWindow():X}|session={session}|immLength={compositionLength}|cachedComposing={snapshot.IsComposing}|cachedReadingLength={snapshot.Composition.Reading.Length}\n";
            lock (SyncRoot)
            {
                File.AppendAllText(path, line);
            }
        }
        // Optional diagnostics must not turn an expected environment or file failure into an export failure.
        catch (Exception)
        {
            // Diagnostics must not change the result of an IMM32 operation.
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}