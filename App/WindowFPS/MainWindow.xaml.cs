using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;

namespace WindowFPS;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private WindowTarget? _target;
    private ProcessFrameMonitor? _process;
    private IDirect3DDevice? _device;
    private WindowCapture? _capture;
    private bool _seenSubmissions;
    private bool _seenCaptureFrames;

    public MainWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += OnUpdate;
        UpdateStats();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (SystemParameters.HighContrast)
        {
            SetResourceReference(BackgroundProperty, SystemColors.WindowBrushKey);
        }
        else if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) &&
                 PresentationSource.FromVisual(this) is HwndSource source && NativeMethods.TryEnableLightMica(source.Handle))
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
        }
    }

    internal void ShowAutomationOverlay(string title)
    {
        ShowActivated = false;
        ShowInTaskbar = false;
        Actions.Visibility = ChartPanel.Visibility = CaptureStats.Visibility = Visibility.Collapsed;
        SubmitMetric.Visibility = ProcessStatus.Visibility = Visibility.Collapsed;
        Grid.SetColumn(CaptureStatus, 0);
        Grid.SetColumnSpan(CaptureStatus, 2);
        CaptureStatus.HorizontalAlignment = HorizontalAlignment.Left;
        SetTargetTitle(title);
        RenderReading(false, null);

        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!NativeMethods.TryConfigureAutomationOverlay(handle))
        {
            Close();
            return;
        }

        HwndSource.FromHwnd(handle)?.AddHook(PreventMouseActivation);
        Show();
    }

    private static nint PreventMouseActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int wmMouseActivate = 0x0021;
        const int maNoActivate = 3;
        if (message == wmMouseActivate)
        {
            handled = true;
            return maNoActivate;
        }

        return 0;
    }

    private void OnPickWindow(object sender, RoutedEventArgs e)
    {
        WindowTarget? target;
        try
        {
            var picker = new WindowPicker(this, NativeMethods.GetWindowTargets());
            target = picker.ShowDialog() == true ? picker.SelectedTarget : null;
        }
        catch (Win32Exception ex)
        {
            Trace.TraceError($"[MainWindow][SelectTarget] Error={ex}");
            ShowMessage("WindowListFailed");
            return;
        }

        if (target is null)
        {
            return;
        }
        if (NativeMethods.GetWindowProcessId(target.Handle) != target.ProcessId)
        {
            ShowMessage("TargetClosed");
            return;
        }

        StopProcess();
        StopCapture();
        ResetHistory();
        _target = target;
        SetTargetTitle(target.Title, target.ProcessId);
        PickButton.Content = Text("ChangeWindow");
        StartProcess(target);
        StartCapture(target);
        _timer.Start();
        UpdateReading();
    }

    private void StartProcess(WindowTarget target)
    {
        try
        {
            _process = new ProcessFrameMonitor(target.ProcessId);
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or UnauthorizedAccessException or
                                   InvalidOperationException or IOException or NotSupportedException)
        {
            Trace.TraceError($"[MainWindow][StartTrace] ProcessId={target.ProcessId} Error={ex}");
            var denied = ex is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 };
            SetStatus(ProcessStatus, Text(denied ? "TraceDenied" : "TraceFailed"), denied ? Text("TraceDeniedHint") : ex.Message);
        }
    }

    private void StartCapture(WindowTarget target)
    {
        if (!GraphicsCaptureSession.IsSupported())
        {
            SetStatus(CaptureStatus, Text("CaptureUnavailable"));
            return;
        }

        var operation = nameof(NativeMethods.CreateCaptureItem);
        try
        {
            var item = NativeMethods.CreateCaptureItem(target.Handle);
            operation = nameof(NativeMethods.CreateCaptureDevice);
            _device ??= NativeMethods.CreateCaptureDevice();
            operation = nameof(WindowCapture);
            _capture = new WindowCapture(item, _device);
        }
        catch (Exception ex) when (ex is ExternalException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError($"[MainWindow][StartCapture] Operation={operation} ProcessId={target.ProcessId} WindowHandle=0x{target.Handle:X} HResult=0x{ex.HResult:X8} Error={ex}");
            StopCapture();
            SetStatus(CaptureStatus, Text("CaptureStartFailed"), FormatCaptureError(ex.HResult));
        }
    }

    private void OnUpdate(object? sender, EventArgs e) => UpdateReading();

    private void UpdateReading()
    {
        if (_target is not { } target)
        {
            return;
        }
        if (NativeMethods.GetWindowProcessId(target.Handle) != target.ProcessId)
        {
            _timer.Stop();
            _target = null;
            Title = Text("AppTitle");
            StopProcess();
            StopCapture();
            ResetHistory();
            SetStatus(ProcessStatus, Text("TargetClosed"));
            return;
        }

        double? submitFps = null;
        double? captureFps = null;
        if (_process is { } process)
        {
            if (process.Stopped)
            {
                StopProcess();
                SetStatus(ProcessStatus, Text("TraceFailed"));
            }
            else
            {
                var fps = process.GetReading();
                _seenSubmissions |= fps.HasValue;
                submitFps = fps.HasValue ? fps.Value : _seenSubmissions ? 0 : null;
            }
        }

        if (_capture is { } capture)
        {
            var (stopped, fps) = capture.GetReading();
            var failureCode = capture.FailureCode;
            if (stopped)
            {
                StopCapture();
            }
            else
            {
                _seenCaptureFrames |= fps.HasValue;
                captureFps = fps ?? (_seenCaptureFrames ? 0 : null);
            }
            UpdateCaptureStatus(stopped, failureCode);
        }

        Chart.AddSample(submitFps, captureFps);
        ChartScale.Text = Chart.Scale.ToString("0", CultureInfo.CurrentCulture);
        SubmitReading.Text = FormatFps(submitFps);
        Reading.Text = FormatFps(captureFps);
        UpdateStats();
    }

    private void ResetHistory()
    {
        _seenSubmissions = _seenCaptureFrames = false;
        Chart.Reset();
        ChartScale.Text = Chart.Scale.ToString("0", CultureInfo.CurrentCulture);
        UpdateStats();
    }

    private void UpdateStats()
    {
        SubmitP90.Text = FormatStat("P90Label", Chart.Submit.P90);
        CaptureP90.Text = FormatStat("P90Label", Chart.Capture.P90);
        SubmitAverage.Text = FormatStat("AverageLabel", Chart.Submit.Average);
        CaptureAverage.Text = FormatStat("AverageLabel", Chart.Capture.Average);
        SubmitPeak.Text = FormatStat("PeakLabel", Chart.Submit.Peak);
        CapturePeak.Text = FormatStat("PeakLabel", Chart.Capture.Peak);
    }

    private string FormatStat(string label, double? fps) => $"{Text(label)} {FormatFps(fps)}";

    private string FormatFps(double? fps) => fps?.ToString("0.#", CultureInfo.CurrentCulture) ?? Text("NoReading");

    private void StopProcess()
    {
        try
        {
            _process?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or InvalidOperationException or UnauthorizedAccessException)
        {
            Trace.TraceError($"[MainWindow][StopTrace] ProcessId={_target?.ProcessId} Error={ex}");
        }
        finally
        {
            _process = null;
            SubmitReading.Text = Text("NoReading");
            SetStatus(ProcessStatus, string.Empty);
        }
    }

    private void StopCapture()
    {
        try
        {
            _capture?.Dispose();
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            Trace.TraceError($"[MainWindow][StopCapture] ProcessId={_target?.ProcessId} Error={ex}");
        }
        finally
        {
            _capture = null;
            Reading.Text = Text("NoReading");
            SetStatus(CaptureStatus, string.Empty);
            try
            {
                _device?.Dispose();
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
            {
                Trace.TraceError($"[MainWindow][ReleaseCaptureDevice] ProcessId={_target?.ProcessId} Error={ex}");
            }
            finally
            {
                _device = null;
            }
        }
    }

    private void SetTargetTitle(string title, int? processId = null)
    {
        var name = string.IsNullOrWhiteSpace(title) ? Text("UnnamedWindow") : title;
        Title = processId is int pid
            ? string.Format(CultureInfo.CurrentCulture, Text("MonitoringWindowTitle"), name, pid)
            : string.Format(CultureInfo.CurrentCulture, Text("CapturingWindowTitle"), name);
    }

    internal void RenderReading(bool stopped, double? fps, int? failureCode = null)
    {
        Reading.Text = fps?.ToString("0", CultureInfo.CurrentCulture) ?? Text("NoReading");
        UpdateCaptureStatus(stopped, failureCode);
    }

    private void UpdateCaptureStatus(bool stopped, int? failureCode) =>
        SetStatus(CaptureStatus, failureCode is int code ? FormatCaptureError(code) :
            stopped ? Text("TargetClosed") : string.Empty);

    private string FormatCaptureError(int code) => string.Format(CultureInfo.CurrentCulture, Text("CaptureReadFailed"), code);

    private static void SetStatus(TextBlock block, string text, string? detail = null)
    {
        if (block.Text != text)
        {
            block.Text = text;
        }
        block.ToolTip = detail;
    }

    private string Text(string key) => (string)FindResource(key);

    private void ShowMessage(string key) => MessageBox.Show(this, Text(key), Text("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _timer.Tick -= OnUpdate;
        StopProcess();
        StopCapture();
        base.OnClosed(e);
    }
}
