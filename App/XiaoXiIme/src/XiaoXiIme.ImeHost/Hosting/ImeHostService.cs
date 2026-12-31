using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeCore;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeHost;

public sealed class ImeHostService : IDisposable
{
    private readonly ProductSettingsStore? _productSettings;
    private string _inputSchemeSource = "explicitContext";
    private readonly Func<ImeContext> _createImeContext;
    private string? _dictionaryInputScheme;
    private string? _dictionaryLoadError;
    private readonly string? _dictionaryPackagePath;
    private readonly Dictionary<ImeSessionId, ImeContext> _imeContexts = [];
    private readonly Dictionary<ImeSessionId, long> _keyGenerations = [];
    private readonly Dictionary<ImeSessionId, CompositionAnchor> _anchors = [];
    private readonly Dictionary<string, long> _targetSequences = [];
    private readonly Dictionary<(string Owner, string Context), ImeSessionId> _targetIdentities = [];
    private readonly Dictionary<(uint Process, long Window), ImeSessionId> _activeTargets = [];
    private readonly HashSet<ImeSessionId> _retiredTargets = [];
    private readonly XiaoXiImeIpcServer _ipcServer;
    private readonly System.Threading.Channels.Channel<Func<CancellationToken, Task>> _input =
        System.Threading.Channels.Channel.CreateBounded<Func<CancellationToken, Task>>
            (new System.Threading.Channels.BoundedChannelOptions(128) { SingleReader = true });
    private readonly Dictionary<ImeSessionId, (string Pipe, long Generation)> _replyPipes = []; 
    private readonly CancellationTokenSource _inputShutdown = new();
    private Task? _inputWorker;
    private bool _isUsingFallbackDictionary;
    private readonly string? _isolatedUserDictionaryPath;
    private readonly string? _userDictionaryLoadError;
    private readonly string? _userDictionaryPath;
    private readonly UserDictionaryLearningCoordinator? _userDictionarySaveCoordinator;
    private readonly object _syncRoot = new();
    private Task _pendingRegistration = Task.CompletedTask;
    private bool _started;
    private string? _lastError;
    private string? _userDictionarySaveError => _userDictionarySaveCoordinator?.LastError;
    private ImeSessionId _lastActiveSessionId = ImeSessionId.Default;

    /// <param name="hostBaseDirectory">
    /// Optional release root used to resolve the shared dictionary. An explicit
    /// <paramref name="dictionaryPackagePath"/> overrides the location, not the input scheme.
    /// </param>
    public ImeHostService
    (
        XiaoXiImeIpcOptions? options = null,
        string? dictionaryPackagePath = null,
        string? userDictionaryPath = null,
        string? inputScheme = null,
        string? hostBaseDirectory = null,
        string? productSettingsPath = null
    )
        : this
        (
            new ProductSettingsStore(productSettingsPath, allowReadOnly: true), options, dictionaryPackagePath, userDictionaryPath,
            inputScheme, hostBaseDirectory
        )
    {
    }

    private ImeHostService
    (
        ProductSettingsStore settings, XiaoXiImeIpcOptions? options, string? packagePath, string? userPath,
        string? inputScheme, string? hostBaseDirectory
    )
        : this
        (
            LoadRuntimeDictionary
            (
                packagePath, userPath,
                !string.IsNullOrWhiteSpace(inputScheme)
                    ? inputScheme
                    : ProductSettingsStore.GetScheme(settings.Settings.InputScheme), hostBaseDirectory
            ), options, settings
        )
    {
        _inputSchemeSource = !string.IsNullOrWhiteSpace(inputScheme) ? "explicitParameter" :
            settings.Settings.Revision > 0 ? "userSettings" : "default";
    }

    /// <summary>Creates a Host around an explicitly supplied input context.</summary>
    public ImeHostService(ImeContext imeContext, XiaoXiImeIpcOptions? options = null)
        : this(CreateSingleContextFactory(imeContext), options)
    {
    }

    internal ImeHostService(Func<ImeContext> createImeContext, XiaoXiImeIpcOptions? options = null)
        : this
        (
            createImeContext, options, dictionaryPackagePath: null, dictionaryLoadError: null,
            isUsingFallbackDictionary: false
        )
    {
    }

    private static UserDictionary PrepareDictionary
        (IImeDictionary system, IEnumerable<UserDictionaryEntry> entries, ImeFuzzyRule[] rules)
    {
        var dictionary = new UserDictionary(system, entries);
        dictionary.EnableBackgroundPublication(lexicon => ImeContext.PrepareLexicon(lexicon, rules));
        return dictionary;
    }

