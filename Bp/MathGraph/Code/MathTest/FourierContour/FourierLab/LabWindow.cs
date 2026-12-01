using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FourierContour;
using Microsoft.Win32;

namespace FourierLab;

/// <summary>为傅里叶分解可视化提供共享的编辑和轨迹回放工作台。</summary>
public partial class LabWindow : Window
{
    private const int CoefficientCount = 2 + 4 * ContourData.Order;
    private const int StepsPerCycle = 360;
    private readonly Action<float[], double, int> _updateLeft;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1.0 / 60)
    };
    private readonly bool[] _enabled = new bool[ContourData.Order];
    private float[] _coefficients = CreateExample();
    private float[] _masked = [];
    private (double X, double Y)[] _samples = [];
    private CancellationTokenSource? _import;
    private bool _updatingEditor;

    /// <summary>使用调用方的画布显示分解；回调接收独立的屏蔽后系数快照、弧度和当前阶。</summary>
    public LabWindow(string title, string description, FrameworkElement decomposition, Action<float[], double, int> updateLeft)
    {
        ArgumentNullException.ThrowIfNull(decomposition);
        ArgumentNullException.ThrowIfNull(updateLeft);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(description);

        _updateLeft = updateLeft;
        InitializeLayout(title, description, decomposition);
        _order.SelectedIndex = 0;

        _play.Click += (_, _) => TogglePlayback();
        _step.Click += (_, _) => { _timer.Stop(); Advance(); };
        _reset.Click += (_, _) => ResetPlayback();
        _example.Click += (_, _) =>
        {
            SetCoefficients(CreateExample(), LabText.Get("ExampleSource"));
            _importMessage.Text = string.Empty;
        };
        _load.Click += LoadPredictionAsync;
        _apply.Click += (_, _) => ApplyEditor();
        _order.SelectionChanged += (_, _) => { RefreshEditor(); PublishFrame(); };
        _orderEnabled.Checked += (_, _) => ChangeEnabled(true);
        _orderEnabled.Unchecked += (_, _) => ChangeEnabled(false);
        foreach (TextBox field in _fields)
        {
            field.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    args.Handled = true;
                    ApplyEditor();
                }
            };
        }

        _timer.Tick += (_, _) => Advance();
        Closed += (_, _) => { _timer.Stop(); _import?.Cancel(); };
        SetCoefficients(_coefficients, LabText.Get("ExampleSource"));
        decomposition.SizeChanged += OnDecompositionSizeChanged;
        Closed += (_, _) => decomposition.SizeChanged -= OnDecompositionSizeChanged;
    }

    /// <summary>当前采样步，复位为 0，闭合时等于 <see cref="CycleStepCount"/>。</summary>
    public int CurrentStep { get; private set; }

    /// <summary>一圈的步数，不含第 0 步起点。</summary>
    public int CycleStepCount => StepsPerCycle;

    /// <summary>图像坐标中的当前点；Y 向下为正。</summary>
    public Point PreviewPosition { get; private set; }

    private int SelectedOrder => _order.SelectedIndex + 1;

    /// <summary>复制一组完整的系数用于独立编辑，并将绘制进度重置到起点。</summary>
    protected void SetCoefficients(float[] values, string source)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (values.Length != CoefficientCount || !Array.TrueForAll(values, float.IsFinite))
        {
            throw new ArgumentException(LabText.Get("InvalidFormat"), nameof(values));
        }
        _coefficients = (float[])values.Clone();
        Array.Fill(_enabled, true);
        _source.Text = source;
        _source.ToolTip = source;
        RefreshEditor();
        RebuildTrajectory();
    }

    private static float[] CreateExample()
    {
        var values = new float[CoefficientCount];
        values[0] = 0.5f;
        values[1] = 0.5f;
        SetOrder(1, 0.30f, 0, 0, 0.26f);
        SetOrder(2, 0.04f, -0.025f, -0.035f, 0.02f);
        SetOrder(4, 0.067f, 0.015f, -0.024f, 0.062f);
        SetOrder(7, -0.015f, 0.02f, 0.018f, -0.014f);
        return values;

        void SetOrder(int order, float a, float b, float c, float d)
        {
            int offset = 2 + 4 * (order - 1);
            (values[offset], values[offset + 1], values[offset + 2], values[offset + 3]) = (a, b, c, d);
        }
    }

    private void RebuildTrajectory()
    {
        _masked = (float[])_coefficients.Clone();
        for (int i = 0; i < _enabled.Length; i++)
        {
            if (!_enabled[i])
            {
                Array.Clear(_masked, 2 + 4 * i, 4);
            }
        }

        _samples = new (double X, double Y)[StepsPerCycle + 1];
        ContourData.Decode(_masked, StepsPerCycle).CopyTo(_samples, 0);
        _samples[^1] = _samples[0];
        _trajectory.SetSamples(_samples);
        ResetPlayback();
    }

    private void ResetPlayback()
    {
        _timer.Stop();
        CurrentStep = 0;
        PublishFrame();
    }

    private void TogglePlayback()
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
        else if (CurrentStep < StepsPerCycle)
        {
            _timer.Start();
        }

        UpdatePlaybackControls();
    }

    private void Advance()
    {
        if (CurrentStep < StepsPerCycle)
        {
            CurrentStep++;
        }

        if (CurrentStep == StepsPerCycle)
        {
            _timer.Stop();
        }

        PublishFrame();
    }

    private void PublishFrame()
    {
        var (x, y) = _samples[CurrentStep];
        PreviewPosition = new Point(x, y);
        _trajectory.SetStep(CurrentStep);
        _stepValue.Text = LabText.Format("StepValue", CurrentStep, StepsPerCycle, CurrentAngle);
        _positionValue.Text = LabText.Format("PositionValue", x, y);
        UpdatePlaybackControls();
        UpdateDecomposition();
    }

    private double CurrentAngle => Math.Tau * CurrentStep / StepsPerCycle;

    private void OnDecompositionSizeChanged(object sender, SizeChangedEventArgs args) => UpdateDecomposition();

    private void UpdateDecomposition() => _updateLeft((float[])_masked.Clone(), CurrentAngle, SelectedOrder);

    private void UpdatePlaybackControls()
    {
        bool completed = CurrentStep == StepsPerCycle;
        _play.Content = LabText.Get(_timer.IsEnabled ? "Pause" : "Play");
        _play.IsEnabled = !completed;
        _step.IsEnabled = !completed;
        _playbackState.Text = LabText.Get(completed ? "Completed" : _timer.IsEnabled ? "Playing" :
            CurrentStep == 0 ? "Ready" : "Paused");
    }

    private void RefreshEditor()
    {
        int offset = 2 + 4 * (SelectedOrder - 1);
        _updatingEditor = true;
        _orderEnabled.IsChecked = _enabled[SelectedOrder - 1];
        for (int i = 0; i < _fields.Length; i++)
        {
            _fields[i].Text = _coefficients[i < 2 ? i : offset + i - 2].ToString("R", CultureInfo.InvariantCulture);
        }
        _editorMessage.Text = string.Empty;
        _updatingEditor = false;
    }

    private void ChangeEnabled(bool enabled)
    {
        if (!_updatingEditor)
        {
            _enabled[SelectedOrder - 1] = enabled;
            RebuildTrajectory();
        }
    }

    private void ApplyEditor()
    {
        Span<float> values = stackalloc float[_fields.Length];
        for (int i = 0; i < _fields.Length; i++)
        {
            if (!float.TryParse(_fields[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !float.IsFinite(values[i]))
            {
                _editorMessage.Text = LabText.Get("InvalidNumber");
                _fields[i].Focus();
                _fields[i].SelectAll();
                return;
            }
        }

        values[..2].CopyTo(_coefficients);
        values[2..].CopyTo(_coefficients.AsSpan(2 + 4 * (SelectedOrder - 1)));
        RebuildTrajectory();
        _editorMessage.Text = LabText.Get("Applied");
    }

    private async void LoadPredictionAsync(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = LabText.Get("FileFilter"), Title = LabText.Get("Load"), FileName = "prediction.json" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _timer.Stop();
        UpdatePlaybackControls();
        using var cancellation = new CancellationTokenSource();
        _import = cancellation;
        _load.IsEnabled = false;
        _example.IsEnabled = false;
        _importMessage.Text = LabText.Get("Loading");
        float[] values;
        try
        {
            values = await PredictionFile.ReadAsync(dialog.FileName, CoefficientCount, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (InvalidDataException error)
        {
            _importMessage.Text = error.Message;
            return;
        }
        catch (JsonException)
        {
            _importMessage.Text = LabText.Get("InvalidFormat");
            return;
        }
        catch (IOException)
        {
            _importMessage.Text = LabText.Get("ReadError");
            return;
        }
        catch (UnauthorizedAccessException)
        {
            _importMessage.Text = LabText.Get("ReadError");
            return;
        }
        finally
        {
            _import = null;
            if (!cancellation.IsCancellationRequested)
            {
                _load.IsEnabled = true;
                _example.IsEnabled = true;
            }
        }

        if (!cancellation.IsCancellationRequested)
        {
            SetCoefficients(values, LabText.Format("FileSource", Path.GetFileName(dialog.FileName)));
            _importMessage.Text = LabText.Get("Imported");
        }
    }
}
