using Avalonia;
using Avalonia.Threading;
using XiaoXiIme.ImeIpc;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class CandidateWindowPresenter : IDisposable
{
    private const uint GetRootAncestor = 2;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(50);
    private readonly XiaoXiImeIpcClient? _client;
    private readonly XiaoXiIme.ImeHost.ImeHostService? _host;
    private readonly CandidateWindowController _controller = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly string? _statusFilePath;
    private readonly CandidateWindow _window;
    private Task? _refreshTask;
    private Task<PixelRect?>? _automationQuery;
    private long _presentationVersion;
    private long _refreshId;
    private readonly CandidateDiagnostics _diagnostics;
    private readonly DispatcherTimer _sample = new() { Interval = TimeSpan.FromSeconds(1) };

    private void Sample(object? sender, EventArgs args) =>
        _diagnostics.Write($"window-sample version={_presentationVersion} {CandidateNativeDiagnostics.Capture(_window)}");
    private CandidateWindowViewState? _displayedState;
    private string _visibilityTransition = "none";

    public CandidateWindowPresenter(CandidateWindow window, XiaoXiImeIpcClient client, string? statusFilePath, CandidateDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _statusFilePath = string.IsNullOrWhiteSpace(statusFilePath) ? null : Path.GetFullPath(statusFilePath);
    }

    public CandidateWindowPresenter(CandidateWindow window, XiaoXiIme.ImeHost.ImeHostService host, string? statusFilePath, CandidateDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
        _window = window;
        _host = host;
        _statusFilePath = string.IsNullOrWhiteSpace(statusFilePath) ? null : Path.GetFullPath(statusFilePath);
    }

    public void Start()
    {
        _sample.Tick += Sample;
        _window.Diagnostic += _diagnostics.Write;
        if (_host is null)
        {
            _refreshTask ??= RefreshAsync(_shutdown.Token);
            return;
        }

        _window.CandidatePressed += SelectCandidate;
        _diagnostics.Phase("presenter-ready");
        _host.CandidateStateChanged += ScheduleRefresh;
        ScheduleRefresh();
    }

    public void Dispose()
    {
        if (_host is not null)
        {
            _window.CandidatePressed -= SelectCandidate;
            _host.CandidateStateChanged -= ScheduleRefresh;
            _host.CandidateDiagnostic -= _diagnostics.Write;
        }
        _sample.Stop();
        _sample.Tick -= Sample;
        _window.Diagnostic -= _diagnostics.Write;
        _shutdown.Cancel();
        _diagnostics.Dispose();
        _client?.Dispose();
        _shutdown.Dispose();
    }

    private void SelectCandidate(CandidateWindowViewState state, int index)
    {
        var focus = GetFocusRequest();
        if (state.Anchor is { } anchor && anchor.WindowHandle == focus.FocusWindowHandle && anchor.ProcessId == focus.FocusProcessId)
        {
            _host?.SelectDisplayedCandidate(state.SessionId, state.CandidateRevision, index);
        }
    }

    private long _refreshScheduled;

    private void ScheduleRefresh()
    {
        var id = Interlocked.Increment(ref _refreshId);
        var pending = Interlocked.CompareExchange(ref _refreshScheduled, id, 0);
        if (pending != 0)
        {
            _diagnostics.Write($"refresh-coalesced refresh={id} into={pending}");
            return;
        }

        var queued = Environment.TickCount64;
        _diagnostics.Write($"refresh-post refresh={id}");
        Dispatcher.UIThread.Post(async () =>
        {
            Interlocked.Exchange(ref _refreshScheduled, 0);
            if (_shutdown.IsCancellationRequested || _host is not { } host) return;
            try
            {
                _diagnostics.Phase($"focus-read refresh={id} queueMs={Environment.TickCount64 - queued}");
                var focus = GetFocusRequest();
                _diagnostics.Phase($"state-read refresh={id} pid={focus.FocusProcessId} hwnd=0x{focus.FocusWindowHandle:X}");
                var state = await host.GetUiStateAsync(focus);
                _diagnostics.Phase($"state-map refresh={id} version={_presentationVersion + 1} session={state.SessionId} revision={state.CandidateRevision} candidates={state.Candidates.Count} reading={state.Composition.Reading.Length != 0} requested={state.CandidateWindowVisible} unavailable={state.IsHostUnavailable}");
                await ApplyStateAsync(_controller.Update(state));
                _diagnostics.Write($"refresh-end refresh={id} totalMs={Environment.TickCount64 - queued}");
            }
            catch (Exception error) when (RecordFailure(id, error))
            {
                throw;
            }
        });
    }

    private bool RecordFailure(long id, Exception error)
    {
        _diagnostics.Write($"refresh-error refresh={id} type={error.GetType().Name} hr={error.HResult:X} stack={error.StackTrace}");
        return false;
    }

    private ImeUiStateRequest GetFocusRequest()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ImeUiStateRequest();
        }

        var gui = new GuiThreadInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<GuiThreadInfo>() };
        var success = InputTargetMethods.GetGUIThreadInfo(0, ref gui);
        if (!success) _diagnostics.Write($"focus-query-failed error={System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}");
        var focus = success ? gui.Focus : 0;
        InputTargetMethods.GetWindowThreadProcessId(focus, out var process);
        return new ImeUiStateRequest(FocusWindowHandle: (long)focus, FocusProcessId: process);
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var uiState = await _client!.GetUiStateAsync(GetFocusRequest()).ConfigureAwait(false);
                var viewState = _controller.Update(uiState);
                await Dispatcher.UIThread.InvokeAsync(() => ApplyStateAsync(viewState));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (TimeoutException)
            {
                _diagnostics.Write("poll-timeout");
                await Dispatcher.UIThread.InvokeAsync(HideWindow);
            }
            catch (InvalidOperationException error)
            {
                _diagnostics.Write($"poll-invalid-operation hr={error.HResult:X} at={error.TargetSite?.Name}");
                await Dispatcher.UIThread.InvokeAsync(HideWindow);
            }

            await Task.Delay(RefreshInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyStateAsync(CandidateWindowViewState state)
    {
        var version = ++_presentationVersion;
        var target = state.Anchor;
        _diagnostics.Phase($"apply version={version} session={state.SessionId} revision={state.CandidateRevision} visible={state.IsVisible} count={state.Candidates.Count} target=0x{target?.WindowHandle:X} pid={target?.ProcessId} thread={target?.ThreadId} identity={target?.WindowIdentity} observation={target?.ObservationSequence} valid={target?.IsValid} source={target?.Source} failure={target?.Failure}");
        if (!state.IsVisible)
        {
            HideWindow();
            WriteStatus("no-visible-candidates", state);
            return;
        }

        PixelRect? automation = null;
        if (OperatingSystem.IsWindows() && state.Anchor is { } anchor && anchor.SessionId == state.SessionId &&
            (!anchor.IsValid || !InputTargetMethods.TryGetPhysicalPoint((nint)anchor.WindowHandle, anchor.ClientX, anchor.ClientY, out _)))
        {
            var focus = GetFocusRequest();
            if (focus.FocusWindowHandle != anchor.WindowHandle || focus.FocusProcessId != anchor.ProcessId)
            {
                _diagnostics.Write($"automation-focus-mismatch version={version} focus=0x{focus.FocusWindowHandle:X} pid={focus.FocusProcessId}");
                HideWindow();
                return;
            }

            // UIA providers can block in another process. Bound both the wait and the number of workers.
            _diagnostics.Phase($"automation-start version={version} pending={_automationQuery is { IsCompleted: false }}");
            using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            try
            {
                if (_automationQuery is { IsCompleted: false } pending)
                {
                    await pending.WaitAsync(budget.Token);
                }
                if (version != _presentationVersion || _shutdown.IsCancellationRequested)
                {
                    _diagnostics.Write($"automation-cancelled version={version} current={_presentationVersion} shutdown={_shutdown.IsCancellationRequested}");
                    return;
                }
                _automationQuery = Task.Run(() => AutomationCandidateAnchor.Read(anchor.ProcessId,
                    reason => _diagnostics.Write($"automation-rejected version={version} reason={reason}")));
                automation = await _automationQuery.WaitAsync(budget.Token);
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested)
            {
                _diagnostics.Write($"automation-budget-exceeded version={version}");
                WriteStatus("automation-timeout", state);
            }
        }
        if (version != _presentationVersion || _shutdown.IsCancellationRequested)
        {
            _diagnostics.Write($"apply-cancelled version={version} current={_presentationVersion} shutdown={_shutdown.IsCancellationRequested}");
            return;
        }

        _diagnostics.Phase($"position-start version={version} automation={automation}");
        _window.DataContext = state;
        if (!PositionWindow(state, automation, out var usedFallback, out var targetRoot))
        {
            HideWindow();
            return;
        }

        _diagnostics.Phase($"show-check version={version} root=0x{targetRoot:X} fallback={usedFallback} {CandidateNativeDiagnostics.Capture(_window)}");
        var wasVisible = _window.IsVisible;
        if (!wasVisible)
        {
            _window.Show();
        }
        _diagnostics.Phase($"raise version={version} calledShow={!wasVisible}");
        _window.RaiseAboveTopmostTarget(targetRoot);
        _diagnostics.Phase($"show-result version={version} {CandidateNativeDiagnostics.Capture(_window)}");
        if (!_sample.IsEnabled) _sample.Start();
        var frameRequested = Environment.TickCount64;
        _window.RequestAnimationFrame(_ => _diagnostics.Write($"frame-callback version={version} current={_presentationVersion} delayMs={Environment.TickCount64 - frameRequested}"));
        Dispatcher.UIThread.Post(() =>
        {
            if (version == _presentationVersion && !_shutdown.IsCancellationRequested) Sample(null, EventArgs.Empty);
        }, DispatcherPriority.Background);

        if (_statusFilePath is not null)
        {
            _displayedState = state;
            if (!wasVisible && _window.IsVisible)
            {
                CaptureTransition("shown", state);
            }

            var visibility = usedFallback ? "visible-fallback-no-valid-anchor" : "visible";
            Dispatcher.UIThread.Post(() =>
            {
                if (_window.IsVisible && ReferenceEquals(_window.DataContext, state))
                {
                    _window.UpdateLayout();
                    WriteStatus(visibility, state);
                }
            }, DispatcherPriority.Background);
        }
    }

    private bool PositionWindow(CandidateWindowViewState state, PixelRect? automation, out bool usedFallback, out nint targetRoot)
    {
        usedFallback = false;
        targetRoot = 0;
        var point = new PixelPoint(state.AnchorX, state.AnchorY);
        var top = point.Y;
        PixelRect? exclusion = null;
        if (state.Anchor is { } anchor)
        {
            if (anchor.SessionId != state.SessionId || !OperatingSystem.IsWindows())
            {
                _diagnostics.Write($"anchor-invalid version={_presentationVersion} anchorSession={anchor.SessionId} windows={OperatingSystem.IsWindows()}");
                return false;
            }

            var window = (nint)anchor.WindowHandle;
            var thread = InputTargetMethods.GetWindowThreadProcessId(window, out var process);
            if (!InputTargetMethods.IsWindow(window) || process != anchor.ProcessId || thread != anchor.ThreadId)
            {
                WriteStatus($"anchor-target-mismatch process={process} thread={thread}", state);
                return false;
            }
            if (anchor.WindowIdentityProperty is { } property)
            {
                var actual = (long)InputTargetMethods.GetWindowProperty(window, property);
                if (anchor.WindowIdentity == 0 || actual != anchor.WindowIdentity)
                {
                    WriteStatus($"anchor-window-identity-mismatch actual={actual}", state);
                    return false;
                }
            }
            var gui = new GuiThreadInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<GuiThreadInfo>() };
            targetRoot = GetAncestor(window, GetRootAncestor);
            // Attached input queues can report an active top-level window owned by a different thread.
            var queried = InputTargetMethods.GetGUIThreadInfo(0, ref gui);
            var error = queried ? 0 : System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            var activeRoot = gui.Active == 0 ? 0 : GetAncestor(gui.Active, GetRootAncestor);
            if (targetRoot == 0 || !queried || gui.Focus != window || gui.Active == 0 || activeRoot != targetRoot)
            {
                WriteStatus($"anchor-focus-mismatch focus=0x{gui.Focus:X} active=0x{gui.Active:X} root=0x{targetRoot:X} activeRoot=0x{activeRoot:X} queried={queried} error={error}", state);
                return false;
            }

            if (anchor.IsValid && InputTargetMethods.TryGetPhysicalPoint(window, anchor.ClientX, anchor.ClientY, out var current))
            {
                point = new PixelPoint(current.X, current.Y);
                top = anchor.ClientExcludeTop is { } clientTop &&
                      InputTargetMethods.TryGetPhysicalPoint(window, anchor.ClientX, clientTop, out var upper)
                    ? upper.Y : current.Y + anchor.ExcludeTop - anchor.ScreenY;

                if (anchor.ClientExclusion is { } area && area.Left <= area.Right && area.Top <= area.Bottom &&
                    InputTargetMethods.TryGetPhysicalPoint(window, area.Left, area.Top, out var start) &&
                    InputTargetMethods.TryGetPhysicalPoint(window, area.Right, area.Bottom, out var end) &&
                    end.X > start.X && end.Y > start.Y)
                {
                    exclusion = new PixelRect(start.X, start.Y, end.X - start.X, end.Y - start.Y);
                }
            }
            else if (automation is { } editor)
            {
                point = new PixelPoint(editor.X, editor.Bottom);
                top = editor.Y;
            }
            else
            {
                usedFallback = true;
                if (GetPhysicalCursorPos(out var cursor))
                {
                    point = new PixelPoint(cursor.X, cursor.Y);
                }
                else if (GetWindowRect(window, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top &&
                    InputTargetMethods.TryGetPhysicalPoint(window, 8, 24, out var origin))
                {
                    point = new PixelPoint(origin.X, origin.Y);
                }
                else if (GetWindowRect(targetRoot, out bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                {
                    point = new PixelPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
                }
                else
                {
                    _diagnostics.Write($"fallback-exhausted version={_presentationVersion} root=0x{targetRoot:X}");
                    return false;
                }
                top = point.Y;
            }
        }
        else if (state.AnchorX == 0 && state.AnchorY == 0)
        {
            WriteStatus("hidden-no-valid-anchor", state);
            return false;
        }

        var screen = _window.Screens.ScreenFromPoint(point) ?? _window.Screens.Primary;
        if (screen is null)
        {
            _diagnostics.Write($"screen-missing version={_presentationVersion} point={point}");
            return false;
        }

        _window.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _diagnostics.Phase($"placement version={_presentationVersion} point={point} top={top} size={_window.DesiredSize} area={screen.WorkingArea} scaling={screen.Scaling} exclusion={exclusion}");
        _window.Position = CandidateWindowPlacement.Calculate
        (
            point, top, _window.DesiredSize,
            screen.Scaling, screen.WorkingArea, exclusion
        );
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out XiaoXiIme.ImeInterop.Rect bounds);

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetPhysicalCursorPos(out XiaoXiIme.ImeInterop.Point point);

    private void HideWindow()
    {
        _sample.Stop();
        _diagnostics.Phase($"hide version={_presentationVersion} wasVisible={_window.IsVisible}");
        if (_window.IsVisible)
        {
            _window.Hide();
            if (_statusFilePath is not null && _displayedState is { } displayedState)
            {
                CaptureTransition("hidden", displayedState);
                _displayedState = null;
            }
            WriteStatus("hidden", CandidateWindowViewState.Hidden);
        }
        _diagnostics.Phase($"hide-result version={_presentationVersion} {CandidateNativeDiagnostics.Capture(_window)}");
    }

    private void CaptureTransition(string transition, CandidateWindowViewState state)
    {
        var focus = GetFocusRequest().FocusWindowHandle;
        _visibilityTransition = $"{transition}|transitionUtc={DateTimeOffset.UtcNow:O}|transitionSession={state.SessionId.Value ?? "unknown"}|transitionRevision={state.CandidateRevision}|transitionFocus=0x{focus:X}";
    }

    private void WriteStatus(string visibility, CandidateWindowViewState state)
    {
        _diagnostics.Write($"decision version={_presentationVersion} result={visibility}");
        if (_statusFilePath is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_statusFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = _statusFilePath + ".tmp";
            File.WriteAllText
            (
                temporary,
                $"{visibility}|{state.CompositionText}|{state.Candidates.Count}|{state.Selection}|{DateTimeOffset.UtcNow:O}|session={state.SessionId}|source={state.Anchor?.Source}|failure={state.Anchor?.Failure}|anchor={state.Anchor}|position={_window.Position}|scaling={_window.RenderScaling}|firstCandidate={_window.GetFirstCandidateCenter()}|revision={state.CandidateRevision}|transition={_visibilityTransition}"
            );
            File.Move(temporary, _statusFilePath, true);
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.TraceError("Candidate UI status write failed: {0}", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Trace.TraceError("Candidate UI status write failed: {0}", exception);
        }
    }
}