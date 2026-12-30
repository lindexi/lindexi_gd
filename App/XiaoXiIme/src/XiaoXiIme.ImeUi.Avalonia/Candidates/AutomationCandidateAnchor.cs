using System.Runtime.InteropServices;
using Avalonia;
using Interop.UIAutomationClient;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class AutomationCandidateAnchor
{
    private const int TextPattern2 = 10024;
    private const int TextPattern = 10014;

    internal static PixelRect? Read(uint processId, Action<string> report)
    {
        PixelRect? Reject(string reason)
        {
            report(reason);
            return null;
        }
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var automation = new CUIAutomation8();
            var element = automation.GetFocusedElement();
            if (element is null) return Reject("missing-element");
            if (element.CurrentProcessId != processId) return Reject("wrong-process");
            if (element.CurrentHasKeyboardFocus == 0) return Reject("no-keyboard-focus");
            if (element.CurrentIsOffscreen != 0) return Reject("offscreen");
            if (element.CurrentIsPassword != 0) return Reject("protected");

            var rect = element.CurrentBoundingRectangle;
            if (rect.right <= rect.left || rect.bottom <= rect.top)
            {
                return Reject("empty-bounds");
            }

            var bounds = new PixelRect(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
            PixelRect? result = null;
            if (element.GetCurrentPattern(TextPattern2) is IUIAutomationTextPattern2 text)
            {
                var caret = text.GetCaretRange(out var active);
                if (active == 0 || caret is null)
                {
                    return Reject("no-active-caret");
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

            if (result is null && element.GetCurrentPattern(TextPattern) is IUIAutomationTextPattern pattern)
            {
                var selection = pattern.GetSelection();
                if (selection?.Length == 1)
                {
                    var range = selection.GetElement(0);
                    range.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, range,
                        TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
                    result = CandidateWindowPlacement.ResolveCaret(bounds, range.GetBoundingRectangles());
                    if (result is null)
                    {
                        range.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, TextUnit.TextUnit_Character, 1);
                        result = CandidateWindowPlacement.ResolveCaret(bounds, range.GetBoundingRectangles());
                    }
                }
            }
            var current = automation.GetFocusedElement();
            if (current is null || automation.CompareElements(element, current) == 0) return Reject("focus-changed");
            return result ?? Reject("no-geometry");
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("UI Automation anchor unavailable: {0}", error.HResult);
            return Reject($"{error.GetType().Name}:0x{error.HResult:X}");
        }
    }
}
