using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeInterop;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeModule;

public static unsafe class ImeExports
{
    private static ImeCompositionContextWriter s_compositionContextWriter = new(ImmContextAccessor.Instance);
    private static RegisterWordEnumProc? s_registerWordEnumProcForTesting;
    [ThreadStatic] private static ShiftTapGesture t_shiftTap;

    internal unsafe delegate int RegisterWordEnumProc(char* reading, uint style, char* value, void* data);

    internal static void SetRegisterWordEnumProcForTesting(RegisterWordEnumProc? callback)
    {
        s_registerWordEnumProcForTesting = callback;
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeInquire", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeInquire(ImeInquireInfo* inquireInfo, char* className, uint systemInfoFlags)
    {
        try
        {
            ImeKeystrokeDiagnostics.RecordImeInquire();
            return ImeUiWindowClass.EnsureRegistered()
                ? ImeInquireManaged(inquireInfo, className, systemInfoFlags)
                : 0;
        }
        catch (Exception error)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeInquire), error);
            return 0;
        }
    }

    internal static int ImeInquireManaged(ImeInquireInfo* inquireInfo, char* className, uint systemInfoFlags)
    {
        try
        {
            if (inquireInfo is null)
            {
                return 0;
            }

            *inquireInfo = ImeExportsContract.CreateDefaultInquireInfo();
            if (className is not null)
            {
                CopyNullTerminated
                    (ImeExportsContract.ImeUiClassName, className, ImeExportsContract.ImeUiClassBufferLength);
            }

            return 1;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeInquire), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeConfigure", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeConfigure(nint keyboardLayout, nint window, uint mode, void* data)
    {
        return ImeConfigureManaged(keyboardLayout, window, mode, data);
    }

    internal static int ImeConfigureManaged(nint keyboardLayout, nint window, uint mode, void* data)
    {
        try
        {
            if (mode != ImeConstants.ImeConfigRegisterWord || data is null)
            {
                return 0;
            }

            var registerWord = (RegisterWord*)data;
            return MutateRegisterWord
            (
                ImeRegisterWordAction.Register,
                registerWord->Reading,
                ImeConstants.ImeRegWordStyleUserFirst,
                registerWord->Word
            )
                ? 1
                : 0;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeConfigure), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeConversionList", CallConvs = [typeof(CallConvStdcall)])]
    public static uint ImeConversionList
        (nint inputContext, char* source, void* destination, uint bufferLength, uint flag)
    {
        return ImeConversionListManaged(inputContext, source, destination, bufferLength, flag);
    }

    internal static uint ImeConversionListManaged
        (nint inputContext, char* source, void* destination, uint bufferLength, uint flag)
    {
        try
        {
            if (flag is not (ImeConstants.GclConversion or ImeConstants.GclReverseConversion
                or ImeConstants.GclReverseLength))
            {
                return 0;
            }

            var sourceText = ReadNullTerminated(source);
            if (string.IsNullOrEmpty(sourceText))
            {
                return 0;
            }

            var reverse = flag is ImeConstants.GclReverseConversion or ImeConstants.GclReverseLength;
            var candidates = reverse
                ? ImeModuleRuntime.QueryReverseConversionList(sourceText, new HImc(inputContext))
                : ImeModuleRuntime.QueryConversionList(sourceText, new HImc(inputContext));
            if (candidates.Length == 0)
            {
                return 0;
            }

            var requiredSize = ImeCompositionContextWriter.GetRequiredConversionListSize(candidates, reverse);
            if (flag == ImeConstants.GclReverseLength || destination is null || bufferLength < requiredSize)
            {
                return requiredSize;
            }

            return s_compositionContextWriter.TryWriteConversionList(destination, bufferLength, candidates, reverse)
                ? requiredSize
                : 0;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeConversionList), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeDestroy", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeDestroy(uint reserved) => ImeDestroyManaged(reserved);

    internal static int ImeDestroyManaged(uint reserved)
    {
        try
        {
            ImeModuleRuntime.ResetAllSessions();
            return 1;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeDestroy), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeEscape", CallConvs = [typeof(CallConvStdcall)])]
    public static nint ImeEscape(nint inputContext, uint escape, void* data)
    {
        return ImeEscapeManaged(inputContext, escape, data);
    }

    internal static nint ImeEscapeManaged(nint inputContext, uint escape, void* data)
    {
        try
        {
            return escape switch
            {
                ImeConstants.ImeEscQuerySupport => QueryEscapeSupport(data),
                ImeConstants.ImeEscImeName => WriteImeName(data),
                _ => 0,
            };
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeEscape), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeProcessKey", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeProcessKey(nint inputContext, uint virtualKey, nint keyData, byte* keyState)
    {
        return ImeProcessKeyManaged(inputContext, virtualKey, keyData, keyState) ? 1 : 0;
    }

    internal static bool ImeProcessKeyManaged(nint inputContext, uint virtualKey, nint keyData, byte* keyState)
    {
        var normalizedVirtualKey = (ushort)virtualKey;
        const uint keyTransitionState = 0x80000000;
        var traceDigit = normalizedVirtualKey is >= 0x30 and <= 0x39 or >= 0x60 and <= 0x69;
        var classification = "unclassified";
        try
        {
            var modifiers = GetModifiers(keyState);
            var isKeyUp = (unchecked((uint)keyData) & keyTransitionState) != 0;
            var isRepeat = (unchecked((uint)keyData) & 0x40000000) != 0;
            var capsLock = IsCapsLockOn(keyState);
            if (t_shiftTap.Observe(inputContext, normalizedVirtualKey, isKeyUp, isRepeat, modifiers, capsLock) &&
                ImeInputIdentity.UsesNativeContext)
            {
                ToggleInputMode(new HImc(inputContext));
            }

            if (capsLock)
            {
                if (!isKeyUp) ImeLifecycleDiagnostics.RecordFocusEvent("key-route", $"himc=0x{inputContext:X} reason=caps-lock handled=False");
                return false;
            }

            if (isKeyUp)
            {
                if (traceDigit)
                {
                    ImeLifecycleDiagnostics.RecordDigitRoute(new HImc(inputContext), classification, false, new("key-up"));
                }
                ImeKeystrokeDiagnostics.RecordImeProcessKey(normalizedVirtualKey, false);
                return false;
            }

            var key = ImeKeyTranslator.TranslateNative
            (
                normalizedVirtualKey,
                (uint)((unchecked((ulong)keyData) >> 16) & 0xFF), keyState, modifiers
            );
            var himc = new HImc(inputContext);
            if (traceDigit)
            {
                classification = key.Kind == ImeKeyKind.Character
                    ? char.IsAsciiDigit(key.Character) ? "digit-character" : "other-character"
                    : key.Kind.ToString();
            }
            var handled = ImeModuleRuntime.ShouldProcessTranslatedKey(key, himc, out var route);
            if (traceDigit)
            {
                ImeLifecycleDiagnostics.RecordDigitRoute(himc, classification, handled, route);
            }
            else
            {
                ImeLifecycleDiagnostics.RecordFocusEvent("key-route", $"himc=0x{inputContext:X} session={route.Session} reason={route.Reason} composing={route.LocalComposing} pending={route.Pending} handled={handled}");
            }
            ImeKeystrokeDiagnostics.RecordImeProcessKey(normalizedVirtualKey, handled);
            if (normalizedVirtualKey == 0x20)
            {
                ImeLifecycleDiagnostics.Record("ImeProcessKey.Space", inputContext, handled ? 1 : 0, "decision");
            }

            return handled;
        }
        catch (Exception exception)
        {
            if (traceDigit)
            {
                ImeLifecycleDiagnostics.RecordDigitRoute(new HImc(inputContext), classification, false, new("boundary-failure"));
            }
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeProcessKey), exception);
            ImeKeystrokeDiagnostics.RecordImeProcessKey
                (normalizedVirtualKey, false, unchecked((uint)exception.HResult));
            return false;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeRegisterWord", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeRegisterWord(char* reading, uint style, char* value)
    {
        return ImeRegisterWordManaged(reading, style, value);
    }

    internal static int ImeRegisterWordManaged(char* reading, uint style, char* value)
    {
        return MutateRegisterWord(ImeRegisterWordAction.Register, reading, style, value) ? 1 : 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeUnregisterWord", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeUnregisterWord(char* reading, uint style, char* value)
    {
        return ImeUnregisterWordManaged(reading, style, value);
    }

    internal static int ImeUnregisterWordManaged(char* reading, uint style, char* value)
    {
        return MutateRegisterWord(ImeRegisterWordAction.Unregister, reading, style, value) ? 1 : 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeGetRegisterWordStyle", CallConvs = [typeof(CallConvStdcall)])]
    public static uint ImeGetRegisterWordStyle(uint itemCount, void* styleBuffer)
    {
        return ImeGetRegisterWordStyleManaged(itemCount, styleBuffer);
    }

    internal static uint ImeGetRegisterWordStyleManaged(uint itemCount, void* styleBuffer)
    {
        try
        {
            if (itemCount == 0 || styleBuffer is null)
            {
                return 1;
            }

            var style = (StyleBuf*)styleBuffer;
            style->Style = ImeConstants.ImeRegWordStyleUserFirst;
            CopyNullTerminated
            (
                ImeExportsContract.UserWordStyleDescription, style->Description,
                ImeConstants.StyleDescriptionBufferLength
            );
            return 1;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeGetRegisterWordStyle), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeEnumRegisterWord", CallConvs = [typeof(CallConvStdcall)])]
    public static uint ImeEnumRegisterWord(nint enumProc, char* reading, uint style, char* value, void* data)
    {
        return ImeEnumRegisterWordManaged(enumProc, reading, style, value, data);
    }

    internal static uint ImeEnumRegisterWordManaged(nint enumProc, char* reading, uint style, char* value, void* data)
    {
        try
        {
            var managedCallback = s_registerWordEnumProcForTesting;
            if (enumProc == 0 && managedCallback is null)
            {
                return 0;
            }

            if (style != 0 && style != ImeConstants.ImeRegWordStyleUserFirst)
            {
                return 0;
            }

            var response = ImeModuleRuntime.RegisterWord
            (
                new ImeRegisterWordRequest
                (
                    ImeRegisterWordAction.Enumerate,
                    ReadNullTerminated(reading) ?? string.Empty,
                    ReadNullTerminated(value) ?? string.Empty
                )
            );
            var nativeCallback = enumProc == 0
                ? null
                : (delegate* unmanaged[Stdcall]<char*, uint, char*, void*, int>)enumProc;
            uint count = 0;
            foreach (var entry in response.Entries)
            {
                fixed (char* readingPointer = entry.Reading)
                fixed (char* textPointer = entry.Text)
                {
                    var continued = managedCallback is not null
                        ? managedCallback(readingPointer, ImeConstants.ImeRegWordStyleUserFirst, textPointer, data)
                        : nativeCallback(readingPointer, ImeConstants.ImeRegWordStyleUserFirst, textPointer, data);
                    if (continued == 0)
                    {
                        break;
                    }
                }

                count++;
            }

            return count;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeEnumRegisterWord), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeSelect", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeSelect(nint inputContext, int select)
    {
        return ImeSelectManaged(inputContext, select);
    }

    internal static int ImeSelectManaged(nint inputContext, int select)
    {
        try
        {
            ImeKeystrokeDiagnostics.RecordImeSelect();
            ImeLifecycleDiagnostics.Record("ImeSelect", inputContext, select, "before");
            if (select != 0)
            {
                ImeModuleRuntime.ActivateSelectedContext(new HImc(inputContext));
            }

            if (select == 0)
            {
                ImeModuleRuntime.SetActiveContext(new HImc(inputContext), false);
                AsyncImmInput.Invalidate(ImeInputIdentity.Resolve(new HImc(inputContext)));
                ApplyControlKey(ImeConstants.VkEscape, inputContext);
                ImeModuleRuntime.ResetSession(new HImc(inputContext));
            }

            return 1;
        }
        catch (Exception error)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeSelect), error);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeSetActiveContext", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeSetActiveContext(nint inputContext, int active)
    {
        return ImeSetActiveContextManaged(inputContext, active);
    }

    internal static int ImeSetActiveContextManaged(nint inputContext, int active)
    {
        try
        {
            ImeLifecycleDiagnostics.RecordFocusEvent("ime-set-active-context", $"himc=0x{inputContext:X} active={active != 0}");
            ImeKeystrokeDiagnostics.RecordImeSetActiveContext();
            ImeLifecycleDiagnostics.Record("ImeSetActiveContext", inputContext, active, "before");
            t_shiftTap.Reset();
            ImeModuleRuntime.SetActiveContext(new HImc(inputContext), active != 0);
            // Activation changes focus ownership, not the lifetime of this HIMC's composition.
            // Explicit cancellation, deselection and destruction perform their own cleanup.
            ImeLifecycleDiagnostics.Record("ImeSetActiveContext", inputContext, active, "after");
            return 1;
        }
        catch (Exception error)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeSetActiveContext), error);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeSetCompositionString", CallConvs = [typeof(CallConvStdcall)])]
    public static int ImeSetCompositionString
        (nint inputContext, uint index, void* composition, uint compositionLength, void* reading, uint readingLength)
    {
        return ImeSetCompositionStringManaged
            (inputContext, index, composition, compositionLength, reading, readingLength);
    }

    internal static int ImeSetCompositionStringManaged
        (nint inputContext, uint index, void* composition, uint compositionLength, void* reading, uint readingLength)
    {
        try
        {
            if (index != ImeConstants.ScsSetStr)
            {
                return 0;
            }

            var compositionText = ReadWideString(composition, compositionLength);
            if (compositionText is null)
            {
                compositionText = ReadWideString(reading, readingLength);
            }

            if (compositionText is null)
            {
                return 0;
            }

            var himc = new HImc(inputContext);
            var result = ImeModuleRuntime.ConvertComposition(compositionText, himc);
            if (!result.Handled)
            {
                return 0;
            }

            s_compositionContextWriter.TryWrite(himc, result);
            return 1;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeSetCompositionString), exception);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeToAsciiEx", CallConvs = [typeof(CallConvStdcall)])]
    public static uint ImeToAsciiEx
        (uint virtualKey, uint scanCode, byte* keyState, nint transKey, uint state, nint inputContext)
    {
        return ImeToAsciiExManaged(virtualKey, scanCode, keyState, transKey, state, inputContext);
    }

    internal static uint ImeToAsciiExManaged
        (uint virtualKey, uint scanCode, byte* keyState, nint transKey, uint state, nint inputContext)
    {
        var normalizedVirtualKey = (ushort)virtualKey;
        uint stage = 1;
        try
        {
            if (normalizedVirtualKey == 0x20)
            {
                ImeLifecycleDiagnostics.Record("ImeToAsciiEx.Space", inputContext, 0, "entry");
            }

            if (IsCapsLockOn(keyState))
            {
                return 0;
            }

            var key = ImeKeyTranslator.TranslateNative
                (normalizedVirtualKey, scanCode, keyState, GetModifiers(keyState));
            stage = 2;
            var context = new HImc(inputContext);
            if (context.Value != 0 && ImeInputIdentity.UsesNativeContext)
            {
                var queued = key.Kind != ImeKeyKind.Other && AsyncImmInput.Enqueue(context, key);
                ImeKeystrokeDiagnostics.RecordImeToAsciiEx(normalizedVirtualKey, queued, false, 0, 0, stage: stage);
                return 0;
            }

            var wasComposing = ImeModuleRuntime.IsComposing(context);
            var processResult = key.Kind is ImeKeyKind.Other
                ? new ImeProcessResult(ImeSessionSnapshot.Empty, CommitText: null, Handled: false)
                : ImeModuleRuntime.ProcessTranslatedKey(key, new HImc(inputContext));
            var result = ImeToAsciiResult.FromProcessResult(processResult);
            if (wasComposing && !result.Handled && key.Kind != ImeKeyKind.Other && ImeModuleRuntime.LastBridgeError is not null)
            {
                result = result with { Handled = true };
            }

            if (normalizedVirtualKey == 0x20)
            {
                ImeLifecycleDiagnostics.Record
                    ("ImeToAsciiEx.Space", inputContext, result.Handled ? 1 : 0, "after-host");
            }

            stage = 3;
            var compositionWriteSucceeded = s_compositionContextWriter.TryWrite(new HImc(inputContext), result);
            stage = 4;
            var messages = ImeTransMsgBuilder.BuildMessages(result, wasComposing);
            stage = 5;
            var capacity = transKey == 0 ? 0 : ((TransMsgList*)transKey)->Count;
            var written = ImeTransMsgWriter.Write(transKey, messages);
            var returnValue = written != 0 ? written : result.Handled ? 1u : 0u;
            if (normalizedVirtualKey == 0x20)
            {
                ImeLifecycleDiagnostics.Record
                (
                    "ImeToAsciiEx.Space", inputContext, compositionWriteSucceeded ? 1 : 0,
                    $"return handled={result.Handled} commitLength={result.CommitText?.Length ?? 0} capacity={capacity} messages={messages.Length} written={written} return={returnValue}"
                );
            }

            ImeKeystrokeDiagnostics.RecordImeToAsciiEx
                (normalizedVirtualKey, result.Handled, compositionWriteSucceeded, written, returnValue, stage: stage);
            return returnValue;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(ImeToAsciiEx), exception);
            ImeKeystrokeDiagnostics.RecordImeToAsciiEx
                (normalizedVirtualKey, false, false, 0, 0, unchecked((uint)exception.HResult), stage);
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "NotifyIME", CallConvs = [typeof(CallConvStdcall)])]
    public static int NotifyIme(nint inputContext, uint action, uint index, uint value)
    {
        return NotifyImeManaged(inputContext, action, index, value);
    }

    internal static int NotifyImeManaged(nint inputContext, uint action, uint index, uint value)
    {
        try
        {
            if (action is ImeConstants.NiCompositionStr or 0x0003)
            {
                ImeLifecycleDiagnostics.RecordFocusEvent("notify-ime", $"himc=0x{inputContext:X} action=0x{action:X} index=0x{index:X}");
            }
            ImeKeystrokeDiagnostics.RecordNotifyIme();
            return action switch
            {
                ImeConstants.NiSelectCandidateStr when index == 0 => ApplyTranslatedKey
                (
                    ImeKey.SelectCandidate(unchecked((int)value)),
                    inputContext
                ).Handled
                    ? 1
                    : 0,
                ImeConstants.NiCompositionStr => ApplyCompositionNotify(index, inputContext),
                0x0003 => RefreshInputTarget(inputContext),
                _ => 0,
            };
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(NotifyIme), exception);
            return 0;
        }
    }

    public static ImeInquireInfo CreateInquireInfoForTesting()
    {
        return ImeExportsContract.CreateDefaultInquireInfo();
    }

    internal static void SetCompositionContextWriterForTesting(ImeCompositionContextWriter? writer)
    {
        s_compositionContextWriter = writer ?? new ImeCompositionContextWriter(ImmContextAccessor.Instance);
        ImeInputIdentity.ContextAccessor = s_compositionContextWriter.ContextAccessor;
        ImeModuleRuntime.SetCompositionContextReaderForTesting(writer is null ? null : new(writer.ContextAccessor));
    }

    private static int RefreshInputTarget(nint inputContext)
    {
        // NI_CONTEXTUPDATED reports position/open-state changes, not a new context lifetime.
        ImeModuleRuntime.RefreshInputTarget(new HImc(inputContext));
        return 1;
    }

    private static int ApplyCompositionNotify(uint value, nint inputContext)
    {
        var virtualKey = value switch
        {
            ImeConstants.CpsCancel => ImeConstants.VkEscape,
            ImeConstants.CpsComplete => ImeConstants.VkSpace,
            ImeConstants.CpsRevert => ImeConstants.VkReturn,
            _ => (ushort)0,
        };
        var handled = virtualKey != 0 && ApplyControlKey(virtualKey, inputContext).Handled;
        ImeLifecycleDiagnostics.RecordFocusEvent("composition-notify-result", $"himc=0x{inputContext:X} index=0x{value:X} handled={handled}");
        return handled ? 1 : 0;
    }

    private static ImeToAsciiResult ApplyControlKey
        (ushort virtualKey, nint inputContext, [CallerMemberName] string source = "")
    {
        ImeLifecycleDiagnostics.Record(source, inputContext, virtualKey, "control-key");
        return ApplyTranslatedKey(ImeKeyTranslator.Translate(virtualKey), inputContext);
    }

    private static ImeToAsciiResult ApplyTranslatedKey(ImeKey key, nint inputContext)
    {
        var himc = new HImc(inputContext);
        var result = ImeToAsciiResult.FromProcessResult(ImeModuleRuntime.ProcessTranslatedKey(key, himc));
        s_compositionContextWriter.TryWrite(himc, result);
        return result;
    }

    internal static bool ApplyAsyncInputResult(HImc himc, ImeSessionId sessionId, ImeProcessKeyResponse response)
    {
        var input = response.Result;
        var wasComposing = ImeModuleRuntime.IsComposing(himc);
        var result = ImeToAsciiResult.FromProcessResult(input);
        ImeModuleRuntime.RecordAsyncResult(sessionId, input);
        if (result.Handled && !s_compositionContextWriter.TryWriteAndGenerate(himc, result, wasComposing))
        {
            AsyncImmInput.Invalidate(sessionId);
            ImeLifecycleDiagnostics.RecordFailure("AsyncImmInput.Write");
            return false;
        }
        return true;
    }

    private static nint QueryEscapeSupport(void* data)
    {
        if (data is null)
        {
            return 0;
        }

        var requestedEscape = *(uint*)data;
        return requestedEscape is ImeConstants.ImeEscQuerySupport or ImeConstants.ImeEscImeName
            ? 1
            : 0;
    }

    private static nint WriteImeName(void* data)
    {
        if (data is null)
        {
            return 0;
        }

        CopyNullTerminated(ImeExportsContract.ImeDisplayName, (char*)data, ImeConstants.ImeNameBufferLength);
        return 1;
    }

    private static bool MutateRegisterWord(ImeRegisterWordAction action, char* reading, uint style, char* value)
    {
        try
        {
            if (style != 0 && style != ImeConstants.ImeRegWordStyleUserFirst)
            {
                return false;
            }

            var readingText = ReadNullTerminated(reading);
            var valueText = ReadNullTerminated(value);
            if (string.IsNullOrEmpty(readingText) || string.IsNullOrEmpty(valueText))
            {
                return false;
            }

            return ImeModuleRuntime.RegisterWord(new ImeRegisterWordRequest(action, readingText, valueText)).Succeeded;
        }
        catch (Exception exception)
        {
            ImeLifecycleDiagnostics.RecordBoundaryFailure(nameof(MutateRegisterWord), exception);
            return false;
        }
    }

    private static void ToggleInputMode(HImc context)
    {
        if (context.Value == 0 || !ImmGetConversionStatus(context.Value, out var conversion, out var sentence) ||
            (conversion & ImeConstants.ImeCmodeNoConversion) != 0)
        {
            return;
        }

        // Keep the IMM context open so Shift is still delivered in English mode.
        var chinese = (conversion & ImeConstants.ImeCmodeNative) != 0;
        if (chinese && (ImeModuleRuntime.IsComposing(context) || AsyncImmInput.HasPending(context)))
        {
            if (!AsyncImmInput.Enqueue(context, new ImeKey(ImeKeyKind.Enter), switchToEnglish: true))
            {
                ImeLifecycleDiagnostics.Record(nameof(ToggleInputMode), context.Value, 0, "raw-commit-not-queued");
            }
            return;
        }

        SetConversionMode(context, conversion ^ ImeConstants.ImeCmodeNative, sentence);
    }

    internal static void CompleteSwitchToEnglish(HImc context)
    {
        if (ImmGetConversionStatus(context.Value, out var conversion, out var sentence) &&
            (conversion & (ImeConstants.ImeCmodeNative | ImeConstants.ImeCmodeNoConversion)) == ImeConstants.ImeCmodeNative)
        {
            SetConversionMode(context, conversion & ~ImeConstants.ImeCmodeNative, sentence);
        }
    }

    private static void SetConversionMode(HImc context, uint conversion, uint sentence)
    {
        if (!ImmSetConversionStatus(context.Value, conversion, sentence))
        {
            ImeLifecycleDiagnostics.RecordFailure(nameof(ImmSetConversionStatus));
        }
    }

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmGetConversionStatus(nint context, out uint conversion, out uint sentence);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetConversionStatus(nint context, uint conversion, uint sentence);

    private static bool IsCapsLockOn(byte* keyState) => keyState is not null && (keyState[0x14] & 1) != 0;

    private static uint GetModifiers(byte* keyState)
    {
        const int shiftVirtualKey = 0x10;
        const byte keyDownMask = 0x80;
        if (keyState is null)
        {
            return 0;
        }

        uint modifiers = 0;
        if ((keyState[shiftVirtualKey] & keyDownMask) != 0)
        {
            modifiers |= ImeKeyTranslator.ShiftModifier;
        }

        if ((keyState[0x11] & keyDownMask) != 0)
        {
            modifiers |= ImeKeyTranslator.ControlModifier;
        }

        if ((keyState[0x12] & keyDownMask) != 0)
        {
            modifiers |= ImeKeyTranslator.AltModifier;
        }

        if (((keyState[0x5B] | keyState[0x5C]) & keyDownMask) != 0)
        {
            modifiers |= ImeKeyTranslator.MetaModifier;
        }

        return modifiers;
    }

    private static string? ReadNullTerminated(char* value)
    {
        if (value is null)
        {
            return null;
        }

        var length = 0;
        while (value[length] != '\0')
        {
            length++;
            if (length > 1024)
            {
                break;
            }
        }

        return length == 0 ? string.Empty : new string(value, 0, length);
    }

    private static string? ReadWideString(void* value, uint byteLength)
    {
        if (value is null)
        {
            return byteLength == 0 ? string.Empty : null;
        }

        var charCount = (int)(byteLength / sizeof(char));
        if (charCount <= 0)
        {
            return string.Empty;
        }

        var span = new ReadOnlySpan<char>((char*)value, charCount);
        var terminator = span.IndexOf('\0');
        if (terminator >= 0)
        {
            span = span[..terminator];
        }

        return span.Length == 0 ? string.Empty : new string(span);
    }

    private static void CopyNullTerminated(string value, char* destination, int destinationLength)
    {
        if (destination is null || destinationLength <= 0)
        {
            return;
        }

        var length = Math.Min(value.Length, destinationLength - 1);
        for (var i = 0; i < length; i++)
        {
            destination[i] = value[i];
        }

        destination[length] = '\0';
    }
}