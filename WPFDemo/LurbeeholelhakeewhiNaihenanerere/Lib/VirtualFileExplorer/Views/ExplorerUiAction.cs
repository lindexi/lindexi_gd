using System.Windows;

namespace VirtualFileExplorer.Views;

internal static class ExplorerUiAction
{
    internal static async Task RunAsync(Window? owner, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException exception) when (exception.InnerException is OperationCanceledException && owner is { IsVisible: true })
        {
            MessageBox.Show(owner, exception.Message, ExplorerMessages.Get("OperationCanceled"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken.IsCancellationRequested)
        {
            System.Diagnostics.Trace.TraceInformation(exception.Message);
        }
        catch (Exception exception) when (ExplorerMessages.IsFileOperationError(exception))
        {
            var title = ExplorerMessages.Get("OperationFailed");
            if (owner is not null)
            {
                MessageBox.Show(owner, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
