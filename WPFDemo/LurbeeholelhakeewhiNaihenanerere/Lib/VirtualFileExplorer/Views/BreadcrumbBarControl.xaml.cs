using System.Windows.Controls;
using System.Windows.Input;
using VirtualFileExplorer.ViewModels;

namespace VirtualFileExplorer.Views;

public partial class BreadcrumbBarControl : UserControl
{
    public BreadcrumbBarControl()
    {
        InitializeComponent();
    }

    private async void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not FileExplorerViewModel { IsBusy: false } viewModel)
        {
            return;
        }

        e.Handled = true;
        var address = AddressBox.Text;
        await viewModel.RunUiActionAsync(() => viewModel.NavigateToAddressAsync(address));
        AddressBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }
}
