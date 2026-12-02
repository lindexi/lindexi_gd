using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MediaFoundation.PlayerDemo;

internal static class PlaybackDiagnostics
{
    private static readonly ConcurrentDictionary<string, byte> s_secrets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> s_registeredSources = new(StringComparer.Ordinal);
    private static readonly BlockingCollection<string> s_buffer = new(4096);
    private static readonly SessionListener s_listener = new();
    private static Task? s_writer;
    private static string? s_failure;
    private static int s_fatalReported;

    internal static string LogPath { get; } = Path.Combine
    (
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WPFMediaFoundationPlayer", "Logs",
        $"session-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}.log"
    );

    internal static string? Failure => Volatile.Read(ref s_failure);
    internal static event Action? StorageFailed;

    internal static void Start()
    {
        Trace.Listeners.Add(s_listener);
        s_writer = Task.Run(WriteLoop);
        Trace.WriteLine
        (
            $"Startup process={Environment.ProcessId} architecture={RuntimeInformation.ProcessArchitecture} OS={RuntimeInformation.OSDescription} runtime={RuntimeInformation.FrameworkDescription} log={LogPath}",
            "Demo.Diagnostics"
        );
    }

    internal static void RegisterSource(Uri? source)
    {
        if (source == null)
        {
            return;
        }

        string key = source.IsFile ? source.AbsoluteUri.ToUpperInvariant() : source.AbsoluteUri;
        if (!s_registeredSources.TryAdd(key, 0))
        {
            return;
        }

        if (!source.IsFile)
        {
            s_secrets.TryAdd(source.OriginalString, 0);
            s_secrets.TryAdd(source.AbsoluteUri, 0);
            s_secrets.TryAdd(source.ToString(), 0);
        }

        Trace.WriteLine
        (
            $"RegisterSource {MediaFoundation.Core.SourceDiagnostics.Describe(source)}{(source.IsFile ? " sourcePath=" + source.LocalPath : "")}",
            "Demo.Diagnostics"
        );
    }

    internal static string Sanitize(string text)
    {
        foreach (string secret in s_secrets.Keys.OrderByDescending
                     (s => s.Length))
        {
            text = text.Replace(secret, "[media]", StringComparison.OrdinalIgnoreCase);
        }

        return Regex.Replace
        (
            text, @"\b[a-zA-Z][a-zA-Z0-9+.-]*://[^\s""<>]+", match =>
                match.Value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? match.Value : "[uri]"
        );
    }

    internal static string Write(Exception error, Uri? source)
    {
        RegisterSource(source);
        var chain = new List<string>();
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            chain.Add($"{current.GetType().FullName} HRESULT=0x{current.HResult:X8}");
        }

        Trace.WriteLine
        (
            $"Failure {string.Join(" -> ", chain)}{Environment.NewLine}{Sanitize(error.ToString())}", "Demo.Diagnostics"
        );
        return LogPath;
    }

    internal static void WriteFatal(Exception error, string origin)
    {
        if (Interlocked.Exchange(ref s_fatalReported, 1) != 0)
        {
            return;
        }

        string path = Path.ChangeExtension(LogPath, ".crash.log");
        string report = Sanitize
        (
            $"{DateTime.UtcNow:O} Unhandled exception origin={origin} " +
            $"process={Environment.ProcessId} architecture={RuntimeInformation.ProcessArchitecture} " +
            $"OS={RuntimeInformation.OSDescription} HRESULT=0x{error.HResult:X8}{Environment.NewLine}" +
            $"Session log: {LogPath}{Environment.NewLine}{error}"
        );
        try
        {
            // The session writer may still hold its file open, and its queue may never drain on termination.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, report);
            Console.Error.WriteLine($"Crash log: {path}");
        }
        catch (Exception storageError) when (storageError is IOException or UnauthorizedAccessException or
                                                 System.Security.SecurityException)
        {
            Console.Error.WriteLine
                ($"Crash log unavailable: {path} ({storageError.GetType().Name}){Environment.NewLine}{report}");
        }
    }

    internal static string Summary =>
        $"Log: {LogPath}{Environment.NewLine}Storage: {Failure ?? "OK"}{Environment.NewLine}{RuntimeInformation.ProcessArchitecture} {RuntimeInformation.OSDescription} {RuntimeInformation.FrameworkDescription}";

    internal static void Stop()
    {
        Trace.WriteLine("Shutdown flush/dispose", "Demo.Diagnostics");
        Trace.Listeners.Remove(s_listener);
        lock (s_listener)
        {
            s_buffer.CompleteAdding();
        }

        if (s_writer != null && !s_writer.Wait(TimeSpan.FromSeconds(3)))
        {
            ReportFailure("Log shutdown flush timed out: " + LogPath);
        }
    }

    private static void ReportFailure(string message)
    {
        if (Interlocked.CompareExchange(ref s_failure, message, null) != null)
        {
            return;
        }

        Console.Error.WriteLine($"Diagnostics storage failure: {LogPath}{Environment.NewLine}{message}");
        StorageFailed?.Invoke();
    }

    private static void WriteLoop()
    {
        try
        {
            string directory = Path.GetDirectoryName(LogPath)!;
            Directory.CreateDirectory(directory);
            foreach (var old in new DirectoryInfo(directory).GetFiles("session-*.log").OrderByDescending
                         (f => f.Name).Skip(19))
            {
                try
                {
                    old.Delete();
                }
                catch (IOException error)
                {
                    Console.Error.WriteLine($"Log retention: {error}");
                }
                catch (UnauthorizedAccessException error)
                {
                    Console.Error.WriteLine($"Log retention: {error}");
                }
            }

            using var output = new StreamWriter
            (
                new FileStream(LogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), System.Text.Encoding.UTF8
            );
            output.WriteLine($"{DateTime.UtcNow:O} LogPath={LogPath}");
            while (!s_buffer.IsCompleted)
            {
                var interval = Stopwatch.StartNew();
                while (!s_buffer.IsCompleted && interval.ElapsedMilliseconds < 500)
                {
                    if (s_buffer.TryTake(out string? line, Math.Max(1, 500 - (int)interval.ElapsedMilliseconds)))
                    {
                        output.WriteLine(line);
                    }
                }

                output.Flush();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or System.Security.SecurityException)
        {
            ReportFailure(error.ToString());
        }
    }

    private sealed class SessionListener : TraceListener
    {
        /// <inheritdoc />
        public override bool IsThreadSafe => true;

        /// <inheritdoc />
        public override void Write(string? message) => WriteLine(message);

        /// <inheritdoc />
        public override void WriteLine(string? message)
        {
            // The log location is intentionally retained; media locations are never recorded.
            string line = $"{DateTime.UtcNow:O} thread={Environment.CurrentManagedThreadId} {Sanitize(message ?? "")}";
            lock (this)
            {
                if (!s_buffer.IsAddingCompleted && !s_buffer.TryAdd(line))
                {
                    ReportFailure("Diagnostic buffer full; records were lost.");
                }
            }
        }
    }
}