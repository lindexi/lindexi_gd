using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MediaFoundation.Core;
using Microsoft.Win32;

namespace MediaFoundation.Controls;

/// <summary>包含原生视频区域和独立操作栏的开箱即用播放器。暂时卸载不会释放；拥有者窗口关闭或显式 Dispose 时释放。</summary>
[TemplatePart(Name = "PART_Progress", Type = typeof(Slider))]
public class MediaPlayerControl : Control, IDisposable
{
    private Slider? _progress;
    private bool _seeking;
    private bool _updatingProgress;
    private bool _disposed;
    private double? _committedProgress;
    private Window? _owner;
    private Window? _fullscreenWindow;
    private WindowStyle _previousStyle;
    private WindowState _previousState;
    private ResizeMode _previousResize;

    static MediaPlayerControl() => DefaultStyleKeyProperty.OverrideMetadata
        (typeof(MediaPlayerControl), new FrameworkPropertyMetadata(typeof(MediaPlayerControl)));

    /// <summary>创建播放器和默认命令绑定；必须在 WPF UI 线程使用。</summary>
    public MediaPlayerControl()
    {
        Player = new MediaPlayer();
        Player.PropertyChanged += OnPlayerChanged;
        PropertyChangedEventManager.AddHandler
            ((INotifyPropertyChanged)Text.Current, OnTextChanged, string.Empty);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        AllowDrop = true;
        Focusable = true;
        Bind
        (
            PlayPauseCommand, () =>
            {
                if (Player.CanPause)
                {
                    Player.Pause();
                }
                else
                {
                    Player.Play();
                }
            }, () => Player.CanPlay || Player.CanPause || Player.State == PlaybackState.Opening
        );
        Bind(StopCommand, Player.Stop, () => Player.IsReady);
        Bind(OpenFileCommand, OpenFile, () => true);
        Bind(MuteCommand, () => Player.IsMuted = !Player.IsMuted, () => true);
        Bind(LoopCommand, () => Player.IsLooping = !Player.IsLooping, () => true);
        Bind(FullscreenCommand, ToggleFullscreen, () => Window.GetWindow(this) != null);
        UpdatePresentation();
    }

    /// <summary>唯一播放器入口；控件拥有并释放此对象。</summary>
    public MediaPlayer Player { get; }

