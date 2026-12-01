using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeModule;

internal static class ImeCommitDiagnostics
{
    private const int MaxFileBytes = 256 * 1024;
    private static readonly long ProcessStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly Channel<Entry> Entries = Channel.CreateBounded<Entry>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        AllowSynchronousContinuations = false,
    });
    private static readonly Task Writer = Task.Run(WriteAsync);
    private static int s_dropped;

    internal static string Fingerprint(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return "none";
        }

        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(Key, MemoryMarshal.AsBytes(text), hash);
        return Convert.ToHexString(hash[..12]);
    }

    internal static void Record(string stage, ImeSessionId session, long generation, long sequence, nint context,
        int length = 0, string fingerprint = "none", int resultMessages = 0, int bufferedMessages = 0, int error = 0)
    {
        if (!Entries.Writer.TryWrite(new(DateTimeOffset.UtcNow, stage, session, generation, sequence, context,
                length, fingerprint, resultMessages, bufferedMessages, error)))
        {
            Interlocked.Increment(ref s_dropped);
        }
    }

    private static async Task WriteAsync()
    {
        await foreach (var entry in Entries.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "XiaoXiIme", "Logs");
                if (!Path.IsPathFullyQualified(directory))
                {
                    continue;
                }
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"ime-commit-{Environment.ProcessId}-{ProcessStart}.log");
                if (new FileInfo(path) is { Exists: true } file && file.Length >= MaxFileBytes)
                {
                    File.Move(path, path + ".previous", overwrite: true);
                }
                var dropped = Volatile.Read(ref s_dropped);
                File.AppendAllText(path, $"{entry.Time:O} pid={Environment.ProcessId} stage={entry.Stage} session={entry.Session} generation={entry.Generation} sequence={entry.Sequence} himc=0x{entry.Context:X} length={entry.Length} fingerprint={entry.Fingerprint} resultMessages={entry.ResultMessages} bufferedMessages={entry.BufferedMessages} error={entry.Error} dropped={dropped}{Environment.NewLine}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref s_dropped);
                Debug.WriteLine(error.Message);
            }
        }
    }

    private readonly record struct Entry(DateTimeOffset Time, string Stage, ImeSessionId Session, long Generation,
        long Sequence, nint Context, int Length, string Fingerprint, int ResultMessages, int BufferedMessages, int Error);
}
