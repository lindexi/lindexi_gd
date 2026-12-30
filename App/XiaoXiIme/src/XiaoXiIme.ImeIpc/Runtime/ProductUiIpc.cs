using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using dotnetCampus.Ipc.Exceptions;

namespace XiaoXiIme.ImeIpc;

public enum ProductUiCommand
{
    Open,
    Settings,
    Exit,
    About
}

public sealed record ProductUiNotification(ProductUiCommand Command);

public sealed class ProductUiIpc
{
    private const string Route = "XiaoXiIme.ProductUi";
    private readonly string _endpoint;
    public string MutexName { get; }

    /// <summary>Preserves the legacy ownership lock but separates the routed protocol by user and session.</summary>
    public ProductUiIpc(string profile = XiaoXiImeIpcOptions.DefaultServerName)
    {
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "\0" + profile)));
        MutexName = "Local\\XiaoXiIme_ProductUi_" + identity;
        _endpoint = "XiaoXiIme_UI_" + identity;
        if (OperatingSystem.IsWindows())
        {
            using var user = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            _endpoint += $"_{user.User?.Value}_{process.SessionId}";
        }
    }

    /// <summary>Starts the control endpoint for the lifetime of the owning UI.</summary>
    public IDisposable Listen(Action<ProductUiCommand> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        var server = XiaoXiImeIpcProviderFactory.CreateServerProvider(new XiaoXiImeIpcOptions(_endpoint));
        try
        {
            server.AddNotifyHandler<ProductUiNotification>(Route, message =>
            {
                if (message is not null && Enum.IsDefined(message.Command))
                {
                    dispatch(message.Command);
                }
            });
            server.StartServer();
            return server.IpcProvider;
        }
        catch
        {
            server.IpcProvider.Dispose();
            throw;
        }
    }

    /// <summary>Sends one notification without replay. Process exit is verified separately by the owner lock.</summary>
    public async Task SendAsync(ProductUiCommand command, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(command))
        {
            throw new ArgumentOutOfRangeException(nameof(command));
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var client = XiaoXiImeIpcProviderFactory.CreateClientProvider();
        using var lifetime = client.IpcProvider;
        try
        {
            client.StartServer();
            var proxy = await client.GetAndConnectClientAsync(_endpoint).WaitAsync(deadline.Token).ConfigureAwait(false);
            await proxy.NotifyAsync(Route, new ProductUiNotification(command)).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(Route, error);
        }
        catch (IpcException error)
        {
            throw new IOException(Route, error);
        }
    }
}