    /// <summary>可双向绑定的绝对媒体地址；null 关闭当前媒体。</summary>
    public Uri? Source
    {
        get => (Uri?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Source 依赖属性。</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register
        (nameof(Source), typeof(Uri), typeof(MediaPlayerControl), new FrameworkPropertyMetadata(null, OnSourceChanged));

    /// <summary>可绑定的视频呈现模式，默认 MFPlay/EVR D3DImage（D3D9Ex 表面）；须在 Source 打开前设置，Close 后可更改。</summary>
    public VideoRenderingMode RenderingMode
    {
        get => (VideoRenderingMode)GetValue(RenderingModeProperty);
        set => SetValue(RenderingModeProperty, value);
    }

    /// <summary>RenderingMode 依赖属性；更改时转发到 Player，打开期间拒绝不同模式。</summary>
    public static readonly DependencyProperty RenderingModeProperty = DependencyProperty.Register
    (
        nameof(RenderingMode), typeof(VideoRenderingMode), typeof(MediaPlayerControl),
        new FrameworkPropertyMetadata(VideoRenderingMode.D3DImage, null, CoerceRenderingMode),
        value => Enum.IsDefined((VideoRenderingMode)value)
    );

    private static object CoerceRenderingMode(DependencyObject d, object value)
    {
        var control = (MediaPlayerControl)d;
        control.Player.RenderingMode = (VideoRenderingMode)value;
        return value;
    }

    /// <summary>D3DImage 缩放位置；默认 MixerOutput，Close 后设置并重新 Open 生效。</summary>
    public VideoScalingMode ScalingMode
    {
        get => (VideoScalingMode)GetValue(ScalingModeProperty);
        set => SetValue(ScalingModeProperty, value);
    }

    /// <summary>ScalingMode 依赖属性。</summary>
    public static readonly DependencyProperty ScalingModeProperty = DependencyProperty.Register
    (
        nameof(ScalingMode), typeof(VideoScalingMode), typeof(MediaPlayerControl),
        new FrameworkPropertyMetadata(VideoScalingMode.MixerOutput, null, CoerceScalingMode),
        value => Enum.IsDefined((VideoScalingMode)value)
    );

    private static object CoerceScalingMode(DependencyObject d, object value)
    {
        ((MediaPlayerControl)d).Player.ScalingMode = (VideoScalingMode)value;
        return value;
    }

    /// <summary>默认模板底部工具栏的附加内容；与播放器按钮一起布局，不覆盖视频区域。</summary>
    public object? ToolbarContent
    {
        get => GetValue(ToolbarContentProperty);
        set => SetValue(ToolbarContentProperty, value);
    }

    /// <summary>ToolbarContent 依赖属性。</summary>
    public static readonly DependencyProperty ToolbarContentProperty = DependencyProperty.Register
        (nameof(ToolbarContent), typeof(object), typeof(MediaPlayerControl));

    /// <summary>打开后自动播放，默认 true。</summary>
    public bool AutoPlay
    {
        get => (bool)GetValue(AutoPlayProperty);
        set => SetValue(AutoPlayProperty, value);
    }

    /// <summary>AutoPlay 依赖属性。</summary>
    public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register
        (nameof(AutoPlay), typeof(bool), typeof(MediaPlayerControl), new FrameworkPropertyMetadata(true));

    /// <summary>进度时间显示。</summary>
    public string TimeText => (string)GetValue(TimeTextProperty);

    private static readonly DependencyPropertyKey s_timeTextPropertyKey = DependencyProperty.RegisterReadOnly
        (nameof(TimeText), typeof(string), typeof(MediaPlayerControl), new PropertyMetadata(""));

    /// <summary>TimeText 只读依赖属性。</summary>
    public static readonly DependencyProperty TimeTextProperty = s_timeTextPropertyKey.DependencyProperty;

    /// <summary>加载、无媒体或错误信息。</summary>
    public string StatusText => (string)GetValue(StatusTextProperty);

    private static readonly DependencyPropertyKey s_statusTextPropertyKey = DependencyProperty.RegisterReadOnly
        (nameof(StatusText), typeof(string), typeof(MediaPlayerControl), new PropertyMetadata(""));

    /// <summary>StatusText 只读依赖属性。</summary>
    public static readonly DependencyProperty StatusTextProperty = s_statusTextPropertyKey.DependencyProperty;

    /// <summary>是否由此控件进入全屏。</summary>
    public bool IsFullscreen => (bool)GetValue(IsFullscreenProperty);

    private static readonly DependencyPropertyKey s_isFullscreenPropertyKey = DependencyProperty.RegisterReadOnly
        (nameof(IsFullscreen), typeof(bool), typeof(MediaPlayerControl), new PropertyMetadata(false));

    /// <summary>IsFullscreen 只读依赖属性。</summary>
    public static readonly DependencyProperty IsFullscreenProperty = s_isFullscreenPropertyKey.DependencyProperty;

    /// <summary>播放或暂停。</summary>
    public static RoutedUICommand PlayPauseCommand { get; } = new();

    /// <summary>停止。</summary>
    public static RoutedUICommand StopCommand { get; } = new();

    /// <summary>选择文件。</summary>
    public static RoutedUICommand OpenFileCommand { get; } = new();

    /// <summary>切换静音。</summary>
    public static RoutedUICommand MuteCommand { get; } = new();

    /// <summary>切换循环。</summary>
    public static RoutedUICommand LoopCommand { get; } = new();

    /// <summary>切换当前窗口全屏，不重挂视频 HWND。</summary>
    public static RoutedUICommand FullscreenCommand { get; } = new();

    /// <summary>冒泡请求；宿主可设置 Handled 来自行实现全屏。</summary>
    public static readonly RoutedEvent FullscreenRequestedEvent = EventManager.RegisterRoutedEvent
        (nameof(FullscreenRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MediaPlayerControl));

    /// <summary>进入或退出全屏前通知宿主。</summary>
    public event RoutedEventHandler FullscreenRequested
    {
        add => AddHandler(FullscreenRequestedEvent, value);
        remove => RemoveHandler(FullscreenRequestedEvent, value);
    }

    /// <summary>连接默认模板的进度条；重设模板时断开旧处理器。</summary>
    public override void OnApplyTemplate()
    {
        DetachProgress();
        base.OnApplyTemplate();
        _progress = GetTemplateChild("PART_Progress") as Slider;
        if (_progress != null)
        {
            _progress.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnDragStarted), true);
            _progress.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnDragCompleted), true);
            _progress.PreviewMouseLeftButtonDown += OnProgressMouseDown;
            _progress.PreviewKeyDown += OnProgressKeyDown;
            _progress.ValueChanged += OnProgressChanged;
        }

        UpdatePresentation();
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (MediaPlayerControl)d;
        control.VerifyAccess();
        ObjectDisposedException.ThrowIf(control._disposed, control);
        control.Run
        (() =>
            {
                if (e.NewValue is Uri uri)
                {
                    System.Diagnostics.Trace.WriteLine
                        ($"SourceChanged {SourceDiagnostics.Describe(uri)}", "MediaFoundation.Controls");
                    control.Player.Open(uri);
                    if (control.AutoPlay)
                    {
                        control.Player.Play();
                    }
                }
                else
                {
                    control.Player.Close();
                }
            }
        );
    }

    private void Bind(ICommand command, Action action, Func<bool> canExecute) => CommandBindings.Add
    (
        new CommandBinding
        (
            command,
            (_, e) =>
            {
                Run(action);
                e.Handled = true;
            }, (_, e) =>
            {
                e.CanExecute = !_disposed && canExecute();
                e.Handled = true;
            }
        )
    );

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (ExternalException error)
        {
            Player.ReportError(error);
        }
        catch (ArgumentException error)
        {
            Player.ReportError(error);
        }
        catch (InvalidOperationException error)
        {
            Player.ReportError(error);
        }
        catch (System.IO.IOException error)
        {
            Player.ReportError(error);
        }
        catch (UnauthorizedAccessException error)
        {
            Player.ReportError(error);
        }
    }

    private void OpenFile()
    {
        var dialog = new OpenFileDialog
            { Filter = Text.Current.FileFilter, CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            var source = new Uri(dialog.FileName);
            System.Diagnostics.Trace.WriteLine
                ($"OpenFile {SourceDiagnostics.Describe(source)}", "MediaFoundation.Controls");
            SetCurrentValue(SourceProperty, source);
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatePresentation();
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnTextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            UpdatePresentation();
        }
        else
        {
            Dispatcher.Invoke
            (() =>
                {
                    if (!_disposed)
                    {
                        UpdatePresentation();
                    }
                }
            );
        }
    }

    private void UpdatePresentation()
    {
        SetValue(s_timeTextPropertyKey, $"{Format(Player.Position)} / {Format(Player.Duration)}");
        SetValue
        (
            s_statusTextPropertyKey,
            Player.LastError?.Message ?? (Player.State == PlaybackState.Opening ? Text.Current.Loading :
                Player.Source == null ? Text.Current.NoMedia : "")
        );
        if (_progress != null && !_seeking)
        {
            _updatingProgress = true;
            try
            {
                _progress.Maximum = Math.Max(1, Player.Duration.TotalSeconds);
                _progress.Value = Player.Position.TotalSeconds;
            }
            finally
            {
                _updatingProgress = false;
            }
        }
    }

    private static string Format(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_disposed || !Player.CanSeek || _progress == null ||
            _progress.Template.FindName("PART_Track", _progress) is not Track { Thumb: { } thumb } track ||
            thumb.IsMouseOver)
        {
            return;
        }

        double value = track.ValueFromPoint(e.GetPosition(track));
        if (!double.IsFinite(value))
        {
            return;
        }

        _progress.Focus();
        _seeking = true;
        _progress.SetCurrentValue(Slider.ValueProperty, Math.Clamp(value, _progress.Minimum, _progress.Maximum));
        CommitProgress();
        _progress.UpdateLayout();
        // Delegate capture to Thumb so a track click can continue as a native drag.
        thumb.RaiseEvent
        (
            new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseDownEvent,
                Source = thumb
            }
        );
        if (!thumb.IsDragging)
        {
            _seeking = false;
            UpdatePresentation();
        }

        e.Handled = true;
    }

    private void OnProgressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _progress?.Template.FindName
                ("PART_Track", _progress) is Track { Thumb: { IsDragging: true } thumb })
        {
            thumb.CancelDrag();
            e.Handled = true;
        }
    }

    private void OnDragStarted(object sender, DragStartedEventArgs e)
    {
        _seeking = true;
        _committedProgress ??= _progress?.Value;
    }

    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_seeking)
        {
            return;
        }

        if (!e.Canceled)
        {
            CommitProgress();
        }

        _seeking = false;
        _committedProgress = null;
        UpdatePresentation();
    }

    private void CommitProgress()
    {
        if (_progress == null || _disposed || !Player.CanSeek || _committedProgress == _progress.Value)
        {
            return;
        }

        double value = _progress.Value;
        _committedProgress = value;
        Run(() => Player.Seek(TimeSpan.FromSeconds(value)));
    }

    private void OnProgressChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingProgress && !_seeking && !_disposed)
        {
            _committedProgress = null;
            CommitProgress();
            _committedProgress = null;
        }
    }

    private void CancelProgress()
    {
        _seeking = false;
        _committedProgress = null;
        if (_progress?.Template.FindName
                ("PART_Track", _progress) is Track { Thumb: { IsDragging: true } thumb })
        {
            thumb.CancelDrag();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelProgress();
        UpdatePresentation();
    }

    private void DetachProgress()
    {
        if (_progress == null)
        {
            return;
        }

        CancelProgress();
        _progress.PreviewMouseLeftButtonDown -= OnProgressMouseDown;
        _progress.PreviewKeyDown -= OnProgressKeyDown;
        _progress.RemoveHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnDragStarted));
        _progress.RemoveHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnDragCompleted));
        _progress.ValueChanged -= OnProgressChanged;
        _progress = null;
        _seeking = false;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var window = Window.GetWindow(this);
        if (ReferenceEquals(_owner, window))
        {
            return;
        }

        ExitFullscreen();
        if (_owner != null)
        {
            _owner.Closed -= OnOwnerClosed;
        }

        _owner = window;
        if (_owner != null)
        {
            _owner.Closed += OnOwnerClosed;
        }
    }

    private void OnOwnerClosed(object? sender, EventArgs e) => Dispose();

    private void ToggleFullscreen()
    {
        var request = new RoutedEventArgs(FullscreenRequestedEvent, this);
        RaiseEvent(request);
        if (request.Handled)
        {
            return;
        }

        if (IsFullscreen)
        {
            ExitFullscreen();
            return;
        }

        var window = Window.GetWindow(this);
        if (window == null)
        {
            return;
        }

        _fullscreenWindow = window;
        _previousStyle = window.WindowStyle;
        _previousState = window.WindowState;
        _previousResize = window.ResizeMode;
        window.WindowState = WindowState.Normal;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.WindowState = WindowState.Maximized;
        SetValue(s_isFullscreenPropertyKey, true);
    }

    private void ExitFullscreen()
    {
        if (_fullscreenWindow is not { } window)
        {
            return;
        }

        _fullscreenWindow = null;
        window.WindowState = WindowState.Normal;
        window.WindowStyle = _previousStyle;
        window.ResizeMode = _previousResize;
        window.WindowState = _previousState;
        SetValue(s_isFullscreenPropertyKey, false);
    }

    /// <summary>Space 播放暂停，左右定位五秒，上下调节音量，M 静音，F 全屏，Escape 退出全屏；输入控件保留自身按键。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_disposed || e.Handled || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is TextBoxBase or ComboBox or ComboBoxItem or Slider or ButtonBase)
        {
            return;
        }

        Action? action = e.Key switch
        {
            Key.Space => () =>
            {
                if (PlayPauseCommand.CanExecute(null, this))
                {
                    PlayPauseCommand.Execute(null, this);
                }
            },
            Key.Left => () => Player.Seek(Player.Position - TimeSpan.FromSeconds(5)),
            Key.Right => () => Player.Seek(Player.Position + TimeSpan.FromSeconds(5)),
            Key.Up => () => Player.Volume = Math.Min(1, Player.Volume + 0.05),
            Key.Down => () => Player.Volume = Math.Max(0, Player.Volume - 0.05),
            Key.M => () => Player.IsMuted = !Player.IsMuted,
            Key.F => ToggleFullscreen,
            Key.Escape when IsFullscreen => ExitFullscreen,
            _ => null
        };
        if (action != null)
        {
            Run(action);
            e.Handled = true;
        }
    }

    /// <summary>接受单个文件拖放。</summary>
    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = !_disposed && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>打开拖入的第一个文件。</summary>
    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (!_disposed && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            Run(() => SetCurrentValue(SourceProperty, new Uri(paths[0])));
        }

        e.Handled = true;
    }

    /// <summary>永久释放控件及播放器；暂时 Unloaded 不会调用此方法。重复调用安全。</summary>
    public void Dispose()
    {
        VerifyAccess();
        if (_disposed)
        {
            return;
        }

        ExitFullscreen();
        _disposed = true;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        if (_owner != null)
        {
            _owner.Closed -= OnOwnerClosed;
        }

        _owner = null;
        DetachProgress();
        PropertyChangedEventManager.RemoveHandler
            ((INotifyPropertyChanged)Text.Current, OnTextChanged, string.Empty);
        Player.PropertyChanged -= OnPlayerChanged;
        Player.Dispose();
        CommandManager.InvalidateRequerySuggested();
    }
}