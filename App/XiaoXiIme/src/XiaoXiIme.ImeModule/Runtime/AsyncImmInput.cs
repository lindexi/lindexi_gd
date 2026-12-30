using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeModule;

internal static class AsyncImmInput
{
    private static readonly ConcurrentDictionary<ImeSessionId, Session> Sessions = new();
    private static readonly ConcurrentDictionary<ImeSessionId, long> SuspendedGenerations = new();
    private static readonly string ReplyPipe = $"XiaoXiIme_Input_{Environment.ProcessId}_{Guid.NewGuid():N}";
    private static readonly Lazy<XiaoXiImeIpcClient> Client = new(() => new XiaoXiImeIpcClient(ReplyPipe, Receive,
        XiaoXiImeIpcOptions.Default with { OperationTimeout = XiaoXiImeIpcOptions.DefaultRequestTimeout }));
    private static readonly Channel<ImeInputEvent> Input = Channel.CreateUnbounded<ImeInputEvent>(new() { SingleReader = true });
    private static readonly Task Sender = Task.Run(SendAsync);
    [ThreadStatic] private static nint t_dispatchWindow;

    internal static bool HasPending(HImc context) => HasPending(ImeInputIdentity.Resolve(context));

    internal static bool HasPending(ImeSessionId id) =>
        Sessions.TryGetValue(id, out var session) && Volatile.Read(ref session.Sent) != session.Applied;

    internal static bool IsSuspended(ImeSessionId id) => SuspendedGenerations.ContainsKey(id);

    internal static void Invalidate(ImeSessionId id, bool suspend = false)
    {
        if (!suspend)
        {
            SuspendedGenerations.TryRemove(id, out _);
        }

        if (Sessions.TryRemove(id, out var session))
        {
            if (suspend && !session.Failed && Volatile.Read(ref session.Sent) == session.Applied && session.Results.IsEmpty)
            {
                SuspendedGenerations[id] = session.Generation;
            }
            session.Results.Clear();
        }
    }

    internal static bool IsSwitchingToEnglish(ImeSessionId id) =>
        Sessions.TryGetValue(id, out var session) && session.SwitchToEnglishSequence != 0;

    internal static bool Enqueue(HImc context, ImeKey key, bool switchToEnglish = false)
    {
        if (!ImeIpcCircuit.Shared.TryEnter(out var circuitGeneration))
        {
            ImeFocusDiagnostics.Record("input-suspended", $"himc=0x{context.Value:X}");
            return false;
        }
        var id = ImeInputIdentity.Resolve(context);
        var anchor = ImeCandidateAnchorReader.Read(context, id,
            queryStart: !ImeModuleRuntime.GetLocalComposing(id) && !HasPending(id));
        var focus = GetFocus();
        if (anchor is null || anchor.Target.WindowHandle == 0 || anchor.Target.WindowHandle != (long)focus)
        {
            ImeFocusDiagnostics.Record("input-focus-rejected", $"session={id} hwnd=0x{anchor?.Target.WindowHandle:X} focus=0x{focus:X}");
            return false;
        }

        if (t_dispatchWindow == 0)
        {
            t_dispatchWindow = ImeUiWindowClass.CreateDispatchWindow();
            if (t_dispatchWindow == 0)
            {
                ImeLifecycleDiagnostics.RecordFailure("AsyncImmInput.CreateWindow", errorCode: Marshal.GetLastPInvokeError());
                return false;
            }
        }

        var dispatchWindow = t_dispatchWindow;
        var session = Sessions.GetOrAdd(id, _ => new Session(context, (nint)anchor.Target.WindowHandle, dispatchWindow, circuitGeneration));
        if (session.CircuitGeneration != circuitGeneration || session.Failed || session.SwitchToEnglishSequence != 0)
        {
            ImeFocusDiagnostics.Record("input-session-rejected", $"session={id} circuit={circuitGeneration} current={session.CircuitGeneration} failed={session.Failed} switching={session.SwitchToEnglishSequence}");
            return false;
        }
        if (!HasPending(id) && !ImeModuleRuntime.GetLocalComposing(id))
        {
            session.NeedsStartPosition = anchor.Position is null;
        }
        SuspendedGenerations.TryRemove(id, out var resumeGeneration);
        var request = new ImeProcessKeyRequest
            (key, id, session.Generation, Interlocked.Increment(ref session.Sent), anchor, resumeGeneration);
        if (switchToEnglish)
        {
            session.SwitchToEnglishSequence = request.SequenceNumber;
        }
        TraceInput("input-enqueue", request);
        if (Input.Writer.TryWrite(new ImeInputEvent(ReplyPipe, request)))
        {
            return true;
        }
        TraceInput("input-queue-rejected", request);
        Invalidate(id);
        return false;
    }

