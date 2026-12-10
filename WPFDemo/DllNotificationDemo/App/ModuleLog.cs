using System;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DllNotificationDemo;

internal sealed class ModuleLog
{
    private readonly Channel<Entry> _entries = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions { SingleReader = true });
    private volatile string? _error;

    internal ModuleLog(string directory)
    {
        FilePath = Path.Combine(directory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
        _ = Task.Run(WriteEntriesAsync);
    }

    internal string FilePath { get; }
    internal string? Error => _error;

    internal void Write(string message) => _entries.Writer.TryWrite(new Entry(DateTimeOffset.Now, message, null));

    internal Task WriteBeforeReleaseAsync(string message)
    {
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _entries.Writer.TryWrite(new Entry(DateTimeOffset.Now, message, written)) ? written.Task : Task.CompletedTask;
    }

    internal void Complete() => _entries.Writer.TryComplete();

    private async Task WriteEntriesAsync()
    {
        await foreach (var entry in _entries.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, $"{entry.Time:O} {entry.Message}{Environment.NewLine}");
                _error = null;
            }
            catch (SystemException ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _error = ex.Message;
            }
            finally
            {
                entry.Written?.SetResult();
            }
        }
    }

    private readonly record struct Entry(DateTimeOffset Time, string Message, TaskCompletionSource? Written);
}
