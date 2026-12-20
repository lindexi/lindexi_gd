using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WindowFPS;

public partial class WindowPicker : Window
{
    internal WindowPicker(Window owner, IReadOnlyList<WindowTarget> windows)
    {
        InitializeComponent();
        Owner = owner;
        Targets.ItemsSource = windows;
        Targets.SelectedIndex = windows.Count == 0 ? -1 : 0;
        Confirm.IsEnabled = windows.Count > 0;
        EmptyMessage.Visibility = windows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Targets.Visibility = windows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) => Targets.Focus();
    }

    internal WindowTarget? SelectedTarget => Targets.SelectedItem as WindowTarget;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (SystemParameters.HighContrast)
        {
            SetResourceReference(BackgroundProperty, SystemColors.WindowBrushKey);
        }
        else if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source &&
                 OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && NativeMethods.TryEnableLightMica(source.Handle))
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
        }
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (SelectedTarget is not null)
        {
            DialogResult = true;
        }
    }

    private void OnTargetDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Targets, source) is ListBoxItem)
        {
            OnConfirm(sender, e);
        }
    }
}
