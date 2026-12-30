using Avalonia.Threading;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class ProductUiEntry : IDisposable
{
    private readonly Mutex _mutex;
    private readonly IDisposable? _listener;
    private Action<ProductUiCommand>? _open;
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
            if (!startup.Restart && !startup.DemandStart)
            {
                ipc.SendAsync(startup.Command).GetAwaiter().GetResult();
            }
        }
    }

    internal void Attach(Action<ProductUiCommand> open, Action exit)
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

    private void Dispatch(ProductUiCommand command)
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
        }
        else if (command == ProductUiCommand.Exit)
        {
            _exit();
        }
        else
        {
            _open(command);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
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
