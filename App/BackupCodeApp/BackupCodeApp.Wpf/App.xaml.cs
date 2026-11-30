using System.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace BackupCodeApp.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var theme = ApplicationThemeManager.GetSystemTheme() switch
        {
            SystemTheme.Dark or SystemTheme.Glow or SystemTheme.CapturedMotion => ApplicationTheme.Dark,
            SystemTheme.HCWhite or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2 => ApplicationTheme.HighContrast,
            _ => ApplicationTheme.Light
        };
        ApplicationThemeManager.Apply(theme, WindowBackdropType.None);
        base.OnStartup(e);
    }
}
