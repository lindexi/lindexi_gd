using System.Diagnostics;
using System.Threading.Channels;

namespace XiaoXiIme.ImeModule;

internal static class ImeFocusDiagnostics
{
    private const long MaxFileBytes = 256 * 1024;
    private static readonly Channel<string> Entries = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false,
    });
    private static readonly Lazy<Task> Writer = new(() => Task.Run(WriteAsync));
    private static long s_dropped;

    internal static void Record(string stage, string fields)
    {
        if (!Entries.Writer.TryWrite($"{DateTimeOffset.UtcNow:O} tid={Environment.CurrentManagedThreadId} stage={stage} {fields}"))
        {
            Interlocked.Increment(ref s_dropped);
        }
        _ = Writer.Value;
    }

    private static async Task WriteAsync()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(localData))
        {
            return;
        }

        var directory = Path.Combine(localData, "XiaoXiIme", "Logs");
        var path = Path.Combine(directory, $"ime-focus-{Environment.ProcessId}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.log");
        var image = Path.GetFileName(Environment.ProcessPath);
        await foreach (var entry in Entries.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var dropped = Interlocked.Exchange(ref s_dropped, 0);
            try
            {
                Directory.CreateDirectory(directory);
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= MaxFileBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }
                var header = file.Exists && file.Length < MaxFileBytes ? string.Empty :
                    $"{DateTimeOffset.UtcNow:O} stage=process pid={Environment.ProcessId} image={image} arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}\n";
                await File.AppendAllTextAsync(path, $"{header}{entry} dropped={dropped}\n").ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Interlocked.Add(ref s_dropped, dropped + 1);
                Debug.WriteLine($"IME focus diagnostic write failed: {exception.GetType().Name}");
            }
        }
    }
}