    private static void TraceInput(string stage, ImeProcessKeyRequest request) =>
        ImeFocusDiagnostics.Record(stage, $"session={request.SessionId} generation={request.Generation} seq={request.SequenceNumber} hwnd=0x{request.Anchor?.Target.WindowHandle:X}");

    private static async Task SendAsync()
    {
        try
        {
            await SendCoreAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Input.Writer.TryComplete();
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(SendAsync), exception);
        }
    }

    private static async Task SendCoreAsync()
    {
        long? lastSend = null;
        await foreach (var input in Input.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var request = input.Request;
            if (!Sessions.TryGetValue(request.SessionId, out var session) || session.Generation != request.Generation)
            {
                TraceInput("input-stale", request);
                continue;
            }

            try
            {
                if (!ImeIpcCircuit.Shared.TryEnter(out var generation) || generation != session.CircuitGeneration || session.Failed)
                {
                    TraceInput("input-circuit-rejected", request);
                    FailInput(request);
                    continue;
                }
                var sent = await ImeHostActivation.WaitForInputAsync
                (
                    () => Sessions.TryGetValue(request.SessionId, out var current) && ReferenceEquals(current, session) &&
                          !session.Failed && ImeIpcCircuit.Shared.TryEnter(out var currentGeneration) &&
                          currentGeneration == generation && HasForegroundFocus(session.TargetWindow),
                    () => lastSend is { } sentAt && request.SequenceNumber > 1 &&
                          System.Diagnostics.Stopwatch.GetElapsedTime(sentAt) < TimeSpan.FromSeconds(1)
                        ? Task.FromResult(true)
                        : ImeHostActivation.EnsureReadyAsync(Client.Value),
                    async () =>
                    {
                        var started = System.Diagnostics.Stopwatch.GetTimestamp();
                        TraceInput("input-send", request);
                        await Client.Value.SendInputAsync(input).ConfigureAwait(false);
                        lastSend = System.Diagnostics.Stopwatch.GetTimestamp();
                        var remaining = XiaoXiImeIpcOptions.DefaultRequestTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                        _ = CheckDeadlineAsync(session, request, remaining);
                    }
                ).ConfigureAwait(false);
                if (!sent)
                {
                    TraceInput("input-not-ready", request);
                    FailInput(request);
                }
            }
            catch (Exception exception) when (ImeHostBridge.IsHostUnavailable(exception))
            {
                lastSend = null;
                TraceInput("input-send-failed", request);
                ImeLifecycleDiagnostics.RecordFailure(nameof(SendCoreAsync), exception);
                if (FailInput(request) && (exception is TimeoutException || exception.InnerException is TimeoutException))
                {
                    RecordTimeout(session.CircuitGeneration);
                }
                else if (exception is not TimeoutException && exception.InnerException is not TimeoutException)
                {
                    ImeIpcCircuit.Shared.Complete(session.CircuitGeneration, timedOut: false);
                }
            }
            catch (Exception exception)
            {
                TraceInput("input-send-error", request);
                ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(SendAsync), exception);
                FailInput(request);
            }
        }
    }

    private static async Task CheckDeadlineAsync(Session session, ImeProcessKeyRequest request, TimeSpan remaining)
    {
        try
        {
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining).ConfigureAwait(false);
            }
            if (Volatile.Read(ref session.Received) < request.SequenceNumber &&
                Sessions.TryGetValue(request.SessionId, out var current) && ReferenceEquals(session, current))
            {
                TraceInput("input-reply-timeout", request);
                if (FailInput(request))
                {
                    RecordTimeout(session.CircuitGeneration);
                }
            }
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(CheckDeadlineAsync), exception);
            FailInput(request);
        }
    }

    private static void Receive(ImeProcessKeyResponse result) => Receive(result, failed: false);

    internal static void RecordTimeout(long generation)
    {
        if (!ImeIpcCircuit.Shared.Complete(generation, timedOut: true))
        {
            return;
        }

        ImeLifecycleDiagnostics.RecordFailure("IPC suspended for one minute after five consecutive timeouts");
        SuspendedGenerations.Clear();
        foreach (var (id, session) in Sessions)
        {
            if (session.CircuitGeneration == generation)
            {
                Receive(new(new(ImeSessionSnapshot.Empty, null, true), id, session.Generation), failed: true);
            }
        }
    }

    private static bool FailInput(ImeProcessKeyRequest request)
    {
        try
        {
            return Receive(new(new(ImeSessionSnapshot.Empty, null, true), request.SessionId, request.Generation, request.SequenceNumber), failed: true);
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(FailInput), exception);
            return false;
        }
    }

    private static bool Receive(ImeProcessKeyResponse result, bool failed)
    {
        try
        {
            var accepted = ReceiveCore(result, failed);
            ImeFocusDiagnostics.Record("input-reply", $"session={result.SessionId} generation={result.Generation} seq={result.ProcessedThroughSequence} failed={failed} accepted={accepted}");
            return accepted;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(Receive), exception);
            return false;
        }
    }

    private static bool ReceiveCore(ImeProcessKeyResponse result, bool failed)
    {
        if (!Sessions.TryGetValue(result.SessionId, out var session) || result.Generation != session.Generation)
        {
            return false;
        }
        if (!failed && (!ImeIpcCircuit.Shared.TryEnter(out var generation) || generation != session.CircuitGeneration))
        {
            return false;
        }

        lock (session)
        {
            var sequence = result.ProcessedThroughSequence;
            if (session.Failed || (sequence > 0 && sequence <= session.Received))
            {
                return false;
            }

            session.Failed = failed;
            if (failed)
            {
                session.Results.Clear();
            }
            else if (sequence > 0)
            {
                ImeIpcCircuit.Shared.Complete(session.CircuitGeneration, timedOut: false);
            }
            if (sequence > 0 && !failed)
            {
                Volatile.Write(ref session.Received, sequence);
            }
            session.Results.Enqueue((result, failed));
        }
        if (!PostMessage(session.DispatchWindow, ImeUiWindowClass.ApplyInputMessage, 0, 0))
        {
            var error = Marshal.GetLastPInvokeError();
            Invalidate(result.SessionId);
            ImeLifecycleDiagnostics.RecordFailure("AsyncImmInput.PostResult", errorCode: error);
        }
        return true;
    }

    internal static void ApplyPending(nint window)
    {
        foreach (var (id, session) in Sessions)
        {
            if (session.DispatchWindow != window)
            {
                continue;
            }

            while (session.Results.TryDequeue(out var item))
            {
                if (!IsCurrentContext(session, id))
                {
                    Invalidate(id);
                    break;
                }

                if (!item.Failed && (!ImeIpcCircuit.Shared.TryEnter(out var generation) || generation != session.CircuitGeneration))
                {
                    continue;
                }
                var result = item.Result;
                if (result.ProcessedThroughSequence > 0 && result.ProcessedThroughSequence <= session.Applied)
                {
                    continue;
                }

                ImeLifecycleDiagnostics.Record("AsyncInput", session.Context.Value, result.Result.Handled ? 1 : 0,
                    $"apply sequence={result.ProcessedThroughSequence} commit={result.Result.CommitText?.Length ?? 0} failed={item.Failed}");
                try
                {
                    var applied = ImeExports.ApplyAsyncInputResult(session.Context, id, result);
                    if (applied && session.NeedsStartPosition && result.Result.Snapshot.IsComposing)
                    {
                        session.NeedsStartPosition = false;
                        ImeModuleRuntime.RefreshCompositionStart(session.Context, id);
                    }
                    if (result.ProcessedThroughSequence == session.SwitchToEnglishSequence &&
                        session.SwitchToEnglishSequence != 0)
                    {
                        session.SwitchToEnglishSequence = 0;
                        if (applied && !item.Failed && IsCurrentContext(session, id))
                        {
                            ImeExports.CompleteSwitchToEnglish(session.Context);
                        }
                    }
                }
                catch (Exception error)
                {
                    Invalidate(id);
                    ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ApplyPending), error);
                    break;
                }
                if (result.ProcessedThroughSequence > 0)
                {
                    session.Applied = result.ProcessedThroughSequence;
                }
                if (item.Failed)
                {
                    Invalidate(id);
                    break;
                }
            }
        }
    }

    private static bool IsCurrentContext(Session session, ImeSessionId id)
    {
        if (GetFocus() != session.TargetWindow || !HasForegroundFocus(session.TargetWindow))
        {
            return false;
        }

        var context = ImmGetContext(session.TargetWindow);
        if (context == 0)
        {
            return false;
        }
        try
        {
            return context == session.Context.Value && ImeInputIdentity.Resolve(session.Context) == id;
        }
        finally
        {
            ImmReleaseContext(session.TargetWindow, context);
        }
    }

    private static bool HasForegroundFocus(nint window)
    {
        var foreground = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return InputTargetMethods.GetGUIThreadInfo(0, ref foreground) && foreground.Focus == window;
    }

    private sealed class Session(HImc context, nint targetWindow, nint dispatchWindow, long circuitGeneration)
    {
        internal HImc Context { get; } = context;
        internal nint TargetWindow { get; } = targetWindow;
        internal nint DispatchWindow { get; } = dispatchWindow;
        internal long Generation { get; } = ImeInputIdentity.NextSequence();
        internal long Sent;
        internal long Applied;
        internal long Received;
        internal long SwitchToEnglishSequence;
        internal bool NeedsStartPosition;
        internal long CircuitGeneration { get; } = circuitGeneration;
        internal volatile bool Failed;
        internal ConcurrentQueue<(ImeProcessKeyResponse Result, bool Failed)> Results { get; } = new();
    }

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll")]
    private static extern int ImmReleaseContext(nint window, nint context);
}
