using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace FFmpeg.PlayerDemo;

internal static partial class ManagedDiagnostics
{
    private const int MaxTraceBytes = 4 * 1024 * 1024;
    private const int MaxTraceEntryChars = 32 * 1024;
    private static readonly object s_gate = new();
    private static readonly Dictionary<string, string> s_sources = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> s_privatePaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SessionTraceListener s_listener = new();
    private static KeyValuePair<string, string>[] s_redactions = [];
    private static StreamWriter? s_output;
    private static Exception? s_storageError;
    private static int s_traceBytes;
    private static bool s_traceBudgetExhausted;
    private static bool s_oversizedTraceReported;

    internal static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FFmpeg.PlayerDemo",
        FormattableString.Invariant($"session-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}Z-{Environment.ProcessId}-{Guid.NewGuid():N}.log"));

    internal static void Start()
    {
        try
        {
            if (!Path.IsPathFullyQualified(LogPath)) throw new DirectoryNotFoundException();
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            s_output = new StreamWriter(new FileStream(LogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                AutoFlush = true
            };
        }
        catch (Exception error) when (IsStorageError(error)) { s_storageError = error; }

        var assembly = typeof(ManagedDiagnostics).Assembly;
        Write(FormattableString.Invariant($"App.Start name={assembly.GetName().Name} release={assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} version={assembly.GetName().Version} fileVersion={assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version} configuration={assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration} pid={Environment.ProcessId} os={RuntimeInformation.OSDescription} osArch={RuntimeInformation.OSArchitecture} processArch={RuntimeInformation.ProcessArchitecture} runtime={RuntimeInformation.FrameworkDescription}"));
        Write("Privacy: local-only diagnostics; system and app versions, playback actions, media file metadata with session-local source IDs, renderer/backend events, and sanitized exception details. No subtitle text is recorded. Review before sharing.");
        Trace.Listeners.Add(s_listener);
    }

    internal static void Stop(int exitCode)
    {
        Trace.Listeners.Remove(s_listener);
        lock (s_gate)
        {
            WriteLocked(DateTimeOffset.UtcNow, $"App.Exit code={exitCode}");
            try { s_output?.Dispose(); }
            catch (Exception error) when (IsStorageError(error)) { s_storageError ??= error; }
            finally { s_output = null; }
        }
    }

    internal static void Flush()
    {
        lock (s_gate)
        {
            if (s_storageError != null || s_output == null || !File.Exists(LogPath))
                throw new IOException("The session log is not available.", s_storageError);
            FlushLocked();
        }
    }

    internal static string RegisterSource(string path)
    {
        string? fullPath = GetLocalPath(path);
        string id;
        lock (s_gate)
        {
            if (s_sources.TryGetValue(fullPath ?? path, out string? existing)) return existing;
            id = $"media-{s_sources.Count + 1}";
            s_sources.Add(fullPath ?? path, id);
            RegisterPathLocked(path, fullPath, $"[{id}]");
        }
        Write($"Source.Register id={id} {DescribeSource(fullPath)}");
        return id;
    }

    internal static void RegisterSubtitle(string path)
    {
        lock (s_gate) RegisterPathLocked(path, GetLocalPath(path), "[subtitle-file]");
    }

    private static void RegisterPathLocked(string path, string? fullPath, string replacement)
    {
        AddPath(path);
        if (fullPath != null)
        {
            AddPath(fullPath);
            AddPath(@"\\?\" + fullPath);
            AddPath(fullPath.Replace('\\', '/'));
            if (Uri.TryCreate(fullPath, UriKind.Absolute, out Uri? fileUri) && fileUri.IsFile)
                AddPath(fileUri.AbsoluteUri);
        }
        s_redactions = s_privatePaths.OrderByDescending(pair => pair.Key.Length).ToArray();

        void AddPath(string value)
        {
            if (value.Length != 0) s_privatePaths.TryAdd(value, replacement);
        }
    }

    private static string? GetLocalPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            UriPattern().IsMatch(path)) return null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            return fullPath.Length >= 3 && char.IsAsciiLetter(fullPath[0]) && fullPath[1] == ':' && fullPath[2] == '\\' &&
                !fullPath.AsSpan(3).Contains(':') ? fullPath : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException || IsStorageError(error)) { return null; }
    }

    private static string DescribeSource(string? path)
    {
        if (path == null) return "kind=remote-or-unsupported";
        string extension = Path.GetExtension(path);
        if (extension.Length == 0) extension = "(none)";
        else if (extension.Length > 16 || !extension[1..].All(char.IsAsciiLetterOrDigit)) extension = "[redacted]";
        string description = $"kind=local ext={extension}";
        try
        {
            string root = path[..3];
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
                return $"{description} metadata=non-local-drive";

            // Inspect metadata only. Do not follow reparse points or open a file that playback itself may reject.
            string current = root;
            string[] parts = path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var attributes = FileAttributes.Directory;
            foreach (string part in parts)
            {
                current = Path.Combine(current, part);
                attributes = File.GetAttributes(current);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x00440000)) != 0)
                    return $"{description} attributes={attributes} metadata=link-or-offline";
            }

            return (attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0
                ? FormattableString.Invariant($"{description} attributes={attributes} length={new FileInfo(current).Length}")
                : $"{description} attributes={attributes} metadata=not-regular-file";
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException || IsStorageError(error))
        {
            return $"{description} metadataUnavailable={error.GetType().Name} HRESULT=0x{error.HResult:X8}";
        }
    }

    internal static void Write(string message)
    {
        lock (s_gate) WriteLocked(DateTimeOffset.UtcNow, SanitizeLocked(message));
    }

    internal static void Record(string operation, Exception error, string? context = null)
    {
        var entry = new StringBuilder(operation).Append(" failed");
        if (context != null) entry.Append(' ').Append(context);
        AppendException(entry, error, "Exception");
        lock (s_gate)
        {
            WriteLocked(DateTimeOffset.UtcNow, SanitizeLocked(entry.ToString()));
            try { FlushLocked(); }
            catch (Exception storageError) when (IsStorageError(storageError)) { s_storageError ??= storageError; }
        }
    }

    private static void AppendException(StringBuilder entry, Exception error, string label)
    {
        entry.AppendLine().Append(label).Append(": ").Append(error.GetType().FullName)
            .Append(" HRESULT=0x").Append(error.HResult.ToString("X8", CultureInfo.InvariantCulture)).Append(": ")
            .Append(error is DecoderFallbackException decoder ? $"Invalid text encoding at index {decoder.Index}." : error.Message);
        if (error.StackTrace is { } stack) entry.AppendLine().Append(stack);

        if (error is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions) AppendException(entry, inner, "Aggregate inner exception");
        }
        else if (error.InnerException is { } inner) AppendException(entry, inner, "Inner exception");
    }

    private static string SanitizeLocked(string text)
    {
        foreach (var (path, replacement) in s_redactions)
        {
            // Short relative names can also be ordinary words in exception messages.
            text = Path.IsPathRooted(path) || path.Contains("://", StringComparison.Ordinal) || path.Contains('\\') || path.Contains('/')
                ? text.Replace(path, replacement, StringComparison.OrdinalIgnoreCase)
                : Regex.Replace(text, $@"(?<![\w.-]){Regex.Escape(path)}(?![\w.-])", _ => replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        text = UriPattern().Replace(text, "[uri]");
        text = UncPattern().Replace(text, "[network-path]");
        text = WindowsPathPattern().Replace(text, "[path]");
        return CredentialPattern().Replace(text, "${key}[redacted]");
    }

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://[^\s""<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UriPattern();

    [GeneratedRegex(@"(?:\\\\|//)(?![?.][\\/])[^\r\n""'<>]+")]
    private static partial Regex UncPattern();

    [GeneratedRegex(@"(?<![\w])(?:\\\\\?\\)?[a-zA-Z]:[\\/](?:[^\r\n""'<>|:;]*\.[\w-]+|[^\s""'<>|:;]+)")]
    private static partial Regex WindowsPathPattern();

    [GeneratedRegex("""(?<key>\b(?:(?:proxy-)?authorization|cookie|set-cookie)\s*[:=]\s*)[^\r\n]+|(?<key>\b(?:password|passwd|pwd|username|user\s*id|access[_-]?token|refresh[_-]?token|token|api[_-]?key|client[_-]?secret|secret)\s*[:=]\s*)(?:"[^"\r\n]*"|'[^'\r\n]*'|[^\s,;&]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialPattern();

    private static void FlushLocked()
    {
        if (s_output == null) return;
        s_output.Flush();
        ((FileStream)s_output.BaseStream).Flush(flushToDisk: true);
    }

    private static void WriteLocked(DateTimeOffset timestamp, string message)
    {
        if (s_storageError != null || s_output == null) return;
        try { s_output.WriteLine(FormattableString.Invariant($"{timestamp:O} {message}")); }
        catch (Exception error) when (IsStorageError(error)) { s_storageError = error; }
    }

    private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;

    private sealed class SessionTraceListener : TraceListener
    {
        public override void Write(string? message) => Capture(message);

        public override void WriteLine(string? message) => Capture(message);

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message) =>
            Capture(message, $"{eventType} {source} id={id} ");

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args) =>
            TraceEvent(eventCache, source, eventType, id, args == null || format == null ? format : string.Format(CultureInfo.InvariantCulture, format, args));

        private static void Capture(string? message, string? category = null)
        {
            if (message == null) return;
            lock (s_gate)
            {
                if (s_traceBudgetExhausted || s_storageError != null || s_output == null) return;
                if (message.Length > MaxTraceEntryChars)
                {
                    if (!s_oversizedTraceReported) WriteLocked(DateTimeOffset.UtcNow, "Trace: oversized backend entries omitted; application exceptions are recorded separately.");
                    s_oversizedTraceReported = true;
                    return;
                }
                string entry = SanitizeLocked($"Trace {category}{message}");
                int bytes = Encoding.UTF8.GetByteCount(entry) + 40;
                if (bytes > MaxTraceBytes - s_traceBytes)
                {
                    WriteLocked(DateTimeOffset.UtcNow, "Trace: backend budget reached; further backend entries omitted.");
                    s_traceBudgetExhausted = true;
                    return;
                }
                s_traceBytes += bytes;
                WriteLocked(DateTimeOffset.UtcNow, entry);
            }
        }
    }
}
