using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace FolderSync;

internal sealed class SingleInstance : IDisposable
{
    private readonly string pipeName;
    private readonly Mutex mutex;
    internal bool IsPrimary { get; }

    internal SingleInstance()
    {
        using var identity = WindowsIdentity.GetCurrent();
        pipeName = $"FolderSync.{identity.User}";
        mutex = new Mutex(false, $@"Global\{pipeName}", out var created);
        IsPrimary = created;
    }

    internal async Task SendAsync(StartupOptions options)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await client.ConnectAsync(timeout.Token);
            await client.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(options), timeout.Token);
            await client.WriteAsync("\n"u8.ToArray(), timeout.Token);
            var response = new byte[1];
            await client.ReadExactlyAsync(response, timeout.Token);
            if (response[0] != 1) throw new IOException(pipeName);
        }
        catch (OperationCanceledException error)
        {
            throw new TimeoutException($"[FolderSync][Send] Pipe={pipeName} TaskFile={options.TaskFile}", error);
        }
    }

    internal event EventHandler<StartupOptions>? Requested;

    internal async Task ListenAsync(Task initialized, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await server.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var reader = new StreamReader(server, leaveOpen: true);
                var line = await reader.ReadLineAsync(timeout.Token);
                if (line == null || JsonSerializer.Deserialize<StartupOptions>(line) is not { } options) continue;
                await initialized.WaitAsync(timeout.Token);
                await server.WriteAsync(new byte[] { 1 }, timeout.Token);
                if (!token.IsCancellationRequested) Requested?.Invoke(this, options);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or JsonException or OperationCanceledException)
            {
                Trace.WriteLine($"[FolderSync][Receive] Pipe={pipeName} Error={error}");
            }
        }
    }

    /// <summary>释放实例标识，使下一次启动可以创建主窗口。</summary>
    public void Dispose() => mutex.Dispose();
}
