using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class StatusBarWindow : Window
{
    private readonly ProductUiController _owner;
    private PixelPoint? _dragStart;
    private PixelPoint _windowStart;
    private ImeStatusPositionKey? _positionKey;

    private delegate nint WindowProcedure(nint hwnd, uint message, nint wparam, nint lparam);

    private WindowProcedure? _procedure;
    private nint _oldProcedure;
    private readonly Button _mode;

    private sealed record ImeStatusPositionKey(int? X, int? Y);

    internal StatusBarWindow(ProductUiController owner)
    {
        _owner = owner;
        Title = LocalizedText.Current.Product.Title;
        Width = 164;
        Height = 40;
        CanResize = false;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        var panel = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            Spacing = 2
        };
        var title = new Border
        {
            Width = 22,
            Height = 28,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = new TextBlock
            {
                Name = "StatusBarGrip", Text = "⠿", FontSize = 16, Foreground = Brush.Parse("#64748B"),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(title, Title);
        title.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            _dragStart = this.PointToScreen(e.GetPosition(this));
            _windowStart = Position;
            e.Pointer.Capture(title);
        };
        title.PointerMoved += (_, e) =>
        {
            if (_dragStart is not { } start)
            {
                return;
            }

            var point = this.PointToScreen(e.GetPosition(this));
            Position = Clamp(new PixelPoint(_windowStart.X + point.X - start.X, _windowStart.Y + point.Y - start.Y));
        };
        title.PointerReleased += async (_, e) =>
        {
            if (_dragStart is null)
            {
                return;
            }

            _dragStart = null;
            e.Pointer.Capture(null);
            await _owner.SavePositionAsync();
        };
        title.PointerCaptureLost += (_, _) => _dragStart = null;
        panel.Children.Add(title);
        Add(panel, "StatusBarSettings", LocalizedText.Current.Product.Settings, "\uE713", _owner.OpenSettings);
        _mode = Add(panel, "StatusBarModeEnglish", LocalizedText.Current.Product.ModeEnglish, "EN", () => _owner.UpdateInputMode(toggle: true), icon: false);
        _mode.Background = Brush.Parse("#E5EEFF");
        _mode.Foreground = Brush.Parse("#214AA2");
        _mode.FontWeight = FontWeight.SemiBold;
        var hide = Add(panel, "StatusBarHide", LocalizedText.Current.Product.Hide, "\uE921", null);
        hide.Click += async (_, _) => await _owner.ChangeVisibilityAsync(false);
        var exit = Add(panel, "StatusBarForceExit", LocalizedText.Current.Product.ForceExit, "\uE7E8", () =>
        {
            if (OperatingSystem.IsWindows() && (GetKeyState(0x11) < 0 || GetKeyState(0x10) < 0))
            {
                _owner.Restart();
                return;
            }
            _owner.ForceExit();
        });
        exit.Foreground = Brush.Parse("#A52A38");
        exit.IsEnabled = _owner.CanForceExit;
        Content = new Border
        {
            Background = Brush.Parse("#FAFBFF"), BorderBrush = Brush.Parse("#D5DDEA"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(3), Child = panel
        };
        Opened += (_, _) => InstallNonActivation();
        Closed += (_, _) => RestoreProcedure();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int virtualKey);

    private static Button Add(StackPanel panel, string name, string label, string glyph, Action? action, bool icon = true)
    {
        var button = new Button
        {
            Name = name, Content = glyph, Focusable = false, Width = 31, Height = 30, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent, Foreground = Brush.Parse("#334155"), FontSize = icon ? 15 : 13,
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Center
        };
        if (icon)
        {
            button.FontFamily = new FontFamily("Segoe MDL2 Assets");
        }

        SetLabel(button, label);
        if (action is not null)
        {
            button.Click += (_, _) => action();
        }

        panel.Children.Add(button);
        return button;
    }

    internal void SetInputMode(StatusInputMode mode, bool canToggle)
    {
        if (mode != _inputMode || canToggle != _canToggle)
        {
            (string glyph, string label) = mode switch
            {
                StatusInputMode.Chinese => ("中", LocalizedText.Current.Product.ModeChinese),
                StatusInputMode.Uppercase => ("A", LocalizedText.Current.Product.ModeUppercase),
                _ => ("EN", LocalizedText.Current.Product.ModeEnglish)
            };
            _mode.Content = glyph;
            SetLabel(_mode, canToggle ? LocalizedText.Current.Product.ModeToggle.ToString(label) : label);
            _inputMode = mode;
            _canToggle = canToggle;
        }
    }

    private StatusInputMode? _inputMode;
    private bool _canToggle;

    private static void SetLabel(Button button, string label)
    {
        ToolTip.SetTip(button, label);
        global::Avalonia.Automation.AutomationProperties.SetName(button, label);
    }

    internal void ApplyPosition(XiaoXiIme.Foundation.ImeStatusBarPosition? position, bool force = false)
    {
        var key = new ImeStatusPositionKey(position?.X, position?.Y);
        if (!force && _positionKey == key)
        {
            return;
        }

        _positionKey = key;
        var area = Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1024, 768);
        var scale = Screens.Primary?.Scaling ?? 1;
        Position = Clamp
        (
            position is null
                ? new PixelPoint(area.Right - (int)((Width + 16) * scale), area.Bottom - (int)((Height + 16) * scale))
                : new PixelPoint(position.X, position.Y)
        );
    }

    private PixelPoint Clamp(PixelPoint position)
    {
        var screen = Screens.ScreenFromPoint(position) ?? Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1024, 768);
        var scale = screen?.Scaling ?? 1;
        return new PixelPoint
        (
            Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - (int)(Width * scale))),
            Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)(Height * scale)))
        );
    }

    private void InstallNonActivation()
    {
        if (!OperatingSystem.IsWindows() || _procedure is not null || TryGetPlatformHandle() is not { } handle)
        {
            return;
        }

        var style = GetWindowLongPtr(handle.Handle, -20);
        SetWindowLongPtr(handle.Handle, -20, style | 0x08000000);
        _procedure = (hwnd, message, wparam, lparam) =>
            message == 0x21 ? 3 : CallWindowProc(_oldProcedure, hwnd, message, wparam, lparam);
        _oldProcedure = SetWindowLongPtr(handle.Handle, -4, Marshal.GetFunctionPointerForDelegate(_procedure));
    }

    private void RestoreProcedure()
    {
        if (OperatingSystem.IsWindows() && _oldProcedure != 0 && TryGetPlatformHandle() is { } handle)
        {
            SetWindowLongPtr(handle.Handle, -4, _oldProcedure);
        }

        _procedure = null;
        _oldProcedure = 0;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint previous, nint hwnd, uint message, nint wparam, nint lparam);
}