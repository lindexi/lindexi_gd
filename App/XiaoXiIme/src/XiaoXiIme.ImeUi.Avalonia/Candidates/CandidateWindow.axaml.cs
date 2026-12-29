using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace XiaoXiIme.ImeUi.Avalonia;

public sealed partial class CandidateWindow : Window
{
    private const int ExtendedStyle = -20;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const uint NoOwnerZOrder = 0x0200;
    private static readonly nint TopmostWindow = -1;

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    private WindowProcedure? _procedure;
    private nint _previousProcedure;
    private (PixelPoint Point, int Top, PixelRect? Exclusion)? _anchor;

    internal event Action<CandidateWindowViewState, int>? CandidatePressed;
    internal event Action<string>? Diagnostic;

    public CandidateWindow()
    {
        InitializeComponent();
        Opened += (_, _) => InstallNonActivation();
        Closing += (_, _) => RestoreProcedure();
        SizeChanged += (_, args) => Place(args.NewSize);
    }

    internal bool SetAnchor(PixelPoint point, int top, PixelRect? exclusion)
    {
        _anchor = (point, top, exclusion);
        // A hidden Window measures to zero after Hide(), but its content can still be measured.
        if (Content is not Control content) return false;
        content.Measure(new Size(MaxWidth, MaxHeight));
        return Place(new Size(Math.Clamp(content.DesiredSize.Width, MinWidth, MaxWidth), content.DesiredSize.Height));
    }

    internal void ShowAtAnchor(CandidateWindow? previous = null)
    {
        if (previous is not null) _anchor = previous._anchor;
        Show();
        // Showing a previously hidden window of the same size need not raise SizeChanged.
        Place(ClientSize);
    }

    private bool Place(Size size)
    {
        if (_anchor is not { } anchor || (Screens.ScreenFromPoint(anchor.Point) ?? Screens.Primary) is not { } screen)
        {
            return false;
        }

        var position = CandidateWindowPlacement.Calculate
        (
            anchor.Point, anchor.Top, size, screen.Scaling, screen.WorkingArea, anchor.Exclusion
        );
        Diagnostic?.Invoke($"[CandidateWindow][Placement] Point={anchor.Point} Top={anchor.Top} Size={size} Area={screen.WorkingArea} Scaling={screen.Scaling} Exclusion={anchor.Exclusion} Position={position}");
        if (Position != position) Position = position;
        return true;
    }

    private void OnCandidatePressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is Control { DataContext: CandidateWindowCandidateViewModel candidate } row &&
            DataContext is CandidateWindowViewState state && args.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
        {
            CandidatePressed?.Invoke(state, candidate.CandidateIndex);
            args.Handled = true;
        }
    }

    internal global::Avalonia.PixelPoint? GetFirstCandidateCenter()
    {
        var row = this.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(border => border.DataContext is CandidateWindowCandidateViewModel && border.Bounds.Width > 0);
        return row?.PointToScreen(new global::Avalonia.Point(row.Bounds.Width / 2, row.Bounds.Height / 2));
    }

    internal void RaiseWithoutActivation()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle() is not { } handle)
        {
            Diagnostic?.Invoke($"raise-skipped handle={TryGetPlatformHandle() is not null} windows={OperatingSystem.IsWindows()}");
            return;
        }

        if (!SetWindowPos(handle.Handle, TopmostWindow, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZOrder))
        {
            var error = Marshal.GetLastPInvokeError();
            Diagnostic?.Invoke($"raise-failed error={error}");
            System.Diagnostics.Trace.TraceWarning("Could not raise the candidate window: {0}", error);
            return;
        }
        Diagnostic?.Invoke("raise-success");
    }

    private void InstallNonActivation()
    {
        if (!OperatingSystem.IsWindows() || _procedure is not null || TryGetPlatformHandle() is not { } handle)
        {
            return;
        }

        var window = handle.Handle;
        SetWindowLongPtr(window, ExtendedStyle, GetWindowLongPtr(window, ExtendedStyle) | 0x08000000);
        _procedure = (hwnd, message, wParam, lParam) =>
        {
            if (message is 0x0F or 0x18 or 0x82 or 0x7E or 0x2E0)
            {
                Diagnostic?.Invoke($"native-message hwnd=0x{hwnd:X} message=0x{message:X} wParam=0x{wParam:X}");
            }
            return message == 0x21 ? 3 : CallWindowProc(_previousProcedure, hwnd, message, wParam, lParam);
        };
        _previousProcedure = SetWindowLongPtr(window, -4, Marshal.GetFunctionPointerForDelegate(_procedure));
    }

    private void RestoreProcedure()
    {
        if (_previousProcedure != 0 && TryGetPlatformHandle() is { } handle)
        {
            SetWindowLongPtr(handle.Handle, -4, _previousProcedure);
        }
        _previousProcedure = 0;
        _procedure = null;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint previous, nint window, uint message, nint wParam, nint lParam);

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}