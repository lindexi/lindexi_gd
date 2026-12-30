using Avalonia.Threading;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class ProductUiEntry : IDisposable
{
    private readonly Mutex _mutex;
    private readonly IDisposable? _listener;
    private Func<ProductUiCommand, Task>? _open;
    private Action? _exit;
    private ProductUiCommand? _pending;
    private bool _disposed;
    internal bool IsOwner { get; }

    internal ProductUiEntry(UiStartupOptions startup)
    {
        var ipc = new ProductUiIpc(startup.InstanceIdentity);
        _mutex = new Mutex(false, ipc.MutexName);
        try
        {
            // The predecessor releases ownership after its IPC listener and host have shut down.
            IsOwner = _mutex.WaitOne(startup.Restart ? 15000 : 0);
        }
        catch (AbandonedMutexException)
        {
            IsOwner = true;
        }
        catch
        {
            _mutex.Dispose();
            throw;
        }

        if (IsOwner)
        {
            try
            {
                _listener = ipc.Listen(command => Dispatcher.UIThread.Post(() => Dispatch(command)));
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        else
        {
            Dispose();
            if (startup.Restart) throw new TimeoutException($"等待输入法退出超时：Mutex={ipc.MutexName}，TimeoutMs=15000。");
            if (!startup.DemandStart)
            {
                ipc.SendAsync(startup.Command).GetAwaiter().GetResult();
            }
        }
    }

    internal void Attach(Action<ProductUiCommand> open, Action exit) => AttachAsyncHandler(command =>
    {
        open(command);
        return Task.CompletedTask;
    }, exit);

    internal void AttachAsyncHandler(Func<ProductUiCommand, Task> open, Action exit)
    {
        if (_disposed)
        {
            return;
        }

        _exit = exit;
        _open = open;
        if (_pending is { } pending)
        {
            _pending = null;
            Dispatch(pending);
        }
    }

    internal event Action<ProductUiCommand, Exception>? CommandFailed;

    private async void Dispatch(ProductUiCommand command)
    {
        if (_disposed)
        {
            return;
        }

        if (_open is null || _exit is null)
        {
            if (_pending != ProductUiCommand.Exit)
            {
                _pending = command;
            }
            return;
        }

        try
        {
            if (command == ProductUiCommand.Exit) _exit();
            else await _open(command);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.Runtime.InteropServices.ExternalException or TimeoutException
                                      or OperationCanceledException or dotnetCampus.Ipc.Exceptions.IpcException
                                      or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            CommandFailed?.Invoke(command, error);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CommandFailed = null;
        _open = null;
        _exit = null;
        _pending = null;
        try
        {
            _listener?.Dispose();
        }
        finally
        {
            if (IsOwner)
            {
                _mutex.ReleaseMutex();
            }
            _mutex.Dispose();
        }
    }
}
