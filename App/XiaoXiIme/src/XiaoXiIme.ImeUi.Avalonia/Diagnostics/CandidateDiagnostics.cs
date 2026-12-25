using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Avalonia.Threading;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class CandidateDiagnostics : IDisposable
{
    private readonly record struct Entry(DateTimeOffset Timestamp, long Sequence, int ThreadId, string Fields);

    private readonly Channel<Entry> _entries;
    private readonly Timer _probeTimer;
    private readonly Task _writer;
    private long _heartbeat = Environment.TickCount64 + 30000;
    private readonly Dispatcher _dispatcher = Dispatcher.UIThread;
    private long _sequence;
    private long _dropped;
    private long _probe;
    private volatile string _phase = "starting";
    private volatile bool _stopping;

    internal CandidateDiagnostics()
    {
        _entries = Channel.CreateBounded<Entry>(new BoundedChannelOptions(4096)
        {
            SingleReader = true,
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.DropWrite
        }, _ => Interlocked.Increment(ref _dropped));
        _writer = Task.Run(DrainAsync);
        _probeTimer = new Timer(CheckDispatcher, null, 1000, 1000);
        Write($"start pid={Environment.ProcessId} build={typeof(CandidateDiagnostics).Module.ModuleVersionId}");
    }

    internal void Phase(string phase)
    {
        _phase = phase;
        Write(phase);
    }

    internal void WriteError(string stage, Exception error)
    {
        var native = error is System.ComponentModel.Win32Exception win32 ? $" win32={win32.NativeErrorCode}" : string.Empty;
        Write($"{stage} level=error type={error.GetType().FullName} hr=0x{error.HResult:X8}{native} stack={error.StackTrace}");
    }

    internal void Write(string fields)
    {
        if (_stopping || _writer.IsCompleted) return;
        _entries.Writer.TryWrite(new Entry(DateTimeOffset.UtcNow, Interlocked.Increment(ref _sequence),
            Environment.CurrentManagedThreadId, fields));
    }

    private void CheckDispatcher(object? state)
    {
        if (_stopping || _writer.IsCompleted) return;
        var now = Environment.TickCount64;
        if (now >= _heartbeat)
        {
            _heartbeat = now + 30000;
            Write($"heartbeat lastPhase={_phase} backlog={_entries.Reader.Count}");
        }
        var pending = Interlocked.CompareExchange(ref _probe, now, 0);
        if (pending != 0)
        {
            Write($"dispatcher-late pendingMs={now - pending} lastPhase={_phase}");
            return;
        }
        _dispatcher.Post(() =>
        {
            var delay = Environment.TickCount64 - Interlocked.Exchange(ref _probe, 0);
            if (delay >= 500) Write($"dispatcher-resumed delayMs={delay} lastPhase={_phase}");
        });
    }

    private async Task DrainAsync()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
        {
            Trace.TraceError("Candidate diagnostics: local data directory unavailable");
            return;
        }
        var directory = Path.Combine(root, "XiaoXiIme", "Logs");
        var path = Path.Combine(directory, $"ime-candidate-{Environment.ProcessId}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.log");
        try
        {
            var folder = Directory.CreateDirectory(directory);
            foreach (var old in folder.EnumerateFiles("ime-candidate-*.log*")
                         .Where(file => System.Text.RegularExpressions.Regex.IsMatch(file.Name, @"^ime-candidate-[0-9]+-[0-9]+\.log(\.1)?$"))
                         .OrderByDescending(file => file.LastWriteTimeUtc).Skip(14))
            {
                if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) old.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _entries.Writer.TryWrite(new Entry(DateTimeOffset.UtcNow, Interlocked.Increment(ref _sequence),
                Environment.CurrentManagedThreadId, $"retention-error hr={error.HResult:X}"));
        }
        const int maxFileBytes = 4 * 1024 * 1024;
        string? failure = null;
        var prefix = new char[128];
        while (await _entries.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            long pending = 0;
            try
            {
                Directory.CreateDirectory(directory);
                if (new FileInfo(path) is { Exists: true, Length: >= maxFileBytes })
                {
                    File.Move(path, path + ".1", overwrite: true);
                }

                // StreamWriter buffers continuous input; flush before waiting for more entries.
                await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read,
                    bufferSize: 1, FileOptions.Asynchronous);
                await using var output = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true);
                do
                {
                    pending = Interlocked.Exchange(ref _dropped, 0);
                    if (pending != 0 || failure is not null)
                    {
                        await output.WriteLineAsync($"{DateTimeOffset.UtcNow:O} stage=diagnostic-gap dropped={pending} reason={failure ?? "queue-full"}").ConfigureAwait(false);
                    }
                    while (stream.Position < maxFileBytes && _entries.Reader.TryRead(out var entry))
                    {
                        pending++;
                        if (prefix.AsSpan().TryWrite($"{entry.Timestamp:O} event={entry.Sequence} tid={entry.ThreadId} stage=", out var length))
                        {
                            await output.WriteAsync(prefix.AsMemory(0, length)).ConfigureAwait(false);
                            await output.WriteLineAsync(entry.Fields.ReplaceLineEndings(" ")).ConfigureAwait(false);
                        }
                        else
                        {
                            Interlocked.Increment(ref _dropped);
                            pending--;
                        }
                    }
                    await output.FlushAsync().ConfigureAwait(false);
                    pending = 0;
                    failure = null;
                }
                while (stream.Position < maxFileBytes && await _entries.Reader.WaitToReadAsync().ConfigureAwait(false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (failure is null) Trace.TraceError("Candidate log unavailable: {0:X}", error.HResult);
                failure = $"{error.GetType().Name}:0x{error.HResult:X}";
                Interlocked.Add(ref _dropped, pending);
                if (_stopping) return;
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        Write("stop");
        _stopping = true;
        _probeTimer.Dispose();
        _entries.Writer.TryComplete();
    }
}
