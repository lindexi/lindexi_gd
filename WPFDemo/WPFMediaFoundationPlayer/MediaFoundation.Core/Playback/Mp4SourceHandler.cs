using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace MediaFoundation.Core;

internal static class Mp4OpenContinuation
{
    internal static async Task RunAsync(string path, Action<nint> accept, Action<Exception> fail)
    {
        // Keep MF alive until the handler returns, even if the playback session closes first.
        bool started = false;
        try
        {
            PInvoke.MFStartup(PInvoke.MF_VERSION, 0).ThrowOnFailure();
            started = true;
            accept(await Mp4SourceHandler.OpenAsync(path));
        }
        catch (Exception error) when (error is COMException or InvalidCastException or EntryPointNotFoundException or
                                          DllNotFoundException or BadImageFormatException)
        {
            fail(error);
        }
        finally
        {
            if (started)
            {
                PInvoke.MFShutdown();
            }
        }
    }
}

internal static unsafe class Mp4SourceHandler
{
    private const uint ResolutionMediaSource = 1;
    private static readonly Guid s_handlerClass = new("271C3902-6095-4C45-A22F-20091816EE9E");
    private static readonly Guid s_callbackId = typeof(IMFAsyncCallback).GUID;
    private static readonly Guid s_unknownId = typeof(IUnknown).GUID;
    private static readonly void** s_vtable = CreateVtable();

    internal static Task<nint> OpenAsync(string path)
    {
        IMFByteStream* stream = null;
        IMFByteStreamHandler* handler = null;
        Callback* callback = null;
        string stage = "MFCreateFile";
        try
        {
            fixed (char* name = path)
            {
                PInvoke.MFCreateFile
                (
                    MF_FILE_ACCESSMODE.MF_ACCESSMODE_READ,
                    MF_FILE_OPENMODE.MF_OPENMODE_FAIL_IF_NOT_EXIST, MF_FILE_FLAGS.MF_FILEFLAGS_NONE,
                    new PCWSTR(name), &stream
                ).ThrowOnFailure();
            }

            stage = "CoCreateInstance(MP4 byte-stream handler)";
            Guid clsid = s_handlerClass, iid = typeof(IMFByteStreamHandler).GUID;
            PInvoke.CoCreateInstance
                (&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, (void**)&handler).ThrowOnFailure();
            var completion = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
            callback = (Callback*)NativeMemory.AllocZeroed((nuint)sizeof(Callback));
            callback->Vtable = s_vtable;
            callback->References = 1;
            callback->Completion = GCHandle.ToIntPtr(GCHandle.Alloc(completion));
            handler->AddRef();
            callback->Handler = handler;
            stage = "IMFByteStreamHandler.BeginCreateObject";
            handler->BeginCreateObject
            (
                stream, default(PCWSTR), ResolutionMediaSource,
                null, null, (IMFAsyncCallback*)callback, null
            ).ThrowOnFailure();
            return completion.Task;
        }
        catch (COMException error)
        {
            System.Diagnostics.Trace.WriteLine
                ($"Direct MP4 stage={stage} HRESULT=0x{error.HResult:X8}", "MediaFoundation.Core");
            throw;
        }
        finally
        {
            if (callback != null)
            {
                ReleaseCore(callback);
            }

            if (handler != null)
            {
                handler->Release();
            }

            if (stream != null)
            {
                stream->Release();
            }
        }
    }

    private struct Callback
    {
        internal void** Vtable;
        internal int References;
        internal nint Completion;
        internal IMFByteStreamHandler* Handler;
    }

    private static void** CreateVtable()
    {
        var table = (void**)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Mp4SourceHandler), 5 * sizeof(void*));
        table[0] = (delegate* unmanaged[Stdcall]<Callback*, Guid*, void**, int>)&QueryInterface;
        table[1] = (delegate* unmanaged[Stdcall]<Callback*, uint>)&AddRef;
        table[2] = (delegate* unmanaged[Stdcall]<Callback*, uint>)&Release;
        table[3] = (delegate* unmanaged[Stdcall]<Callback*, uint*, uint*, int>)&GetParameters;
        table[4] = (delegate* unmanaged[Stdcall]<Callback*, IMFAsyncResult*, int>)&Invoke;
        return table;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(Callback* self, Guid* iid, void** result)
    {
        if (result == null)
        {
            return unchecked((int)0x80004003);
        }

        *result = null;
        if (iid == null)
        {
            return unchecked((int)0x80004003);
        }

        if (*iid != s_unknownId && *iid != s_callbackId)
        {
            return unchecked((int)0x80004002);
        }

        Interlocked.Increment(ref self->References);
        *result = self;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Callback* self) => (uint)Interlocked.Increment(ref self->References);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Callback* self) => ReleaseCore(self);

    private static uint ReleaseCore(Callback* self)
    {
        int references = Interlocked.Decrement(ref self->References);
        if (references == 0)
        {
            if (self->Handler != null)
            {
                self->Handler->Release();
            }

            if (self->Completion != 0)
            {
                GCHandle.FromIntPtr(self->Completion).Free();
            }

            NativeMemory.Free(self);
        }

        return (uint)references;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetParameters(Callback* self, uint* flags, uint* queue) => unchecked((int)0x80004001);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Invoke(Callback* self, IMFAsyncResult* result)
    {
        var completion = (TaskCompletionSource<nint>)GCHandle.FromIntPtr(self->Completion).Target!;
        IUnknown* resolved = null;
        IMFMediaSource* source = null;
        try
        {
            MF_OBJECT_TYPE kind;
            self->Handler->EndCreateObject(result, &kind, &resolved).ThrowOnFailure();
            if (kind != MF_OBJECT_TYPE.MF_OBJECT_MEDIASOURCE || resolved == null)
            {
                throw new InvalidCastException();
            }

            Guid iid = typeof(IMFMediaSource).GUID;
            resolved->QueryInterface(&iid, (void**)&source).ThrowOnFailure();
            if (completion.TrySetResult((nint)source))
            {
                source = null;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine
            (
                $"Direct MP4 stage=IMFByteStreamHandler.EndCreateObject/QueryInterface HRESULT=0x{error.HResult:X8}",
                "MediaFoundation.Core"
            );
            completion.TrySetException(error);
        }
        finally
        {
            if (source != null)
            {
                source->Shutdown();
                source->Release();
            }

            if (resolved != null)
            {
                resolved->Release();
            }
        }

        return 0;
    }
}