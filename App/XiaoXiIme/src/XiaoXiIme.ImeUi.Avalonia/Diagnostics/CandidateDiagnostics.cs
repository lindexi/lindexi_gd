using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Threading;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class CandidateDiagnostics : IDisposable
{
    private readonly BlockingCollection<string> _entries = new(4096);
    private readonly Thread _writer;
    private readonly Dispatcher _dispatcher = Dispatcher.UIThread;
    private long _sequence;
    private long _dropped;
    private long _probe;
    private volatile string _phase = "starting";
    private volatile bool _stopping;

    internal CandidateDiagnostics()
    {
        // Independent of both the UI dispatcher and the IPC thread pool.
        _writer = new Thread(Drain) { IsBackground = true, Name = "Candidate diagnostics" };
        _writer.Start();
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
        if (_stopping) return;
        var line = $"{DateTimeOffset.UtcNow:O} event={Interlocked.Increment(ref _sequence)} tid={Environment.CurrentManagedThreadId} stage={fields}";
        if (!_entries.TryAdd(line.ReplaceLineEndings(" ")))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    private void CheckDispatcher(long now)
    {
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

    private void Drain()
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
            Write($"retention-error hr={error.HResult:X}");
        }
        var nextProbe = Environment.TickCount64;
        var heartbeat = nextProbe + 30000;
        string? failure = null;
        var batch = new List<string>(128);
        while (!_stopping || _entries.Count != 0)
        {
            var now = Environment.TickCount64;
            if (!_stopping && now >= nextProbe)
            {
                CheckDispatcher(now);
                nextProbe = now + 1000;
                if (now >= heartbeat)
                {
                    Write($"heartbeat lastPhase={_phase} backlog={_entries.Count}");
                    heartbeat = now + 30000;
                }
            }
            if (!_entries.TryTake(out var entry, 250)) continue;
            batch.Clear();
            batch.Add(entry);
            while (batch.Count < 128 && _entries.TryTake(out var other)) batch.Add(other);
            var lost = Interlocked.Exchange(ref _dropped, 0);
            try
            {
                Directory.CreateDirectory(directory);
                if (new FileInfo(path) is { Exists: true, Length: >= 4 * 1024 * 1024 })
                {
                    File.Move(path, path + ".1", overwrite: true);
                }
                using var output = new StreamWriter(path, append: true);
                if (lost != 0) output.WriteLine($"{DateTimeOffset.UtcNow:O} stage=diagnostic-gap dropped={lost} reason={failure ?? "queue-full"}");
                foreach (var line in batch) output.WriteLine(line);
                failure = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (failure is null) Trace.TraceError("Candidate log unavailable: {0:X}", error.HResult);
                failure = $"{error.GetType().Name}:0x{error.HResult:X}";
                Interlocked.Add(ref _dropped, lost + batch.Count);
                if (!_stopping) Thread.Sleep(250);
            }
        }
    }

    public void Dispose()
    {
        Write("stop");
        _stopping = true;
        if (!_writer.Join(750)) Trace.TraceWarning("Candidate diagnostic flush timed out");
    }
}
