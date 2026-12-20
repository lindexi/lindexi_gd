using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace FourierProjections3D.Wpf;

/// <summary>在同一相位显示各轴投影与三维轨迹。</summary>
public partial class MainWindow : Window
{
    private const int OrderCount = 24;
    private const int OffsetCount = 3;
    private const int CoefficientsPerOrder = 6;
    private const int StepsPerCycle = 360;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1.0 / 60)
    };
    private readonly AxisProjectionsView _axisProjections = new();
    private readonly SpatialViewport _viewport = new();
    private readonly bool[] _orderEnabled = new bool[OrderCount];
    private readonly double[] _coefficients = CreateExample();
    private readonly TextBox[] _fields;
    private double[] _activeCoefficients = [];
    private Point3D[] _samples = [];
    private bool _refreshingEditor;

    /// <summary>打开内置非平面示例，停在第 0 步和初始视角。</summary>
    public MainWindow()
    {
        InitializeComponent();
        AxisProjectionsHost.Children.Add(_axisProjections);
        SpatialViewportHost.Children.Add(_viewport);

        _fields = [OffsetX, OffsetY, OffsetZ, Ax, Bx, Ay, By, Az, Bz];
        Array.Fill(_orderEnabled, true);
        OrderSelector.ItemsSource = Enumerable.Range(1, OrderCount);
        OrderSelector.SelectedIndex = 0;
        RefreshEditor();
        RebuildCurve();
        ApplyRotation();

        PlayButton.Click += (_, _) => TogglePlayback();
        StepButton.Click += (_, _) => { _timer.Stop(); Advance(); };
        ResetButton.Click += (_, _) => ResetPlayback();
        ApplyButton.Click += (_, _) => ApplyEditor();
        OrderSelector.SelectionChanged += (_, _) =>
        {
            if (OrderSelector.SelectedIndex >= 0)
            {
                RefreshEditor();
                UpdateAxisProjections();
            }
        };
        OrderEnabledCheckBox.Checked += (_, _) => ChangeOrderEnabled(true);
        OrderEnabledCheckBox.Unchecked += (_, _) => ChangeOrderEnabled(false);
        foreach (TextBox field in _fields)
        {
            field.KeyDown += OnFieldKeyDown;
        }

        RotationX.ValueChanged += (_, _) => ApplyRotation();
        RotationY.ValueChanged += (_, _) => ApplyRotation();
        RotationZ.ValueChanged += (_, _) => ApplyRotation();
        RestoreViewButton.Click += (_, _) => RestoreView();
        _timer.Tick += (_, _) => Advance();
        _axisProjections.SizeChanged += (_, _) => UpdateAxisProjections();
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>当前采样步；重置为 0，闭合时为 360。</summary>
    public int CurrentStep { get; private set; }

    /// <summary>当前采样点的标准三维坐标，不受视角旋转影响。</summary>
    public Point3D PreviewPosition { get; private set; }

    private int SelectedOrder => OrderSelector.SelectedIndex + 1;

    private static int OrderOffset(int order) => OffsetCount + CoefficientsPerOrder * (order - 1);

    private static double RadiansAt(int step) => Math.Tau * step / StepsPerCycle;

    private static double[] CreateExample()
    {
        var values = new double[OffsetCount + CoefficientsPerOrder * OrderCount];
        // The independent second harmonic on Z prevents the first-order XY loop from lying in a plane.
        values[OrderOffset(1)] = 1.25;
        values[OrderOffset(1) + 3] = 1.0;
        values[OrderOffset(2) + 5] = 0.65;
        values[OrderOffset(3)] = 0.25;
        values[OrderOffset(3) + 3] = -0.2;
        return values;
    }

    private void RebuildCurve()
    {
        _activeCoefficients = (double[])_coefficients.Clone();
        for (int order = 1; order <= OrderCount; order++)
        {
            if (!_orderEnabled[order - 1])
            {
                Array.Clear(_activeCoefficients, OrderOffset(order), CoefficientsPerOrder);
            }
        }

        var samples = new Point3D[StepsPerCycle + 1];
        for (int step = 0; step < StepsPerCycle; step++)
        {
            samples[step] = SpatialFourier.Evaluate(_activeCoefficients, RadiansAt(step));
        }
        samples[^1] = samples[0];
        _samples = samples;
        _viewport.SetCurve(samples);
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
        PreviewPosition = _samples[CurrentStep];
        _viewport.SetStep(CurrentStep);
        UpdateAxisProjections();
        StepValue.Text = Format("FrameFormat", CurrentStep, StepsPerCycle, RadiansAt(CurrentStep));
        PositionValue.Text = Format("PositionFormat", PreviewPosition.X, PreviewPosition.Y, PreviewPosition.Z);
        UpdatePlaybackControls();
    }

    private void UpdateAxisProjections()
    {
        if (SelectedOrder > 0)
        {
            _axisProjections.Update((double[])_activeCoefficients.Clone(), RadiansAt(CurrentStep), SelectedOrder);
        }
    }

    private void UpdatePlaybackControls()
    {
        bool completed = CurrentStep == StepsPerCycle;
        PlayButton.Content = TextFor(_timer.IsEnabled ? "Pause" : "Play");
        PlayButton.IsEnabled = !completed;
        StepButton.IsEnabled = !completed;
        PlaybackState.Text = TextFor(completed ? "Completed" : _timer.IsEnabled ? "Playing" :
            CurrentStep == 0 ? "Ready" : "Paused");
    }

    private void RefreshEditor()
    {
        _refreshingEditor = true;
        OrderEnabledCheckBox.IsChecked = _orderEnabled[SelectedOrder - 1];
        for (int i = 0; i < _fields.Length; i++)
        {
            int index = i < OffsetCount ? i : OrderOffset(SelectedOrder) + i - OffsetCount;
            _fields[i].Text = _coefficients[index].ToString("R", CultureInfo.InvariantCulture);
        }
        EditorStatus.Text = TextFor("EditorHint");
        _refreshingEditor = false;
    }

    private void ChangeOrderEnabled(bool enabled)
    {
        if (_refreshingEditor || SelectedOrder == 0)
        {
            return;
        }

        _orderEnabled[SelectedOrder - 1] = enabled;
        RebuildCurve();
    }

    private void OnFieldKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
        {
            args.Handled = true;
            ApplyEditor();
        }
    }

    private void ApplyEditor()
    {
        if (SelectedOrder == 0)
        {
            return;
        }

        Span<double> values = stackalloc double[OffsetCount + CoefficientsPerOrder];
        for (int i = 0; i < _fields.Length; i++)
        {
            if (!double.TryParse(_fields[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !double.IsFinite(values[i]))
            {
                EditorStatus.Text = TextFor("InvalidNumber");
                _fields[i].Focus();
                _fields[i].SelectAll();
                return;
            }
        }

        values[..OffsetCount].CopyTo(_coefficients);
        values[OffsetCount..].CopyTo(_coefficients.AsSpan(OrderOffset(SelectedOrder)));
        RebuildCurve();
        EditorStatus.Text = TextFor("Applied");
    }

    private void ApplyRotation() => _viewport.SetRotation(RotationX.Value, RotationY.Value, RotationZ.Value);

    private void RestoreView()
    {
        RotationX.Value = 0;
        RotationY.Value = 0;
        RotationZ.Value = 0;
    }

    private string TextFor(string key) => (string)FindResource(key);

    private string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, TextFor(key), values);
}
