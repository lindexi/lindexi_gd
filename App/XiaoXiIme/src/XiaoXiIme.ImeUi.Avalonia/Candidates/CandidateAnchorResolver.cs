using System.Runtime.InteropServices;
using Avalonia;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class CandidateAnchorResolver(
    CandidateDiagnostics diagnostics,
    Action<string, CandidateWindowViewState> writeStatus)
{
    private const uint GetRootAncestor = 2;
    private static readonly TimeSpan AutomationBudget = TimeSpan.FromMilliseconds(150);

    internal readonly record struct Resolution(PixelPoint Point, int Top, PixelRect? Exclusion, nint TargetRoot, bool UsedFallback);
    private sealed record CompositionKey(ImeInputTargetIdentity Target, long StartSequence);
    private sealed record CachedAnchor(PixelPoint Point, int Top, PixelPoint? Origin, ImeAnchorSource Source, long Observation);

    private CompositionKey? _composition;
    private CachedAnchor? _cached;
    private Task<PixelRect?>? _query;
    private CompositionKey? _queryOwner;

    internal void Reset()
    {
        _composition = null;
        _cached = null;
        // Keep the worker until it finishes, but never reuse its result after a reset.
        _queryOwner = null;
    }

    internal async Task<Resolution?> ResolveAsync(CandidateWindowViewState state, long version, Func<bool> isCurrent)
    {
        if (!isCurrent()) return null;
        if (state.Anchor is not { } anchor)
        {
            writeStatus("hidden-no-valid-anchor", state);
            return null;
        }

        var target = anchor.Target;
        if (!OperatingSystem.IsWindows() || target.SessionId != state.SessionId)
        {
            diagnostics.Write($"anchor-invalid version={version} anchorSession={target.SessionId} windows={OperatingSystem.IsWindows()}");
            return null;
        }
        if (!ValidateTarget(target, state, out var root)) return null;

        var key = _composition;
        if (key is null || key.Target != target || key.StartSequence != anchor.CompositionStartSequence)
        {
            Reset();
            key = new CompositionKey(target, anchor.CompositionStartSequence);
            _composition = key;
        }

        // Reset starts a new lifetime even when the target and sequence are identical.
        bool IsActive() => ReferenceEquals(_composition, key) && isCurrent();

        var window = (nint)target.WindowHandle;
        var direct = FromClient(anchor, window, root);
        PixelRect? automation = null;
        var sameObservation = _cached?.Observation == anchor.ObservationSequence;
        var hasCaret = _cached?.Source == ImeAnchorSource.AutomationCaret;
        var lateResult = ReferenceEquals(_queryOwner, key) && _query is { IsCompleted: true };
        if (direct is null && !hasCaret && (!sameObservation || lateResult))
        {
            automation = await QueryAutomationAsync(state, key, version, IsActive);
            if (!IsActive() || !ValidateTarget(target, state, out root)) return null;
            if (anchor.Position is not null) direct = FromClient(anchor, window, root);
        }

        diagnostics.Phase($"position-start version={version} automation={automation}");
        if (direct is not null && (!hasCaret || anchor.Quality > ImeAnchorQuality.Text)) return direct;
        if (automation is { } editor)
        {
            return Cache(anchor, root, new PixelPoint(editor.X, editor.Bottom), editor.Y, ImeAnchorSource.AutomationCaret);
        }
        if (_cached is { } saved && (hasCaret || direct is null && sameObservation))
        {
            var point = saved.Point;
            if (saved.Origin is { } origin && InputTargetMethods.TryGetPhysicalPoint(window, 0, 0, out var current))
            {
                point = new PixelPoint(point.X + current.X - origin.X, point.Y + current.Y - origin.Y);
            }
            return new Resolution(point, saved.Top + point.Y - saved.Point.Y, null, root, !hasCaret);
        }
        return direct ?? Fallback(anchor, window, root, version);
    }

    private async Task<PixelRect?> QueryAutomationAsync(CandidateWindowViewState state, CompositionKey key, long version, Func<bool> isActive)
    {
        diagnostics.Phase($"automation-start version={version} pending={_query is { IsCompleted: false }}");
        using var budget = new CancellationTokenSource(AutomationBudget);
        try
        {
            if (!ReferenceEquals(_queryOwner, key) && _query is { IsCompleted: false } pending)
            {
                await pending.WaitAsync(budget.Token);
                if (!isActive())
                {
                    diagnostics.Write($"automation-cancelled version={version}");
                    return null;
                }
                budget.Token.ThrowIfCancellationRequested();
            }

            if (!ReferenceEquals(_queryOwner, key) || _query is null)
            {
                _queryOwner = key;
                _query = Task.Run(() => AutomationCandidateAnchor.Read(key.Target.ProcessId,
                    reason => diagnostics.Write($"automation-rejected version={version} reason={reason}")));
            }

            var query = _query;
            var result = await query.WaitAsync(budget.Token);
            if (!isActive() || !ReferenceEquals(_query, query)) return null;
            _queryOwner = null;
            _query = null;
            return result;
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            diagnostics.Write($"automation-budget-exceeded version={version}");
            if (isActive()) writeStatus("automation-timeout", state);
            return null;
        }
    }

    private static Resolution? FromClient(ImeCandidateAnchor anchor, nint window, nint root)
    {
        if (anchor.Position is not { } position ||
            !InputTargetMethods.TryGetPhysicalPoint(window, position.ClientX, position.ClientY, out var current)) return null;

        var top = InputTargetMethods.TryGetPhysicalPoint(window, position.ClientX, position.ClientExcludeTop, out var upper)
            ? upper.Y : current.Y;
        var exclusion = ToScreen(window, position.ClientExclusion);
        return new Resolution(new PixelPoint(current.X, current.Y), top, exclusion, root, false);
    }

    private static PixelRect? ToScreen(nint window, ImeAnchorRectangle? rectangle)
    {
        if (rectangle is { } area && area.Left <= area.Right && area.Top <= area.Bottom &&
            InputTargetMethods.TryGetPhysicalPoint(window, area.Left, area.Top, out var start) &&
            InputTargetMethods.TryGetPhysicalPoint(window, area.Right, area.Bottom, out var end) &&
            end.X > start.X && end.Y > start.Y)
        {
            return new PixelRect(start.X, start.Y, end.X - start.X, end.Y - start.Y);
        }
        return null;
    }

    private Resolution? Fallback(ImeCandidateAnchor anchor, nint window, nint root, long version)
    {
        var hasCursor = GetPhysicalCursorPos(out var cursor);
        PixelPoint point;
        ImeAnchorSource source;
        if (ToScreen(window, anchor.ReferenceRegion) is { } region)
        {
            point = hasCursor && cursor.X >= region.X && cursor.X < region.Right && cursor.Y >= region.Y && cursor.Y < region.Bottom
                ? new PixelPoint(cursor.X, cursor.Y)
                : new PixelPoint((region.X + region.Right) / 2, (region.Y + region.Bottom) / 2);
            source = ImeAnchorSource.CompositionRegion;
        }
        else if (hasCursor)
        {
            point = new PixelPoint(cursor.X, cursor.Y);
            source = ImeAnchorSource.Cursor;
        }
        else if (GetWindowRect(window, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top &&
                 InputTargetMethods.TryGetPhysicalPoint(window, 8, 24, out var origin))
        {
            point = new PixelPoint(origin.X, origin.Y);
            source = ImeAnchorSource.Window;
        }
        else if (GetWindowRect(root, out bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
        {
            point = new PixelPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
            source = ImeAnchorSource.Window;
        }
        else
        {
            diagnostics.Write($"fallback-exhausted version={version} root=0x{root:X}");
            return null;
        }
        return Cache(anchor, root, point, point.Y, source);
    }

    private Resolution Cache(ImeCandidateAnchor anchor, nint root, PixelPoint point, int top, ImeAnchorSource source)
    {
        PixelPoint? origin = InputTargetMethods.TryGetPhysicalPoint((nint)anchor.Target.WindowHandle, 0, 0, out var client)
            ? new PixelPoint(client.X, client.Y) : null;
        _cached = new CachedAnchor(point, top, origin, source, anchor.ObservationSequence);
        var fallback = source.GetQuality() == ImeAnchorQuality.Fallback;
        diagnostics.Write($"[CandidateWindow][Resolve] Observation={anchor.ObservationSequence} Fallback={fallback} Region={anchor.ReferenceRegion} Point={point} Top={top} Source={source}");
        return new Resolution(point, top, null, root, fallback);
    }

    private bool ValidateTarget(ImeInputTargetIdentity target, CandidateWindowViewState state, out nint root)
    {
        root = 0;
        var window = (nint)target.WindowHandle;
        var thread = InputTargetMethods.GetWindowThreadProcessId(window, out var process);
        if (!InputTargetMethods.IsWindow(window) || process != target.ProcessId || thread != target.ThreadId)
        {
            writeStatus($"anchor-target-mismatch process={process} thread={thread}", state);
            return false;
        }
        if (target.WindowIdentityProperty is { } property)
        {
            var actual = (long)InputTargetMethods.GetWindowProperty(window, property);
            if (target.WindowIdentity == 0 || actual != target.WindowIdentity)
            {
                writeStatus($"anchor-window-identity-mismatch actual={actual}", state);
                return false;
            }
        }
        var gui = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        root = GetAncestor(window, GetRootAncestor);
        // Attached input queues can report an active top-level window owned by a different thread.
        var queried = InputTargetMethods.GetGUIThreadInfo(0, ref gui);
        var error = queried ? 0 : Marshal.GetLastPInvokeError();
        var activeRoot = gui.Active == 0 ? 0 : GetAncestor(gui.Active, GetRootAncestor);
        if (root == 0 || !queried || gui.Focus != window || gui.Active == 0 || activeRoot != root)
        {
            writeStatus($"anchor-focus-mismatch focus=0x{gui.Focus:X} active=0x{gui.Active:X} root=0x{root:X} activeRoot=0x{activeRoot:X} queried={queried} error={error}", state);
            return false;
        }
        return true;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out XiaoXiIme.ImeInterop.Rect bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetPhysicalCursorPos(out XiaoXiIme.ImeInterop.Point point);
}