    private ImeHostService(RuntimeDictionary runtimeDictionary, XiaoXiImeIpcOptions? options, ProductSettingsStore settings)
    {
        _productSettings = settings;
        var userDictionary = PrepareDictionary
            (runtimeDictionary.Dictionary, runtimeDictionary.UserDictionaryLoad.Entries, GetRules(settings.Settings.FuzzyRuleMask));
        _dictionaryPackagePath = runtimeDictionary.PackagePath;
        _dictionaryInputScheme = runtimeDictionary.InputScheme;
        _dictionaryLoadError = runtimeDictionary.LoadError;
        _isUsingFallbackDictionary = runtimeDictionary.IsFallback;
        _userDictionaryPath = runtimeDictionary.UserDictionaryPath;
        _userDictionaryLoadError = runtimeDictionary.UserDictionaryLoad.Error;
        _isolatedUserDictionaryPath = runtimeDictionary.UserDictionaryLoad.IsolatedCorruptFilePath;
        var userPath = runtimeDictionary.UserDictionaryPath;
        _userDictionarySaveCoordinator = new UserDictionaryLearningCoordinator
        (
            userDictionary,
            runtimeDictionary.UserDictionaryLoad is { Error: not null, IsolatedCorruptFilePath: null }
                ? static (_, _) => Task.FromException(new IOException(nameof(UserDictionaryStore)))
                : (entries, token) => UserDictionaryStore.SaveAsync(userPath, entries, token)
        );
        _createImeContext = () => new ImeContext
        (
            _userDictionarySaveCoordinator.Dictionary, learning =>
            {
                foreach (var segment in learning.Segments)
                {
                    _userDictionarySaveCoordinator.TryEnqueue(segment.Text, segment.CanonicalReading);
                }
            }
        ).PrepareFuzzyRulesChange(GetRules(settings.Settings.FuzzyRuleMask));
        _ipcServer = new XiaoXiImeIpcServer
        (
            ProcessKeyAsync,
            GetSnapshotAsync,
            GetUiStateAsync,
            GetHostStatusAsync,
            ResetSessionAsync,
            SetCompositionAsync,
            QueryConversionListAsync,
            RegisterWordAsync,
            options,
            GetProductSettingsAsync,
            SaveProductSettingsAsync,
            UpdateInputTargetAsync
        );
    }

    private ImeHostService
    (
        Func<ImeContext> createImeContext,
        XiaoXiImeIpcOptions? options,
        string? dictionaryPackagePath,
        string? dictionaryLoadError,
        bool isUsingFallbackDictionary
    )
    {
        _createImeContext = createImeContext ?? throw new ArgumentNullException(nameof(createImeContext));
        _dictionaryPackagePath = dictionaryPackagePath;
        _dictionaryLoadError = dictionaryLoadError;
        _isUsingFallbackDictionary = isUsingFallbackDictionary;
        _ipcServer = new XiaoXiImeIpcServer
        (
            ProcessKeyAsync,
            GetSnapshotAsync,
            GetUiStateAsync,
            GetHostStatusAsync,
            ResetSessionAsync,
            SetCompositionAsync,
            QueryConversionListAsync,
            RegisterWordAsync,
            options,
            updateInputTargetAsync: UpdateInputTargetAsync
        );
    }

    /// <summary>Reads saved preferences without reading or resetting input sessions.</summary>
    public Task<ImeProductSettingsResponse> GetProductSettingsAsync() =>
        Task.FromResult(ReadSettings(ImeProductSettingsError.None));

    private ImeProductSettingsResponse ReadSettings(ImeProductSettingsError error)
    {
        lock (_syncRoot)
        {
            return _productSettings?.Read(_dictionaryInputScheme, _inputSchemeSource, error)
                ?? new(Guid.Empty, new(), _dictionaryInputScheme, _inputSchemeSource, false, ImeProductSettingsError.Unsupported);
        }
    }

    /// <summary>Persists preferences and applies them to the running Host.</summary>
    public Task<ImeProductSettingsResponse> SaveProductSettingsAsync(ImeSaveProductSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_productSettings is null || _userDictionarySaveCoordinator is null || _dictionaryPackagePath is null)
        {
            return GetProductSettingsAsync();
        }

        return SaveSettingsAsync();

        async Task<ImeProductSettingsResponse> SaveSettingsAsync()
        {
            await _pendingRegistration.ConfigureAwait(false);
            return await _productSettings.SaveAsync(request, ReadSettings, ApplySettings).ConfigureAwait(false);
        }

