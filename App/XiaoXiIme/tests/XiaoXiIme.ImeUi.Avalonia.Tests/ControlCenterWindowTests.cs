using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace XiaoXiIme.ImeUi.Avalonia.Tests;

public sealed class ControlCenterWindowTests : IDisposable
{
    private readonly Installation _installation = new();
    private ControlCenterWindow? _createdWindow;
    private ControlCenterWindow Window => _createdWindow ??= new ControlCenterWindow(_installation);

    [AvaloniaTheory]
    [InlineData(InstallationStatus.Installed, "小希输入法已安装")]
    [InlineData(InstallationStatus.Missing, "尚未安装小希输入法")]
    [InlineData(InstallationStatus.Broken, "输入法安装存在异常")]
    public void ShowsDetectionResult(InstallationStatus status, string title)
    {
        Show(status);
        Assert.Equal(title, Title);
        Assert.True(Visible<Button>("SettingsButton").IsEffectivelyEnabled);
        Capture(status.ToString());
    }

    [AvaloniaFact]
    public void ShowsCheckingUntilDetectionCompletes()
    {
        Show();
        Assert.Equal("正在检测输入法状态", Title);
        Capture("Checking");

        _installation.Detection.SetResult(InstallationStatus.Missing);
        Refresh();
        Visible<Button>("InstallButton");
    }

    [AvaloniaFact]
    public void ShowsUnknownWhenDetectionFails()
    {
        Show(InstallationStatus.Unknown);
        Assert.Equal("无法确定输入法状态", Title);
        Capture("Unknown");
    }

    [AvaloniaFact]
    public void DetectionReadErrorAllowsRetry()
    {
        _installation.Detection.SetException(new IOException("读取输入法注册信息失败。"));
        Show();
        Assert.Equal("无法确定输入法状态", Title);
        _installation.Detection = new();
        _installation.Detection.SetResult(InstallationStatus.Installed);
        Click("RetryDetectionButton");
        Assert.Equal("小希输入法已安装", Title);
    }

    [AvaloniaFact]
    public void CancelledInstallationCanBeRetried()
    {
        Show(InstallationStatus.Missing);
        Click("InstallButton");
        _installation.Result.SetCanceled();
        Refresh();
        Assert.Equal("安装失败", Title);
        _installation.Result = new();
        _installation.Result.SetResult(true);
        Click("RetryButton");
        Assert.Equal("安装成功", Title);
    }

    [AvaloniaFact]
    public async Task ShowsInstallingWhileInstallationIsPending()
    {
        Show(InstallationStatus.Missing);
        Click("InstallButton");
        Assert.Equal(1, _installation.InstallCalls);
        Assert.Equal("正在安装小希输入法", Title);
        var progress = Visible<ProgressBar>("Progress");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (progress.Value < 10) await Task.Delay(50, timeout.Token);
        Refresh();
        Assert.InRange(progress.Value, 10, 99);
        Capture("Installing");
        _installation.Result.SetResult(true);
        Refresh();
    }

    [AvaloniaTheory]
    [InlineData(true, "DoneButton", "Success")]
    [InlineData(false, "RetryButton", "Failure")]
    public void OffersActionForInstallationResult(bool success, string action, string screenshot)
    {
        _installation.Result.SetResult(success);
        Show(InstallationStatus.Missing);
        Click("InstallButton");
        Assert.Equal(1, _installation.InstallCalls);
        Assert.True(Visible<Button>(action).IsEffectivelyEnabled);
        Capture(screenshot);
    }

    [AvaloniaFact]
    public void RetryAfterFailureRunsInstallerAgain()
    {
        _installation.Result.SetResult(false);
        Show(InstallationStatus.Missing);
        Click("InstallButton");
        Click("RetryButton");
        Assert.Equal(2, _installation.InstallCalls);
    }

    [AvaloniaFact]
    public void DoneReturnsToInstalledOverview()
    {
        _installation.Result.SetResult(true);
        Show(InstallationStatus.Missing);
        Click("InstallButton");
        Click("DoneButton");
        Assert.Equal("小希输入法已安装", Title);
    }

    [AvaloniaFact]
    public void MaintenanceShowsLogActions()
    {
        Show(InstallationStatus.Installed);
        Click("MaintenanceButton");
        Visible<Button>("LatestButton");
        Capture("Maintenance");
    }

    [AvaloniaFact]
    public void CancellingConfirmationDoesNotStartInstallation()
    {
        Show(InstallationStatus.Installed);
        var installedTitle = Title;
        Click("ReinstallButton");
        Visible<Button>("CancelButton");
        Capture("Confirm");
        Click("CancelButton");
        Assert.DoesNotContain(Window.GetVisualDescendants().OfType<Button>(), b => b.Name == "CancelButton" && b.IsEffectivelyVisible);
        Assert.Equal(installedTitle, Title);
        Assert.Equal(0, _installation.InstallCalls);
    }

    private string? Title => Visible<TextBlock>("StatusTitle").Text;

    private void Show(InstallationStatus? status = null)
    {
        if (status.HasValue)
            _installation.Detection.SetResult(status.Value);
        Window.Show();
        Refresh();
    }

    private static void Refresh()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private T Visible<T>(string name) where T : Control =>
        Assert.Single(Window.GetVisualDescendants().OfType<T>(), c => c.Name == name && c.IsEffectivelyVisible);

    private void Click(string name)
    {
        var button = Visible<Button>(name);
        Assert.True(button.IsEffectivelyEnabled);
        var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, Window)
            ?? throw new InvalidOperationException($"无法定位按钮 {name}。");
        Window.MouseMove(point);
        Window.MouseDown(point, MouseButton.Left);
        Window.MouseUp(point, MouseButton.Left);
        Refresh();
    }

    private void Capture(string state)
    {
        Visible<Button>("SettingsButton");
        using var frame = Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Screenshots"));
        frame.Save(Path.Combine(directory.FullName, $"{state}.png"));
    }

    public void Dispose() => _createdWindow?.Close();

    private sealed class Installation : IInputMethodInstallation
    {
        internal TaskCompletionSource<InstallationStatus> Detection { get; set; } = new();
        internal TaskCompletionSource<bool> Result { get; set; } = new();
        internal int InstallCalls { get; private set; }

        public Task<InstallationStatus> DetectAsync() => Detection.Task;

        public Task<bool> InstallAsync()
        {
            InstallCalls++;
            return Result.Task;
        }
    }
}
