using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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

    private readonly record struct PlacementContext
    (
        PixelPoint Point,
        int Top,
        PixelRect? Exclusion,
        PixelRect WorkArea,
        double Scaling,
        long CompositionStart
    );

    private PlacementContext? _placement;

    internal event Action<CandidateWindowViewState, int>? CandidatePressed;
    internal event Action<string>? Diagnostic;

    public CandidateWindow()
    {
        InitializeComponent();
        Opened += (_, _) => InstallNonActivation();
        Closing += (_, _) => RestoreProcedure();
    }

    internal void RestorePlacement(CandidateWindow previous)
    {
        _placement = previous._placement;
        Position = previous.Position;
        Show();
    }

    /// <summary>Applies the current content and places it after layout on the target monitor.</summary>
    public CandidatePresentationResult Present
    (
        CandidateWindowViewState state, PixelPoint point, int top, PixelRect? exclusion
    )
    {
        ArgumentNullException.ThrowIfNull(state);
        if ((Screens.ScreenFromPoint(point) ?? Screens.Primary) is not { } screen)
        {
            return CandidatePresentationResult.ScreenUnavailable;
        }

        var content = CandidateContent;

        var context = new PlacementContext(point, top, exclusion, screen.WorkingArea, screen.Scaling,
            state.Anchor?.CompositionStartSequence ?? 0);
        var first = !IsVisible;
        var current = DataContext as CandidateWindowViewState;
        var retain = !first && context == _placement && current?.Anchor?.Target == state.Anchor?.Target;
        if (retain && current is not null && current.HasSameContent(state))
        {
            return CandidatePresentationResult.Unchanged;
        }

        // A hidden window can still report the previous ItemsControl layout. Attach it on the
        // destination monitor before measuring, without exposing that intermediate frame.
        var changingMonitor = _placement?.WorkArea != context.WorkArea;
        if (first || changingMonitor)
        {
            content.Opacity = 0;
        }

        try
        {
            DataContext = state;
            if (first || changingMonitor)
            {
                Position = point;
            }

            if (first)
            {
                Show();
            }

            UpdateLayout();
            var size = ClientSize;
            // Reserve the candidate row only for placement, not for the reading-only window itself.
            if (state.Candidates.Count == 0 && !state.HasMode && Resources["CandidateRowHeight"] is double rowHeight)
            {
                size = new Size(size.Width, size.Height + rowHeight);
            }

            var previous = Position;
            var position = CandidateWindowPlacement.Calculate
            (
                point, top, size, screen.Scaling, screen.WorkingArea, exclusion, retain ? previous : null
            );
            _placement = context;
            if (previous != position)
            {
                Position = position;
            }

            if (first || previous != position)
            {
                Diagnostic?.Invoke($"[CandidateWindow][Placement] Trigger={(first ? "Show" : retain ? "Content" : "Anchor")} Start={context.CompositionStart} Point={point} Top={top} Size={size} Area={screen.WorkingArea} Scaling={screen.Scaling} Exclusion={exclusion} Previous={previous} Position={position}");
            }

            return CandidatePresentationResult.Presented;
        }
        finally
        {
            if (first || changingMonitor)
            {
                content.Opacity = 1;
            }
        }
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
}