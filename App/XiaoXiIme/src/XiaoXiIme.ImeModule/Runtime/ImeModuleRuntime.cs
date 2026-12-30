using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;
using XiaoXiIme.ImeIpc;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("XiaoXiIme.ImeModule.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("XiaoXiIme.SandboxRunner")]

namespace XiaoXiIme.ImeModule;

public static class ImeModuleRuntime
{
    private static readonly Lock SyncRoot = new();
    private static readonly Dictionary<ImeSessionId, ImeSessionSnapshot> s_snapshots = [];
    private static readonly HashSet<HImc> s_activeContexts = [];
    private static ImeHostBridge? s_bridge;
    private static ImeSessionId s_lastSessionId = ImeSessionId.Default;
    private static ImeProcessResult s_lastResult = new(ImeSessionSnapshot.Empty, null, false);
    private static ImeCompositionContextReader s_compositionContextReader = new(ImmContextAccessor.Instance);
    private static Func<ImeKey, ImeProcessResult>? s_processKeyForTesting;
    private static Func<string, ImeProcessResult>? s_setCompositionForTesting;
    private static Func<string, ImeCandidate[]>? s_queryConversionListForTesting;
    private static Func<string, ImeCandidate[]>? s_queryReverseConversionListForTesting;
    private static Func<ImeRegisterWordRequest, ImeRegisterWordResponse>? s_registerWordForTesting;

    public static ImeProcessResult ProcessVirtualKey(ushort virtualKey, uint modifiers = 0) =>
        ProcessVirtualKey(virtualKey, modifiers, default);

    public static ImeProcessResult ProcessVirtualKey(ushort virtualKey, uint modifiers, HImc inputContext)
    {
        var key = ImeKeyTranslator.Translate(virtualKey, modifiers);
        if (key.Kind is ImeKeyKind.Other)
        {
            return new ImeProcessResult(ImeSessionSnapshot.Empty, CommitText: null, Handled: false);
        }

        return ProcessTranslatedKey(key, inputContext);
    }

    public static ImeProcessResult ProcessTranslatedKey(ImeKey key, HImc inputContext)
    {
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        var result = ProcessKey(key, sessionId, inputContext);
        SetSnapshot(sessionId, result.Snapshot);
        SetLastResult(sessionId, result);
        if (key.Kind == ImeKeyKind.Escape)
        {
            ImeLifecycleDiagnostics.Record("ProcessTranslatedKey.Escape", inputContext.Value, 0, "after-host");
        }

        return result;
    }

    public static ImeToAsciiResult ConvertVirtualKey(ushort virtualKey, uint modifiers = 0) =>
        ConvertVirtualKey(virtualKey, modifiers, default);

    public static ImeToAsciiResult ConvertVirtualKey(ushort virtualKey, uint modifiers, HImc inputContext)
    {
        return ImeToAsciiResult.FromProcessResult(ProcessVirtualKey(virtualKey, modifiers, inputContext));
    }

    public static ImeProcessResult SetComposition(string composition) =>
        SetComposition(composition, default);

    public static ImeProcessResult SetComposition(string composition, HImc inputContext)
    {
        ArgumentNullException.ThrowIfNull(composition);
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        var result = SetHostComposition(composition, sessionId);
        SetSnapshot(sessionId, result.Snapshot);
        SetLastResult(sessionId, result);
        return result;
    }

    public static ImeToAsciiResult ConvertComposition(string composition, HImc inputContext)
    {
        return ImeToAsciiResult.FromProcessResult(SetComposition(composition, inputContext));
    }

    public static ImeCandidate[] QueryConversionList(string source) =>
        QueryConversionList(source, default);

    public static ImeCandidate[] QueryConversionList(string source, HImc inputContext)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        return QueryHostConversionList(source, sessionId, ImeConversionListKind.Conversion);
    }

    public static ImeCandidate[] QueryReverseConversionList(string source) =>
        QueryReverseConversionList(source, default);

    public static ImeCandidate[] QueryReverseConversionList(string source, HImc inputContext)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        return QueryHostConversionList(source, sessionId, ImeConversionListKind.ReverseConversion);
    }

    public static ImeRegisterWordResponse RegisterWord(ImeRegisterWordRequest request) =>
        RegisterWord(request, default);

    public static ImeRegisterWordResponse RegisterWord(ImeRegisterWordRequest request, HImc inputContext)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        return RegisterHostWord(request with { SessionId = sessionId.IsUnspecified ? request.SessionId : sessionId });
    }

    public static ImeResetSessionResponse ResetSession(HImc inputContext)
    {
        ImeLifecycleDiagnostics.Record("ResetSession", inputContext.Value, 0, "before");
        var sessionId = ImeInputIdentity.Resolve(inputContext);
        var response = ResetHostSession(new ImeResetSessionRequest(sessionId));
        lock (SyncRoot)
        {
            s_snapshots.Remove(sessionId);
            if (s_lastSessionId == sessionId)
            {
                s_lastSessionId = ImeSessionId.Default;
                s_lastResult = new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
            }
        }

        return response;
    }

    public static ImeResetSessionResponse ResetAllSessions()
    {
        var response = ResetHostSession(new ImeResetSessionRequest(ResetAll: true));
        lock (SyncRoot)
        {
            s_snapshots.Clear();
            s_lastSessionId = ImeSessionId.Default;
            s_lastResult = new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
        }

        return response;
    }

    public static bool ShouldProcessVirtualKey(ushort virtualKey, uint modifiers = 0)
    {
        return ShouldProcessVirtualKey(virtualKey, modifiers, default);
    }

    public static bool ShouldProcessVirtualKey(ushort virtualKey, uint modifiers, HImc inputContext) =>
        ShouldProcessTranslatedKey(ImeKeyTranslator.Translate(virtualKey, modifiers), inputContext);

    /// <summary>Checks ownership of already layout-resolved input using the shared core contract.</summary>
    public static bool ShouldProcessTranslatedKey(ImeKey key, HImc inputContext) =>
        ShouldProcessTranslatedKey(key, inputContext, out _);

    internal static bool ShouldProcessTranslatedKey(ImeKey key, HImc inputContext, out KeyRoute route)
    {
        if (!ImeIpcCircuit.Shared.TryEnter(out _))
        {
            route = new("circuit-open");
            return false;
        }

        if (key.Kind == ImeKeyKind.Other)
        {
            route = new("untranslated-or-shortcut");
            return false;
        }

        if (!s_compositionContextReader.IsReceivingChinese(inputContext))
        {
            route = new("not-receiving-chinese");
            return false;
        }

        var sessionId = ImeInputIdentity.Resolve(inputContext);
        if (ImeInputIdentity.UsesNativeContext && AsyncImmInput.IsSwitchingToEnglish(sessionId))
        {
            route = new("switching-to-english", sessionId);
            return false;
        }
        ImeSessionSnapshot snapshot;
        lock (SyncRoot)
        {
            if (!s_snapshots.TryGetValue(sessionId, out var cached))
            {
                snapshot = key.Character == ';' && !ImeInputIdentity.UsesNativeContext
                    ? (s_bridge ?? GetBridge()).GetSnapshot(sessionId)
                    : ImeSessionSnapshot.Empty;
            }
            else
            {
                snapshot = cached;
            }
        }

        var localComposing = snapshot.IsComposing;
        var pending = inputContext.Value != 0 && ImeInputIdentity.UsesNativeContext && AsyncImmInput.HasPending(inputContext);
        if (pending)
        {
            snapshot = snapshot with { IsComposing = true };
        }

        var handled = XiaoXiIme.ImeCore.ImeContext.ShouldProcessKey(key, snapshot);
        route = new(handled ? "core-accepted" : snapshot.IsComposing ? "core-declined" : "core-declined-idle",
            sessionId, localComposing, pending);
        return handled;
    }

    internal readonly record struct KeyRoute(string Reason, ImeSessionId Session = default,
        bool? LocalComposing = null, bool? Pending = null);

    internal static bool GetLocalComposing(ImeSessionId session)
    {
        lock (SyncRoot)
        {
            return s_snapshots.TryGetValue(session, out var snapshot) && snapshot.IsComposing;
        }
    }

    internal static bool IsComposing(HImc inputContext)
    {
        lock (SyncRoot)
        {
            return GetSnapshot(ImeInputIdentity.Resolve(inputContext)).IsComposing;
        }
    }

    internal static void ActivateSelectedContext(HImc inputContext)
    {
        if (inputContext.Value == 0 || !ImeInputIdentity.UsesNativeContext)
        {
            return;
        }

        s_compositionContextReader.InitializeConversionMode(inputContext);
        var session = ImeInputIdentity.Resolve(inputContext);
        var anchor = ImeCandidateAnchorReader.Read(inputContext, session);
        // A focused HIMC can be active before the application supplies a caret or composition position.
        if (anchor is { Target.WindowHandle: not 0 } && anchor.Target.WindowHandle == (long)GetFocus())
        {
            SetActiveContext(inputContext, true);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetFocus();

    internal static void SetActiveContext(HImc inputContext, bool active) =>
        UpdateActiveContext(inputContext, active, refreshOnly: false);

    private static void UpdateActiveContext(HImc inputContext, bool active, bool refreshOnly)
    {
        if (!ImeInputIdentity.UsesNativeContext)
        {
            return;
        }
        if (inputContext.Value == 0)
        {
            ImeFocusDiagnostics.Record("target-skipped", $"himc=0x0 active={active} refresh={refreshOnly} reason=no-context");
            return;
        }

        lock (SyncRoot)
        {
            if (refreshOnly && !s_activeContexts.Contains(inputContext))
            {
                ImeFocusDiagnostics.Record("target-skipped", $"himc=0x{inputContext.Value:X} active={active} refresh=True reason=inactive-context");
                return;
            }
            if (active)
            {
                s_compositionContextReader.InitializeConversionMode(inputContext);
                s_activeContexts.Add(inputContext);
            }
            else
            {
                s_activeContexts.Remove(inputContext);
            }

            var sessionId = ImeInputIdentity.Resolve(inputContext);
            if (!active)
            {
                AsyncImmInput.Invalidate(sessionId, suspend: true);
            }
            GetBridge().QueueInputTargetUpdate(new ImeInputTargetUpdate
            (
                ImeInputIdentity.OwnerId,
                ImeInputIdentity.NextSequence(), sessionId, $"{unchecked((ulong)inputContext.Value):x}", active,
                ImeCandidateAnchorReader.Read(inputContext, sessionId)
            ));
        }
    }

    internal static void RefreshCompositionStart(HImc inputContext, ImeSessionId sessionId)
    {
        // Some hosts expose character zero only after WM_IME_STARTCOMPOSITION.
        var anchor = ImeCandidateAnchorReader.Read(inputContext, sessionId, queryStart: true);
        if (anchor?.Position is null || anchor.Target.WindowHandle != (long)GetFocus()) return;
        lock (SyncRoot)
        {
            if (!s_activeContexts.Contains(inputContext) || !GetSnapshot(sessionId).IsComposing ||
                ImeInputIdentity.Resolve(inputContext) != sessionId) return;
            GetBridge().QueueInputTargetUpdate(new ImeInputTargetUpdate
            (
                ImeInputIdentity.OwnerId, ImeInputIdentity.NextSequence(), sessionId,
                $"{unchecked((ulong)inputContext.Value):x}", true, anchor
            ));
        }
    }

    internal static void RefreshInputTarget(HImc inputContext) =>
        UpdateActiveContext(inputContext, active: true, refreshOnly: true);

    internal static void SetBridgeForTesting(ImeHostBridge? bridge)
    {
        lock (SyncRoot)
        {
            s_bridge?.Dispose();
            s_bridge = bridge;
            s_snapshots.Clear();
            s_lastSessionId = ImeSessionId.Default;
            s_lastResult = new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
            s_processKeyForTesting = null;
            s_setCompositionForTesting = null;
            s_queryConversionListForTesting = null;
            s_queryReverseConversionListForTesting = null;
            s_registerWordForTesting = null;
        }
    }

    internal static void SetProcessKeyHandlerForTesting(Func<ImeKey, ImeProcessResult>? processKey)
    {
        lock (SyncRoot)
        {
            s_processKeyForTesting = processKey;
            s_setCompositionForTesting = null;
            s_snapshots.Clear();
            s_lastSessionId = ImeSessionId.Default;
            s_lastResult = new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
        }
    }

    internal static void SetCompositionHandlerForTesting(Func<string, ImeProcessResult>? setComposition)
    {
        lock (SyncRoot)
        {
            s_setCompositionForTesting = setComposition;
            s_snapshots.Clear();
            s_lastSessionId = ImeSessionId.Default;
            s_lastResult = new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
        }
    }

    internal static void SetConversionListHandlerForTesting(Func<string, ImeCandidate[]>? queryConversionList)
    {
        lock (SyncRoot)
        {
            s_queryConversionListForTesting = queryConversionList;
        }
    }

    internal static void SetReverseConversionListHandlerForTesting
        (Func<string, ImeCandidate[]>? queryReverseConversionList)
    {
        lock (SyncRoot)
        {
            s_queryReverseConversionListForTesting = queryReverseConversionList;
        }
    }

    internal static void SetRegisterWordHandlerForTesting
        (Func<ImeRegisterWordRequest, ImeRegisterWordResponse>? registerWord)
    {
        lock (SyncRoot)
        {
            s_registerWordForTesting = registerWord;
        }
    }

    internal static ImeSessionSnapshot GetSnapshotForTesting() => GetSnapshotForTesting(s_lastSessionId);

    internal static ImeSessionSnapshot GetSnapshotForTesting(ImeSessionId sessionId)
    {
        lock (SyncRoot)
        {
            return GetSnapshot(sessionId);
        }
    }

    internal static ImeProcessResult GetLastProcessResultForTesting()
    {
        lock (SyncRoot)
        {
            return s_lastResult;
        }
    }

    internal static ImeSessionId GetLastSessionIdForTesting()
    {
        lock (SyncRoot)
        {
            return s_lastSessionId;
        }
    }

    internal static void SetSnapshotForTesting(ImeSessionSnapshot snapshot) =>
        SetSnapshotForTesting(ImeSessionId.Default, snapshot);

    internal static void SetSnapshotForTesting(ImeSessionId sessionId, ImeSessionSnapshot snapshot)
    {
        SetSnapshot(sessionId.Effective, snapshot);
    }

    internal static void SetCompositionContextReaderForTesting(ImeCompositionContextReader? reader)
    {
        s_compositionContextReader = reader ?? new ImeCompositionContextReader(ImmContextAccessor.Instance);
        ImeInputIdentity.ContextAccessor = s_compositionContextReader.ContextAccessor;
    }

    private static void SetSnapshot(ImeSessionId sessionId, ImeSessionSnapshot snapshot)
    {
        lock (SyncRoot)
        {
            s_snapshots[sessionId.Effective] = snapshot;
        }
    }

    private static ImeSessionSnapshot GetSnapshot(ImeSessionId sessionId)
    {
        return s_snapshots.TryGetValue(sessionId.Effective, out var snapshot)
            ? snapshot
            : ImeSessionSnapshot.Empty;
    }

    private static void SetLastResult(ImeSessionId sessionId, ImeProcessResult result)
    {
        lock (SyncRoot)
        {
            s_lastSessionId = sessionId.Effective;
            s_lastResult = result;
        }
    }

    internal static void RecordAsyncResult(ImeSessionId id, ImeProcessResult result)
    {
        SetSnapshot(id, result.Snapshot);
        SetLastResult(id, result);
    }

    internal static string? LastBridgeError => s_bridge?.LastError;

    private static ImeHostBridge GetBridge()
    {
        lock (SyncRoot)
        {
            return s_bridge ??= new ImeHostBridge();
        }
    }

    private static ImeProcessResult ProcessKey(ImeKey key, ImeSessionId sessionId, HImc inputContext)
    {
        Func<ImeKey, ImeProcessResult>? processKey;
        ImeHostBridge? bridge;
        lock (SyncRoot)
        {
            processKey = s_processKeyForTesting;
            bridge = s_bridge;
        }

        if (processKey is not null)
        {
            return processKey(key);
        }

        return (bridge ?? GetBridge()).ProcessKey
        (
            key, sessionId,
            ImeCandidateAnchorReader.Read(inputContext, sessionId, queryStart: !GetLocalComposing(sessionId))
        );
    }

    private static ImeProcessResult SetHostComposition(string composition, ImeSessionId sessionId)
    {
        Func<string, ImeProcessResult>? setComposition;
        Func<ImeKey, ImeProcessResult>? processKey;
        ImeHostBridge? bridge;
        lock (SyncRoot)
        {
            setComposition = s_setCompositionForTesting;
            processKey = s_processKeyForTesting;
            bridge = s_bridge;
        }

        if (setComposition is not null)
        {
            return setComposition(composition);
        }

        if (processKey is not null)
        {
            return new ImeProcessResult(ImeSessionSnapshot.Empty, null, false);
        }

        return (bridge ?? GetBridge()).SetComposition(composition, sessionId);
    }

    private static ImeCandidate[] QueryHostConversionList
        (string source, ImeSessionId sessionId, ImeConversionListKind kind)
    {
        Func<string, ImeCandidate[]>? queryConversionList;
        ImeHostBridge? bridge;
        lock (SyncRoot)
        {
            queryConversionList = kind == ImeConversionListKind.ReverseConversion
                ? s_queryReverseConversionListForTesting
                : s_queryConversionListForTesting;
            bridge = s_bridge;
        }

        if (queryConversionList is not null)
        {
            return queryConversionList(source) ?? [];
        }

        return (bridge ?? GetBridge()).QueryConversionList(source, sessionId, kind) ?? [];
    }

    private static ImeRegisterWordResponse RegisterHostWord(ImeRegisterWordRequest request)
    {
        Func<ImeRegisterWordRequest, ImeRegisterWordResponse>? registerWord;
        ImeHostBridge? bridge;
        lock (SyncRoot)
        {
            registerWord = s_registerWordForTesting;
            bridge = s_bridge;
        }

        if (registerWord is not null)
        {
            return registerWord(request);
        }

        return (bridge ?? GetBridge()).RegisterWord(request);
    }

    private static ImeResetSessionResponse ResetHostSession(ImeResetSessionRequest request)
    {
        Func<ImeKey, ImeProcessResult>? processKey;
        ImeHostBridge? bridge;
        lock (SyncRoot)
        {
            processKey = s_processKeyForTesting;
            bridge = s_bridge;
        }

        if (processKey is not null)
        {
            return new ImeResetSessionResponse
            (
                request.ResetAll ? ImeSessionId.Unspecified : request.SessionId.Effective,
                true
            );
        }

        return (bridge ?? GetBridge()).ResetSession(request);
    }
}