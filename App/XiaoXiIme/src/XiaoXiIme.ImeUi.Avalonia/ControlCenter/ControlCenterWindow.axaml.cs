using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace XiaoXiIme.ImeUi.Avalonia;

public sealed partial class ControlCenterWindow : Window
{
    private readonly IInputMethodInstallation _installation;

    /// <summary>打开当前发行包的输入法中控。</summary>
    public ControlCenterWindow() : this(new WindowsInstallation()) { }

    /// <summary>使用指定的系统安装服务管理输入法。</summary>
    public ControlCenterWindow(IInputMethodInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        _installation = installation;
        InitializeComponent();
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? string.Empty;
        VersionLabel.Text = LocalizedText.Current.ControlCenter.Version.ToString(version);
    }

    private async void OnOpened(object? sender, EventArgs e) => await DetectAsync();
    private async void RetryDetection(object? sender, RoutedEventArgs e) => await DetectAsync();

    private async Task DetectAsync()
    {
        DataContext = InstallationPresentation.Detecting;
        ErrorNotice.IsVisible = false;
        InstallationStatus status;
        try
        {
            status = await _installation.DetectAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                      or ArgumentException or InvalidOperationException or NotSupportedException
                                      or System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException)
        {
            ControlCenterLogs.WriteError(nameof(DetectAsync), error);
            status = InstallationStatus.Unknown;
        }
        DataContext = InstallationPresentation.From(status);
    }

    private async void Install(object? sender, RoutedEventArgs e)
    {
        ErrorNotice.IsVisible = false;
        Progress.Value = 0;
        DataContext = InstallationPresentation.InProgress;
        DataContext = InstallationPresentation.Result(await InstallWithProgressAsync());
    }

    private async Task<bool> InstallWithProgressAsync()
    {
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => Progress.Value = Math.Min(99, elapsed.Elapsed.TotalSeconds * 10);
        timer.Start();
        try
        {
            return await _installation.InstallAsync();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
                                      or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                      or System.Security.SecurityException or OperationCanceledException or TimeoutException)
        {
            ControlCenterLogs.WriteError(nameof(IInputMethodInstallation.InstallAsync), error);
            return false;
        }
        finally
        {
            timer.Stop();
        }
    }

    private void Done(object? sender, RoutedEventArgs e) => DataContext = InstallationPresentation.From(InstallationStatus.Installed);
    private void DismissSuccess(object? sender, RoutedEventArgs e) => SuccessNotice.SetCurrentValue(IsVisibleProperty, false);
    private void DismissError(object? sender, RoutedEventArgs e) => ErrorNotice.IsVisible = false;
    private void ToggleMaintenance(object? sender, RoutedEventArgs e) => MaintenanceMenu.IsVisible = !MaintenanceMenu.IsVisible;

    private void ConfirmReinstall(object? sender, RoutedEventArgs e)
    {
        Confirmation.IsVisible = true;
        CancelButton.Focus();
    }

    private void Cancel(object? sender, RoutedEventArgs e)
    {
        Confirmation.IsVisible = false;
        ReinstallButton.Focus();
    }

    private void OpenSettings(object? sender, RoutedEventArgs e) => Open(ControlCenterNavigation.OpenSettings, LocalizedText.Current.Product.Settings);
    private void OpenDictionary(object? sender, RoutedEventArgs e) => Open(ControlCenterNavigation.OpenDictionary, LocalizedText.Current.ControlCenter.Experience);
    private void OpenAbout(object? sender, RoutedEventArgs e) => Open(ControlCenterNavigation.OpenAbout, LocalizedText.Current.ControlCenter.About);
    private void OpenLogs(object? sender, RoutedEventArgs e) => Open(ControlCenterLogs.OpenDirectory, LocalizedText.Current.ControlCenter.OpenLogs);
    private void OpenLatest(object? sender, RoutedEventArgs e) => Open(ControlCenterLogs.OpenLatest, LocalizedText.Current.ControlCenter.Latest);
    private void ShowDetails(object? sender, RoutedEventArgs e) => Open(ControlCenterLogs.OpenInstallationLog, LocalizedText.Current.ControlCenter.Details);

    private void Open(Action open, string label)
    {
        try
        {
            ErrorNotice.IsVisible = false;
            open();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
                                      or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                      or System.Security.SecurityException)
        {
            ShowError(open.Method.Name, label, error);
        }
    }

    private async void Collect(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"XiaoXiIme-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip",
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            var path = file.TryGetLocalPath() ?? throw new NotSupportedException($"无法将诊断包写入非本地路径：{file.Path}");
            await ControlCenterLogs.CollectAsync(path);
            ErrorNotice.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
            ErrorNotice.IsVisible = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                                      or System.Runtime.InteropServices.ExternalException or InvalidOperationException
                                      or ArgumentException or System.Security.SecurityException or InvalidDataException)
        {
            ShowError(nameof(Collect), LocalizedText.Current.ControlCenter.CollectAction, error);
        }
    }

    private void ShowError(string operation, string label, Exception error)
    {
        ControlCenterLogs.WriteError(operation, error);
        ErrorText.Text = LocalizedText.Current.ControlCenter.Failed.ToString(label);
        ErrorNotice.IsVisible = true;
    }

    private void DragTitle(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(e);
    }

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object? sender, RoutedEventArgs e) => ToggleMaximize();
    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();
}
