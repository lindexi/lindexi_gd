using System.Runtime.InteropServices;
using Avalonia;
using Interop.UIAutomationClient;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class AutomationCandidateAnchor
{
    private const int TextPattern2 = 10024;
    private const int EditControl = 50004;

    internal static PixelRect? Read(uint processId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var automation = new CUIAutomation8();
            var element = automation.GetFocusedElement();
            if (element is null || element.CurrentProcessId != processId || element.CurrentHasKeyboardFocus == 0 ||
                element.CurrentIsOffscreen != 0 || element.CurrentIsPassword != 0)
            {
                return null;
            }

            var rect = element.CurrentBoundingRectangle;
            if (rect.right <= rect.left || rect.bottom <= rect.top)
            {
                return null;
            }

            var bounds = new PixelRect(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
            PixelRect? result = null;
            if (element.GetCurrentPattern(TextPattern2) is IUIAutomationTextPattern2 text)
            {
                var caret = text.GetCaretRange(out var active);
                if (active == 0 || caret is null)
                {
                    return null;
                }

                result = CandidateWindowPlacement.ResolveCaret(bounds, caret.GetBoundingRectangles());
                if (result is null)
                {
                    // A collapsed range can have no geometry even when the insertion point is active.
                    var previous = caret.Clone();
                    previous.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -1);
                    result = CandidateWindowPlacement.ResolveCaret(bounds, previous.GetBoundingRectangles(), previousCharacter: true);
                }
                if (result is null)
                {
                    caret.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, TextUnit.TextUnit_Character, 1);
                    result = CandidateWindowPlacement.ResolveCaret(bounds, caret.GetBoundingRectangles());
                }
            }

            if (result is null && element.CurrentControlType == EditControl)
            {
                result = bounds;
            }
            var current = automation.GetFocusedElement();
            return current is not null && automation.CompareElements(element, current) != 0 ? result : null;
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("UI Automation anchor unavailable: {0}", error.HResult);
            return null;
        }
    }
}
