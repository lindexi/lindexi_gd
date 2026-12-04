using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace MediaFoundation.Core;

internal sealed unsafe class MediaEngineSourceExtension(IUnknown* source) : IMFMediaEngineExtension.Interface
{
    public HRESULT CanPlayType(BOOL audioOnly, BSTR mimeType, MF_MEDIA_ENGINE_CANPLAY* answer)
    {
        if (answer == null)
        {
            return new(unchecked((int)0x80004003));
        }

        *answer = default;
        return default;
    }

    public HRESULT BeginCreateObject
    (
        BSTR url, IMFByteStream* stream, MF_OBJECT_TYPE type, IUnknown** cookie,
        IMFAsyncCallback* callback, IUnknown* state
    )
    {
        if (cookie != null)
        {
            *cookie = null;
        }

        if (type != MF_OBJECT_TYPE.MF_OBJECT_MEDIASOURCE)
        {
            return new(unchecked((int)0x8000FFFF));
        }

        if (callback == null)
        {
            return new(unchecked((int)0x80004003));
        }

        IMFAsyncResult* result = null;
        var hr = PInvoke.MFCreateAsyncResult(source, callback, state, &result);
        if (hr.Failed)
        {
            return hr;
        }

        try
        {
            hr = result->SetStatus(default);
            return hr.Failed ? hr : callback->Invoke(result);
        }
        finally
        {
            result->Release();
        }
    }

    public HRESULT CancelObjectCreation(IUnknown* cookie) => new(unchecked((int)0x8000FFFF));

    public HRESULT EndCreateObject(IMFAsyncResult* result, IUnknown** value)
    {
        if (value == null || result == null)
        {
            return new(unchecked((int)0x80004003));
        }

        *value = null;
        var hr = result->GetStatus();
        return hr.Failed ? hr : result->GetObject(value);
    }
}