        void ApplySettings(ImeProductSettings next, Action commit)
        {
            var current = _productSettings.Settings;
            var rules = GetRules(next.FuzzyRuleMask);
            if (next.InputScheme != current.InputScheme)
            {
                var scheme = ProductSettingsStore.GetScheme(next.InputScheme);
                var package = DictionaryPackageLoader.Load(_dictionaryPackagePath, scheme);
                var dictionary = PrepareDictionary(package, _userDictionarySaveCoordinator.Dictionary.GetEntries(), rules);
                lock (_syncRoot)
                {
                    var drafts = new Dictionary<ImeSessionId, ImeContext>();
                    foreach (var (id, session) in _imeContexts)
                    {
                        if (session.IsCreatingWord)
                        {
                            drafts.Add(id, session.PrepareDictionaryChange(dictionary).PrepareFuzzyRulesChange(rules));
                        }
                    }
                    commit();
                    _userDictionarySaveCoordinator.Dictionary = dictionary;
                    _dictionaryInputScheme = package.InputScheme;
                    _inputSchemeSource = "userSettings";
                    _dictionaryLoadError = null;
                    _isUsingFallbackDictionary = false;
                    _imeContexts.Clear();
                    foreach (var (id, anchor) in _anchors)
                    {
                        anchor.SetComposing(drafts.GetValueOrDefault(id)?.Snapshot.IsComposing == true);
                    }
                    foreach (var (id, session) in drafts)
                    {
                        _imeContexts.Add(id, session);
                    }
                }
                return;
            }

            lock (_syncRoot)
            {
                if (next.FuzzyRuleMask == current.FuzzyRuleMask)
                {
                    commit();
                    return;
                }

                _userDictionarySaveCoordinator.Dictionary.EnableBackgroundPublication
                    (lexicon => ImeContext.PrepareLexicon(lexicon, rules));
                var prepared = _imeContexts.ToDictionary(p => p.Key, p => p.Value.PrepareFuzzyRulesChange(rules));
                commit();
                foreach (var pair in prepared)
                {
                    _imeContexts[pair.Key] = pair.Value;
                }
            }
        }
    }

    private static ImeFuzzyRule[] GetRules
        (int mask) => Enum.GetValues<ImeFuzzyRule>().Where(r => (mask & (1 << (int)r)) != 0).ToArray();

    /// <summary>Signals that candidate state should be read again by an in-process observer.</summary>
    public event Action? CandidateStateChanged;

    /// <summary>Reports candidate routing decisions without input text. Subscribers must not block.</summary>
    public event Action<string>? CandidateDiagnostic;

    private static string InputId(ImeProcessKeyRequest request) =>
        $"session={request.EffectiveSessionId} generation={request.Generation} seq={request.SequenceNumber}";

    public void Start()
    {
        try
        {
            if (_inputWorker is null)
            {
                _ipcServer.RegisterInputEvents(input =>
                {
                    CandidateDiagnostic?.Invoke($"input-arrived {InputId(input.Request)} depth={_input.Reader.Count}");
                    if (_input.Writer.TryWrite(token => ProcessInputEventAsync(input, token))) return true;
                    CandidateDiagnostic?.Invoke($"input-queue-rejected {InputId(input.Request)} shutdown={_inputShutdown.IsCancellationRequested}");
                    return false;
                });
                _inputWorker = Task.Run(() => DeliverInputAsync(_inputShutdown.Token));
            }
            _ipcServer.Start();
            lock (_syncRoot)
            {
                _started = true;
                _lastError = null;
            }
        }
        catch (Exception exception)
        {
            lock (_syncRoot)
            {
                _started = false;
                _lastError = exception.Message;
            }

            throw;
        }
    }

    private async Task DeliverInputAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var apply in _input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await apply(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    CandidateDiagnostic?.Invoke($"input-worker-error type={exception.GetType().Name} hr={exception.HResult:X} at={exception.TargetSite?.Name}");
                    System.Diagnostics.Trace.TraceError("[ImeHost][InputWorker] {0}", exception);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Service shutdown ends the input stream.
        }
    }

    private async Task ProcessInputEventAsync(ImeInputEvent input, CancellationToken token)
    {
        var request = input.Request;
        CandidateDiagnostic?.Invoke($"input-dequeued {InputId(request)}");
        lock (_syncRoot)
        {
            if (_retiredTargets.Contains(request.SessionId) || request.Generation < _keyGenerations.GetValueOrDefault(request.SessionId))
            {
                CandidateDiagnostic?.Invoke($"input-stale {InputId(request)} retired={_retiredTargets.Contains(request.SessionId)} current={_keyGenerations.GetValueOrDefault(request.SessionId)}");
                return;
            }
            _replyPipes[request.SessionId] = (input.ReplyPipe, request.Generation);
        }

        if (request.Key.Kind == ImeKeyKind.Space &&
            Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG") is { Length: > 0 } diagnosticPath)
        {
            var delayRequest = diagnosticPath + ".delay-request";
            if (File.Exists(delayRequest))
            {
                File.Move(delayRequest, diagnosticPath + ".delay-started", overwrite: true);
                await Task.Delay(TimeSpan.FromMilliseconds(1500), token).ConfigureAwait(false);
            }
        }

        ImeProcessKeyResponse result;
        try
        {
            result = await ProcessKeyAsync(request).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("[ImeHost][ProcessInput] SessionId={0}; Sequence={1}; Error={2}",
                request.SessionId, request.SequenceNumber, exception);
            ClearFailedComposition(request.SessionId, request.Generation);
            result = new(new(ImeSessionSnapshot.Empty, null, true), request.SessionId, request.Generation, request.SequenceNumber);
        }
        await SendResultAsync(input.ReplyPipe, result, token).ConfigureAwait(false);
    }

    /// <summary>Queues selection from the exact candidate page displayed by the product UI.</summary>
    public void SelectDisplayedCandidate(ImeSessionId id, long revision, int index)
    {
        _input.Writer.TryWrite(token => SelectDisplayedCandidateAsync(id, revision, index, token));
    }

    private async Task SelectDisplayedCandidateAsync(ImeSessionId id, long revision, int index, CancellationToken token)
    {
        (string Pipe, long Generation) destination;
        ImeProcessResult result;
        lock (_syncRoot)
        {
            if (!_replyPipes.TryGetValue(id, out destination) ||
                !_imeContexts.TryGetValue(id, out var context) || !_activeTargets.ContainsValue(id))
            {
                return;
            }
            result = context.SelectDisplayedCandidate(revision, index);
            if (!result.Handled)
            {
                return;
            }
            PublishComposition(id, result);
        }
        await SendResultAsync(destination.Pipe, new(result, id, destination.Generation), token).ConfigureAwait(false);
    }

    private async Task SendResultAsync(string pipe, ImeProcessKeyResponse result, CancellationToken token)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(XiaoXiImeIpcOptions.DefaultRequestTimeout);
            CandidateDiagnostic?.Invoke($"reply-begin session={result.SessionId} generation={result.Generation} seq={result.ProcessedThroughSequence}");
            await _ipcServer.ApplyInputResultAsync(pipe, result, deadline.Token).ConfigureAwait(false);
            CandidateDiagnostic?.Invoke($"reply-end session={result.SessionId} generation={result.Generation} seq={result.ProcessedThroughSequence}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException
            or dotnetCampus.Ipc.Exceptions.IpcPeerConnectionBrokenException)
        {
            CandidateDiagnostic?.Invoke($"reply-failed session={result.SessionId} generation={result.Generation} seq={result.ProcessedThroughSequence} type={exception.GetType().Name} hr={exception.HResult:X}");
            ClearFailedComposition(result.SessionId, result.Generation);
            System.Diagnostics.Trace.TraceError($"[ImeHost][SendResult] SessionId={result.SessionId}; Error={exception}");
        }
    }

    private void ClearFailedComposition(ImeSessionId sessionId, long generation)
    {
        lock (_syncRoot)
        {
            if (_keyGenerations.GetValueOrDefault(sessionId) == generation && _imeContexts.Remove(sessionId))
            {
                _anchors.GetValueOrDefault(sessionId)?.SetComposing(false);
                CandidateDiagnostic?.Invoke($"composition-cleared session={sessionId} generation={generation}");
                CandidateStateChanged?.Invoke();
            }
        }
    }

    private void ObserveAnchor(ImeCandidateAnchor anchor)
    {
        var session = anchor.Target.SessionId;
        if (_anchors.TryGetValue(session, out var existing))
        {
            existing.Observe(anchor);
            return;
        }

        var tracker = new CompositionAnchor(anchor);
        _anchors.Add(session, tracker);
        tracker.SetComposing(_imeContexts.GetValueOrDefault(session)?.Snapshot.IsComposing == true);
    }

    private void PublishComposition(ImeSessionId session, ImeProcessResult result)
    {
        _anchors.GetValueOrDefault(session)?.SetComposing(result.Snapshot.IsComposing);
        CandidateStateChanged?.Invoke();
    }

    /// <summary>Applies an ordered IMM observation without processing a synthetic key or resetting composition.</summary>
    public Task<ImeInputTargetUpdateResponse> UpdateInputTargetAsync(ImeInputTargetUpdate request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            if (string.IsNullOrWhiteSpace(request.OwnerId) || string.IsNullOrWhiteSpace(request.ContextKey)
                                                           || request.SessionId.IsUnspecified ||
                                                           request.SequenceNumber <= 0
                                                           || _retiredTargets.Contains(request.SessionId)
                                                           || (_targetSequences.TryGetValue
                                                                   (request.OwnerId, out var previous) &&
                                                               request.SequenceNumber <= previous))
            {
                CandidateDiagnostic?.Invoke($"target-rejected session={request.SessionId} seq={request.SequenceNumber} retired={_retiredTargets.Contains(request.SessionId)} missingOwner={string.IsNullOrWhiteSpace(request.OwnerId)} missingContext={string.IsNullOrWhiteSpace(request.ContextKey)} previous={_targetSequences.GetValueOrDefault(request.OwnerId ?? string.Empty)}");
                return Task.FromResult(new ImeInputTargetUpdateResponse(false));
            }

            _targetSequences[request.OwnerId] = request.SequenceNumber;
            var key = (request.OwnerId, request.ContextKey);
            if (_targetIdentities.TryGetValue(key, out var old) && old != request.SessionId)
            {
                _retiredTargets.Add(old);
                _keyGenerations.Remove(old);
                _replyPipes.Remove(old);
                _imeContexts.Remove(old);
                _anchors.Remove(old);
                foreach (var target in _activeTargets.Where(pair => pair.Value == old).Select
                             (pair => pair.Key).ToArray())
                {
                    _activeTargets.Remove(target);
                }
            }

            _targetIdentities[key] = request.SessionId;
            var wasActive = request.Anchor is { } observed &&
                _activeTargets.GetValueOrDefault((observed.Target.ProcessId, observed.Target.WindowHandle)) == request.SessionId;
            // A live HIMC can move to another HWND without ending its composition lifetime.
            foreach (var target in _activeTargets.Where(pair => pair.Value == request.SessionId).Select
                         (pair => pair.Key).ToArray())
            {
                _activeTargets.Remove(target);
            }

            if (request.Anchor is { } anchor && anchor.Target.SessionId == request.SessionId)
            {
                ObserveAnchor(anchor);
                if (!request.Active || !wasActive)
                {
                    var composing = _imeContexts.GetValueOrDefault(request.SessionId)?.Snapshot.IsComposing == true;
                    _anchors[request.SessionId].SetComposing(request.Active && composing, restart: true);
                }
                var target = (anchor.Target.ProcessId, anchor.Target.WindowHandle);
                if (request.Active)
                {
                    _activeTargets[target] = request.SessionId;
                    _lastActiveSessionId = request.SessionId;
                }
                else if (_activeTargets.GetValueOrDefault(target) == request.SessionId)
                {
                    _activeTargets.Remove(target);
                }
            }

            CandidateDiagnostic?.Invoke($"target-accepted session={request.SessionId} seq={request.SequenceNumber} active={request.Active} pid={request.Anchor?.Target.ProcessId} hwnd=0x{request.Anchor?.Target.WindowHandle:X} anchorMatches={request.Anchor?.Target.SessionId == request.SessionId}");
            CandidateStateChanged?.Invoke();
            return Task.FromResult(new ImeInputTargetUpdateResponse(true));
        }
    }

    /// <summary>Requests a standalone editor instead of collecting the word in the active composition.</summary>
    public event Action? WordEditorRequested;

    /// <summary>Looks up a whole word first, then suggests a reading for each character of a new word.</summary>
    public Task<string> SuggestWordReadingAsync(string text, CancellationToken token)
    {
        if (_userDictionarySaveCoordinator is null || string.IsNullOrWhiteSpace(text) ||
            text.Length > PhoneticDictionarySourceParser.MaxTextLength)
        {
            return Task.FromResult(string.Empty);
        }

        var dictionary = _userDictionarySaveCoordinator.Dictionary;
        return Task.Run(() =>
        {
            string? Lookup(string value) => dictionary.QueryByText(value, 1).FirstOrDefault()?.Reading;
            if (Lookup(text) is { } reading)
            {
                var canonical = PhoneticDictionarySourceParser.CanonicalizeReading(reading);
                if (PhoneticDictionarySourceParser.IsPinyinReading(canonical)) return canonical;
            }

            var syllables = new List<string>();
            foreach (var rune in text.EnumerateRunes())
            {
                token.ThrowIfCancellationRequested();
                if (Lookup(rune.ToString()) is not { } syllable) return string.Empty;
                syllables.Add(syllable);
            }
            return string.Join(' ', syllables);
        }, token);
    }

    /// <summary>Publishes an edited word only after the personal dictionary has been saved.</summary>
    public Task<bool> SaveWordAsync(string text, string reading)
    {
        if (_userDictionarySaveCoordinator is not ISpecialWordStore store || string.IsNullOrWhiteSpace(text) ||
            text.Length > PhoneticDictionarySourceParser.MaxTextLength || text.Any(char.IsControl) ||
            !PhoneticDictionarySourceParser.IsPinyinReading(reading))
        {
            return Task.FromResult(false);
        }

        lock (_syncRoot)
        {
            var registration = store.RegisterAsync(new(text.Trim(), reading, 1), _inputShutdown.Token);
            _pendingRegistration = registration;
            return registration;
        }
    }

    public Task<ImeProcessKeyResponse> ProcessKeyAsync(ImeProcessKeyRequest request)
    {
        lock (_syncRoot)
        {
            if (!_pendingRegistration.IsCompleted)
            {
                return ProcessAfterRegistrationAsync(_pendingRegistration, request);
            }

            var sessionId = request.EffectiveSessionId;
            var generation = _keyGenerations.GetValueOrDefault(sessionId);
            if (_retiredTargets.Contains(sessionId) || request.Generation < generation)
            {
                CandidateDiagnostic?.Invoke($"key-stale {InputId(request)} retired={_retiredTargets.Contains(sessionId)} current={generation}");
                return Task.FromResult
                (
                    new ImeProcessKeyResponse
                    (
                        new(ImeSessionSnapshot.Empty, null, false),
                        sessionId, request.Generation, request.SequenceNumber
                    )
                );
            }

            if (request.Generation > generation)
            {
                _keyGenerations[sessionId] = request.Generation;
                if (request.ResumeGeneration == 0 || request.ResumeGeneration != generation)
                {
                    _imeContexts.Remove(sessionId);
                    _anchors.GetValueOrDefault(sessionId)?.SetComposing(false);
                }
            }

            if (!_imeContexts.TryGetValue(sessionId, out var imeContext))
            {
                imeContext = _createImeContext();
                _imeContexts.Add(sessionId, imeContext);
            }

            if (request.Anchor is { } anchor && anchor.Target.SessionId == sessionId)
            {
                ObserveAnchor(anchor);
            }
            else if (!_targetIdentities.ContainsValue(sessionId))
            {
                _anchors.Remove(sessionId);
            }

            ImeProcessResult result;
            try
            {
                var before = imeContext.Snapshot.Composition.Reading;
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                CandidateDiagnostic?.Invoke($"engine-begin {InputId(request)} anchor={request.Anchor?.ObservationSequence} cached={_anchors.GetValueOrDefault(sessionId)?.Latest.ObservationSequence}");
                if (_userDictionarySaveCoordinator is null)
                {
                    result = imeContext.ProcessKey(request.Key);
                }
                else
                {
                    var operation = imeContext.ProcessKeyAsync(request.Key, _userDictionarySaveCoordinator, _inputShutdown.Token);
                    if (!operation.IsCompletedSuccessfully)
                    {
                        var pending = AwaitKeyAsync(operation, request, imeContext);
                        _pendingRegistration = pending;
                        return pending;
                    }
                    result = operation.Result;
                }
                if (imeContext.IsCreatingWord && WordEditorRequested is { } openEditor)
                {
                    result = imeContext.ProcessKey(new ImeKey(ImeKeyKind.Escape));
                    openEditor();
                }
                CandidateDiagnostic?.Invoke($"engine-end {InputId(request)} revision={imeContext.CandidateRevision} composing={result.Snapshot.IsComposing} candidates={result.Snapshot.Candidates.Count} handled={result.Handled} committed={result.CommitText is not null} elapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}");
                if (Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG") is not null)
                {
                    Console.WriteLine
                    (
                        $"G02 key session={sessionId} key={request.Key} before={before} handled={result.Handled} commit={result.CommitText} after={result.Snapshot.Composition.Reading} elapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3}"
                    );
                }
            }
            catch (Exception error)
            {
                CandidateDiagnostic?.Invoke($"engine-error {InputId(request)} type={error.GetType().Name} hr={error.HResult:X} at={error.TargetSite?.Name}");
                if (Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG") is not null)
                {
                    Console.Error.WriteLine($"G02 key session={sessionId} key={request.Key} error={error}");
                }

                throw;
            }

            if (!_targetIdentities.ContainsValue(sessionId))
            {
                _lastActiveSessionId = sessionId;
            }

            PublishComposition(sessionId, result);
            return Task.FromResult
            (
                new ImeProcessKeyResponse
                (
                    result,
                    sessionId,
                    request.Generation,
                    request.SequenceNumber
                )
            );
        }
    }

    private async Task<ImeProcessKeyResponse> ProcessAfterRegistrationAsync(Task pending, ImeProcessKeyRequest request)
    {
        await pending.ConfigureAwait(false);
        return await ProcessKeyAsync(request).ConfigureAwait(false);
    }

    private async Task<ImeProcessKeyResponse> AwaitKeyAsync(ValueTask<ImeProcessResult> operation,
        ImeProcessKeyRequest request, ImeContext context)
    {
        var result = await operation.ConfigureAwait(false);
        var session = request.EffectiveSessionId;
        lock (_syncRoot)
        {
            if (_imeContexts.GetValueOrDefault(session) != context || _keyGenerations.GetValueOrDefault(session) != request.Generation)
            {
                result = new(ImeSessionSnapshot.Empty, null, false);
            }
            else
            {
                PublishComposition(session, result);
            }
            return new(result, session, request.Generation, request.SequenceNumber);
        }
    }

    public Task<ImeProcessResult> ProcessKeyAsync(ImeKey key) =>
        ProcessKeyAsync(key, ImeSessionId.Default);

    public async Task<ImeProcessResult> ProcessKeyAsync(ImeKey key, ImeSessionId sessionId)
    {
        var response = await ProcessKeyAsync(new ImeProcessKeyRequest(key, sessionId)).ConfigureAwait(false);
        return response.Result;
    }

    public Task<ImeSessionSnapshot> GetSnapshotAsync() => GetSnapshotAsync(new ImeSnapshotRequest());

    public Task<ImeSessionSnapshot> GetSnapshotAsync(ImeSessionId sessionId) =>
        GetSnapshotAsync(new ImeSnapshotRequest(sessionId));

    public Task<ImeSessionSnapshot> GetSnapshotAsync(ImeSnapshotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            return Task.FromResult(GetOrCreateContext(ResolveSessionId(request.SessionId)).Snapshot);
        }
    }

    public Task<ImeUiState> GetUiStateAsync() => GetUiStateAsync(new ImeUiStateRequest());

    public Task<ImeUiState> GetUiStateAsync(ImeSessionId sessionId) =>
        GetUiStateAsync(new ImeUiStateRequest(sessionId));

    public Task<ImeUiState> GetUiStateAsync(ImeUiStateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            var sessionId = ResolveSessionId(request.SessionId);
            if (request.SessionId.IsUnspecified && request.FocusWindowHandle is { } focusWindow)
            {
                var matches = _anchors.Where
                (pair => pair.Value.Latest.Target.WindowHandle == focusWindow
                         && pair.Value.Latest.Target.ProcessId == request.FocusProcessId
                ).Select(pair => pair.Key).ToArray();
                if (request.FocusProcessId is { } pid && _activeTargets.TryGetValue((pid, focusWindow), out var active))
                {
                    sessionId = active;
                }
                else if (matches.Length == 1 && !_targetIdentities.ContainsValue(matches[0]))
                {
                    sessionId = matches[0];
                }
                else
                {
                    var reason = focusWindow == 0 ? "no-focus" : matches.Length switch
                    {
                        0 => "no-anchor",
                        1 => "inactive-target",
                        _ => "ambiguous-anchors"
                    };
                    CandidateDiagnostic?.Invoke($"route-empty reason={reason} pid={request.FocusProcessId} hwnd=0x{focusWindow:X} matches={matches.Length} last={_lastActiveSessionId}");
                    return Task.FromResult(ImeUiState.FromSnapshot(ImeSessionSnapshot.Empty));
                }
            }

            var anchor = _anchors.GetValueOrDefault(sessionId)?.Displayed;
            CandidateDiagnostic?.Invoke($"route-selected session={sessionId} pid={request.FocusProcessId} hwnd=0x{request.FocusWindowHandle:X} active={_activeTargets.ContainsValue(sessionId)} existing={_imeContexts.ContainsKey(sessionId)} observation={anchor?.ObservationSequence}");
            return Task.FromResult
            (
                ImeUiState.FromSnapshot
                    (
                        GetOrCreateContext(sessionId).Snapshot,
                        CreateDictionaryDiagnosticText(),
                        isHostUnavailable: false,
                        isUsingFallbackDictionary: _isUsingFallbackDictionary
                    ) with
                    {
                        SessionId = sessionId,
                        CandidateRevision = GetOrCreateContext(sessionId).CandidateRevision,
                        Anchor = anchor,
                    }
            );
        }
    }

    public Task<ImeResetSessionResponse> ResetSessionAsync(ImeSessionId sessionId) =>
        ResetSessionAsync(new ImeResetSessionRequest(sessionId));

    public Task<ImeResetSessionResponse> ResetAllSessionsAsync() =>
        ResetSessionAsync(new ImeResetSessionRequest(ResetAll: true));

    public Task<ImeResetSessionResponse> ResetSessionAsync(ImeResetSessionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            if (request.ResetAll)
            {
                _imeContexts.Clear();
                _replyPipes.Clear();
                _anchors.Clear();
                _activeTargets.Clear();
                _lastActiveSessionId = ImeSessionId.Default;
                CandidateStateChanged?.Invoke();
                return Task.FromResult(new ImeResetSessionResponse(ImeSessionId.Unspecified, true));
            }

            var sessionId = ResolveSessionId(request.SessionId);
            _replyPipes.Remove(sessionId);
            _anchors.Remove(sessionId);
            foreach (var target in _activeTargets.Where(pair => pair.Value == sessionId).Select
                         (pair => pair.Key).ToArray())
            {
                _activeTargets.Remove(target);
            }

            var removed = _imeContexts.Remove(sessionId);
            if (removed && _lastActiveSessionId == sessionId)
            {
                _lastActiveSessionId = ImeSessionId.Default;
            }

            CandidateStateChanged?.Invoke();
            return Task.FromResult
                (new ImeResetSessionResponse(sessionId, removed || !_imeContexts.ContainsKey(sessionId)));
        }
    }

    public Task<ImeProcessResult> SetCompositionAsync(string composition) =>
        SetCompositionAsync(composition, ImeSessionId.Default);

    public async Task<ImeProcessResult> SetCompositionAsync(string composition, ImeSessionId sessionId)
    {
        var response = await SetCompositionAsync(new ImeSetCompositionRequest(composition, sessionId)).ConfigureAwait
            (false);
        return response.Result;
    }

    public Task<ImeSetCompositionResponse> SetCompositionAsync(ImeSetCompositionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            var sessionId = request.EffectiveSessionId;
            if (_retiredTargets.Contains(sessionId))
            {
                return Task.FromResult
                    (new ImeSetCompositionResponse(new(ImeSessionSnapshot.Empty, null, false), sessionId));
            }

            var result = GetOrCreateContext(sessionId).SetComposition(request.Composition ?? string.Empty);
            _lastActiveSessionId = sessionId;
            PublishComposition(sessionId, result);
            return Task.FromResult(new ImeSetCompositionResponse(result, sessionId));
        }
    }

    public Task<ImeCandidate[]> QueryConversionListAsync(string source) =>
        QueryConversionListAsync(source, ImeSessionId.Default);

    public Task<ImeCandidate[]> QueryConversionListAsync(string source, ImeSessionId sessionId) =>
        QueryConversionListAsync(source, sessionId, ImeConversionListKind.Conversion);

    public async Task<ImeCandidate[]> QueryConversionListAsync
    (
        string source,
        ImeSessionId sessionId,
        ImeConversionListKind kind
    )
    {
        var response = await QueryConversionListAsync
            (new ImeConversionListRequest(source, SessionId: sessionId, Kind: kind)).ConfigureAwait(false);
        return response.Candidates;
    }

    public Task<ImeCandidate[]> QueryReverseConversionListAsync(string source) =>
        QueryConversionListAsync(source, ImeSessionId.Default, ImeConversionListKind.ReverseConversion);

    public Task<ImeConversionListResponse> QueryConversionListAsync(ImeConversionListRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            var sessionId = ResolveSessionId(request.SessionId);
            var context = GetOrCreateContext(sessionId);
            var source = request.Source ?? string.Empty;
            var candidates = (request.Kind == ImeConversionListKind.ReverseConversion
                    ? context.QueryReverseConversionList(source, request.MaxCount)
                    : context.QueryConversionList(source, request.MaxCount))
                .ToArray();
            return Task.FromResult(new ImeConversionListResponse(candidates, sessionId));
        }
    }

    public Task<ImeRegisterWordResponse> RegisterWordAsync(ImeRegisterWordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            var sessionId = ResolveSessionId(request.SessionId);
            var context = GetOrCreateContext(sessionId);
            var succeeded = request.Action switch
            {
                ImeRegisterWordAction.Register => context.RegisterWord
                    (request.Reading ?? string.Empty, request.Text ?? string.Empty),
                ImeRegisterWordAction.Unregister => context.UnregisterWord
                    (request.Reading ?? string.Empty, request.Text ?? string.Empty),
                ImeRegisterWordAction.Enumerate => true,
                _ => false,
            };
            if (request.Action is ImeRegisterWordAction.Register or ImeRegisterWordAction.Unregister
                && succeeded)
            {
                _userDictionarySaveCoordinator?.RequestSave();
            }

            var entries = request.Action == ImeRegisterWordAction.Enumerate
                ? context.EnumerateRegisterWords(request.Reading, request.Text)
                    .Select(entry => new ImeRegisterWordEntry(entry.Reading, entry.Text))
                    .ToArray()
                : [];
            return Task.FromResult(new ImeRegisterWordResponse(succeeded, entries, sessionId));
        }
    }

    public Task<ImeHostStatus> GetHostStatusAsync()
    {
        lock (_syncRoot)
        {
            return Task.FromResult
            (
                new ImeHostStatus
                (
                    _started,
                    _lastError,
                    _dictionaryPackagePath,
                    _isUsingFallbackDictionary,
                    _userDictionaryPath,
                    _userDictionarySaveError ?? _userDictionaryLoadError,
                    _isolatedUserDictionaryPath,
                    ImeAboutState.SeWzc,
                    _dictionaryLoadError,
                    _dictionaryInputScheme
                )
            );
        }
    }

    private string? CreateDictionaryDiagnosticText()
    {
        var parts = new List<string>();
        if (_isUsingFallbackDictionary)
        {
            parts.Add
            (
                string.IsNullOrWhiteSpace(_dictionaryLoadError)
                    ? "Using the minimal fallback dictionary."
                    : $"Using the minimal fallback dictionary: {_dictionaryLoadError}"
            );
        }

        var userDictionaryError = _userDictionarySaveError ?? _userDictionaryLoadError;
        if (!string.IsNullOrWhiteSpace(userDictionaryError))
        {
            parts.Add($"User dictionary error: {userDictionaryError}");
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            _started = false;
        }

        _input.Writer.TryComplete();
        _input.Writer.TryComplete();
        _inputShutdown.Cancel();
        _inputWorker?.GetAwaiter().GetResult();
        _inputShutdown.Dispose();
        _userDictionarySaveCoordinator?.Dispose();
        _ipcServer.Dispose();
        _productSettings?.Dispose();
    }

    private ImeSessionId ResolveSessionId(ImeSessionId sessionId)
    {
        return sessionId.IsUnspecified ? _lastActiveSessionId : sessionId.Effective;
    }

    private ImeContext GetOrCreateContext(ImeSessionId sessionId)
    {
        sessionId = sessionId.Effective;
        if (_imeContexts.TryGetValue(sessionId, out var imeContext))
        {
            return imeContext;
        }

        var diagnostic = Environment.GetEnvironmentVariable("XIAOXIIME_VERIFY_ANCHOR") == "1";
        var started = System.Diagnostics.Stopwatch.StartNew();
        if (diagnostic)
        {
            Console.WriteLine($"G02 context-create begin session={sessionId} pid={Environment.ProcessId}");
        }

        imeContext = _createImeContext();
        if (diagnostic)
        {
            Console.WriteLine
                ($"G02 context-create end session={sessionId} elapsedMs={started.Elapsed.TotalMilliseconds:F1}");
        }

        _imeContexts.Add(sessionId, imeContext);
        return imeContext;
    }

    private static RuntimeDictionary LoadRuntimeDictionary
    (
        string? dictionaryPackagePath,
        string? userDictionaryPath,
        string? inputScheme,
        string? hostBaseDirectory
    )
    {
        var requestedScheme = DictionaryPackageLocations.ResolveInputScheme(inputScheme);
        var packagePath = DictionaryPackageLocations.ResolvePackageDirectory
        (
            dictionaryPackagePath,
            hostBaseDirectory
        );
        var resolvedUserDictionaryPath = Path.GetFullPath
            (userDictionaryPath ?? UserDictionaryLocations.GetDefaultFilePath());
        var userDictionaryLoad = UserDictionaryStore.Load(resolvedUserDictionaryPath);

        try
        {
            var dictionary = DictionaryPackageLoader.Load(packagePath, requestedScheme);
            return new RuntimeDictionary
            (
                dictionary,
                packagePath,
                dictionary.InputScheme,
                null,
                IsFallback: false,
                resolvedUserDictionaryPath,
                userDictionaryLoad
            );
        }
        catch (DictionaryPackageException exception)
        {
            return new RuntimeDictionary
            (
                InMemoryImeDictionary.CreateMinimalFallback(),
                packagePath,
                requestedScheme,
                exception.Message,
                IsFallback: true,
                resolvedUserDictionaryPath,
                userDictionaryLoad
            );
        }
    }

    private static Func<ImeContext> CreateSingleContextFactory(ImeContext imeContext)
    {
        ArgumentNullException.ThrowIfNull(imeContext);
        var used = false;
        return () =>
        {
            if (used)
            {
                return new ImeContext(InMemoryImeDictionary.CreateMinimalFallback());
            }

            used = true;
            return imeContext;
        };
    }

    private sealed record RuntimeDictionary
    (
        IImeDictionary Dictionary,
        string PackagePath,
        string? InputScheme,
        string? LoadError,
        bool IsFallback,
        string UserDictionaryPath,
        UserDictionaryLoadResult UserDictionaryLoad
    );
}