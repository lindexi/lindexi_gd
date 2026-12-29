using System.Runtime.InteropServices;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeModule;

internal static class ImeCandidateAnchorReader
{
    private const uint InitCompForm = 0x10;
    private const uint CfsPoint = 0x02;
    private const uint CfsForcePosition = 0x20;
    private const uint CfsCandidatePos = 0x40;
    private const uint CfsExclude = 0x80;

    internal static unsafe (int X, int Y, int Top, ImeAnchorSource Source)? ReadCandidateForm(InputContext context)
    {
        // INPUTCONTEXT has no candidate-form initialization bit; index and style select list zero.
        var form = (CandidateForm*)context.CandidateForms;
        if (form->Index != 0)
        {
            return null;
        }

        return form->Style switch
        {
            CfsCandidatePos => (form->CurrentPosition.X, form->CurrentPosition.Y,
                form->CurrentPosition.Y, ImeAnchorSource.CandidatePosition),
            CfsExclude when form->Area.Left <= form->Area.Right && form->Area.Top <= form->Area.Bottom
                => (form->CurrentPosition.X, form->Area.Bottom, form->Area.Top, ImeAnchorSource.CandidateExclude),
            _ => null,
        };
    }

    internal static (int X, int Y, int Top, ImeAnchorSource Source)? ReadCompositionForm(InputContext context)
    {
        if ((context.FdwInit & InitCompForm) == 0)
        {
            return null;
        }

        var form = context.CompositionForm;
        if (form.Style is not (CfsPoint or CfsForcePosition))
        {
            return null;
        }

        var point = form.CurrentPosition;
        return (point.X, point.Y, point.Y, ImeAnchorSource.CompositionPosition);
    }

    private static unsafe ImeAnchorRectangle ReadCandidateExclusion(InputContext context)
    {
        var area = ((CandidateForm*)context.CandidateForms)->Area;
        return new(area.Left, area.Top, area.Right, area.Bottom);
    }

    internal static ImeAnchorRectangle? ReadRegion(InputContext context)
    {
        var area = context.CompositionForm.Area;
        return (context.FdwInit & InitCompForm) != 0 && context.CompositionForm.Style == 1 &&
               area.Left < area.Right && area.Top < area.Bottom
            ? new(area.Left, area.Top, area.Right, area.Bottom) : null;
    }

    [ThreadStatic] private static bool t_querying;

    [StructLayout(LayoutKind.Sequential)]
    private struct ImeCharPosition
    {
        internal uint Size;
        internal uint CharPos;
        internal Point Position;
        internal uint LineHeight;
        internal Rect Document;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern unsafe nint SendMessage(nint window, uint message, nuint request, ImeCharPosition* position);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    internal static unsafe (int X, int Y, int Top, ImeAnchorSource Source)? QueryStart(nint window)
    {
        const uint WmImeRequest = 0x0288;
        const uint ImrQueryCharPosition = 0x0006;
        if (t_querying || window == 0 || window != GetFocus() ||
            InputTargetMethods.GetWindowThreadProcessId(window, out _) != GetCurrentThreadId()) return null;

        // The target runs synchronously and may reenter IMM. Never send from a context notification.
        var position = new ImeCharPosition { Size = (uint)sizeof(ImeCharPosition), CharPos = 0 };
        t_querying = true;
        try
        {
            if (SendMessage(window, WmImeRequest, ImrQueryCharPosition, &position) == 0 ||
                GetFocus() != window || position.CharPos != 0 || position.LineHeight is 0 or > int.MaxValue) return null;
            var point = position.Position;
            if (!ScreenToClient(window, ref point) || (long)point.Y + position.LineHeight > int.MaxValue) return null;
            return (point.X, point.Y + (int)position.LineHeight, point.Y, ImeAnchorSource.QueryCharPosition);
        }
        finally
        {
            t_querying = false;
        }
    }

    internal static unsafe ImeCandidateAnchor? Read(HImc himc, ImeSessionId sessionId, bool queryStart = false)
    {
        if (himc.Value == 0 || !ImeInputIdentity.UsesNativeContext)
        {
            return null;
        }

        var pointer = ImmContextAccessor.Instance.LockInputContext(himc);
        if (pointer == 0)
        {
            return null;
        }

        InputContext context;
        try
        {
            context = *(InputContext*)pointer;
        }
        finally
        {
            ImmContextAccessor.Instance.UnlockInputContext(himc);
        }

        var window = context.Hwnd.Value;
        var thread = InputTargetMethods.GetWindowThreadProcessId(window, out var process);
        var valid = InputTargetMethods.IsWindow(window) && process == (uint)Environment.ProcessId && thread != 0;
        var x = 0;
        var y = 0;
        var top = 0;
        var source = ImeAnchorSource.Unavailable;
        if (valid)
        {
            if (ReadCandidateForm(context) is { } candidate)
            {
                (x, y, top, source) = candidate;
            }
            else
            {
                var gui = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
                if (InputTargetMethods.GetGUIThreadInfo(thread, ref gui) && gui.Caret == window && gui.Focus == window &&
                    gui.CaretRect.Bottom > gui.CaretRect.Top)
                {
                    x = gui.CaretRect.Left;
                    y = gui.CaretRect.Bottom;
                    top = gui.CaretRect.Top;
                    source = ImeAnchorSource.SystemCaret;
                }
                else
                {
                    var start = queryStart ? QueryStart(window) : null;
                    if (queryStart && (GetFocus() != window || ImeInputIdentity.Resolve(himc) != sessionId)) return null;
                    if ((start ?? ReadCompositionForm(context)) is { } composition)
                    {
                        (x, y, top, source) = composition;
                    }
                }
            }
        }

        var point = default(Point);
        var upper = default(Point);
        valid = valid && source != ImeAnchorSource.Unavailable
                      && InputTargetMethods.TryGetPhysicalPoint(window, x, y, out point)
                      && InputTargetMethods.TryGetPhysicalPoint(window, x, top, out upper);
        return new
        (
            sessionId, window, process, thread, x, y, point.X, point.Y, upper.Y,
            valid ? InputTargetMethods.GetDpiForWindow(window) : 0, source.ToWireName(), valid,
            valid ? null : "target-or-anchor-unavailable", top,
            ImeInputIdentity.WindowIdentityProperty,
            (long)InputTargetMethods.GetWindowProperty(window, ImeInputIdentity.WindowIdentityProperty),
            ImeInputIdentity.NextSequence(), source == ImeAnchorSource.CandidateExclude ? ReadCandidateExclusion(context) : null,
            valid ? null : ReadRegion(context)
        );
    }
}