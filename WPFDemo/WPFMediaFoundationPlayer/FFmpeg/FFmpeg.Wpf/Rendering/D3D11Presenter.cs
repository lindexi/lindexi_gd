using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FFmpeg.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace FFmpeg.Wpf;

[System.Runtime.Versioning.SupportedOSPlatform("windows8.0")]
internal sealed unsafe class D3D11Presenter : IDisposable
{
    // FFmpeg 7.1 accepts H.264 VLD F/E and Intel ClearVideo E for D3D11VA.
    private static readonly Guid s_h264VldF = new("1b81be69-a0c7-11d3-b984-00c04f2e73c5");
    private static readonly Guid s_h264VldE = new("1b81be68-a0c7-11d3-b984-00c04f2e73c5");
    private static readonly Guid s_h264IntelVldE = new("604f8e68-4951-4c54-88fe-abd25c15b3d6");

    private readonly HWND _window;
    private IDXGISwapChain* _swapChain;
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private ID3D11VideoDevice* _videoDevice;
    private ID3D11VideoContext* _videoContext;
    private ID3D11VideoProcessorEnumerator* _enumerator;
    private ID3D11VideoProcessor* _processor;
    private ID3D11Texture2D* _copy;
    private uint _copyWidth, _copyHeight;
    private bool _loggedCopyFallback;
    private int _lastPresentStatus;
    private int _inputWidth, _inputHeight, _outputWidth, _outputHeight;

    internal nint Device => (nint)_device;

    internal D3D11Presenter(nint window)
    {
        _window = new HWND(window);
        (_outputWidth, _outputHeight) = GetSize();
        var description = new DXGI_SWAP_CHAIN_DESC
        {
            BufferDesc = new DXGI_MODE_DESC
            {
                Width = (uint)_outputWidth, Height = (uint)_outputHeight, Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM
            },
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount = 2,
            OutputWindow = _window,
            Windowed = true,
            SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL
        };
        try
        {
            IDXGISwapChain* chain = null;
            ID3D11Device* device = null;
            ID3D11DeviceContext* context = null;
            var result = PInvoke.D3D11CreateDeviceAndSwapChain(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
                null, 0, PInvoke.D3D11_SDK_VERSION, &description, &chain, &device, null, &context);
            _swapChain = chain;
            _device = device;
            _context = context;
            Check(result, "D3D11CreateDeviceAndSwapChain");
            TraceAdapter();

            Guid iid = typeof(ID3D11VideoDevice).GUID;
            void* value = null;
            Check(_device->QueryInterface(&iid, &value), "QueryInterface(ID3D11VideoDevice)");
            _videoDevice = (ID3D11VideoDevice*)value;
            RequireH264Nv12Support();
            iid = typeof(ID3D11VideoContext).GUID;
            Check(_context->QueryInterface(&iid, &value), "QueryInterface(ID3D11VideoContext)");
            _videoContext = (ID3D11VideoContext*)value;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    [Conditional("TRACE")]
    private void TraceAdapter()
    {
        var iid = typeof(IDXGIDevice).GUID;
        void* value = null;
        var result = _device->QueryInterface(&iid, &value);
        if (result.Failed)
        {
            Trace.TraceWarning("FFmpeg d3d11.adapter.QueryInterface: hresult=0x{0:X8}", result.Value);
            return;
        }

        var dxgi = (IDXGIDevice*)value;
        IDXGIAdapter* adapter = null;
        try
        {
            result = dxgi->GetAdapter(&adapter);
            if (result.Failed)
            {
                Trace.TraceWarning("FFmpeg d3d11.adapter.GetAdapter: hresult=0x{0:X8}", result.Value);
                return;
            }
            DXGI_ADAPTER_DESC desc;
            result = adapter->GetDesc(&desc);
            if (result.Failed)
                Trace.TraceWarning("FFmpeg d3d11.adapter.GetDesc: hresult=0x{0:X8}", result.Value);
            else
                Trace.TraceInformation("FFmpeg d3d11.adapter: vendor=0x{0:X4} device=0x{1:X4} revision=0x{2:X} featureLevel={3}",
                    desc.VendorId, desc.DeviceId, desc.Revision, _device->GetFeatureLevel());
        }
        finally
        {
            if (adapter != null) adapter->Release();
            dxgi->Release();
        }
    }

    private void RequireH264Nv12Support()
    {
        uint count = _videoDevice->GetVideoDecoderProfileCount();
        var profiles = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            Guid profile;
            Check(_videoDevice->GetVideoDecoderProfile(i, &profile), $"GetVideoDecoderProfile({i})");
            if (profile == s_h264VldF || profile == s_h264VldE || profile == s_h264IntelVldE)
            {
                Windows.Win32.Foundation.BOOL supported;
                var result = _videoDevice->CheckVideoDecoderFormat(&profile, DXGI_FORMAT.DXGI_FORMAT_NV12, &supported);
                if (result.Succeeded && supported)
                {
                    Trace.TraceInformation("FFmpeg d3d11.profile: compatibleH264Nv12={0} count={1} hresult=0x{2:X8}",
                        profile, count, result.Value);
                    return;
                }
                Trace.TraceWarning("FFmpeg d3d11.profile.CheckVideoDecoderFormat: profile={0} format=NV12 supported=false hresult=0x{1:X8}",
                    profile, result.Value);
                profiles.Add($"{profile} (NV12 unavailable, HRESULT 0x{result.Value:X8})");
            }
            else profiles.Add(profile.ToString());
        }
        var reported = count == 0 ? "none" : string.Join(", ", profiles);
        Trace.TraceWarning("FFmpeg d3d11.profile: reason=no-compatible-h264-nv12-profile count={0} profiles={1}", count, reported);
        throw new NotSupportedException($"The D3D11 device exposes no FFmpeg-compatible H.264/NV12 decoder profile. " +
            $"Reported profiles ({count}): {reported}.");
    }

    internal bool Present(D3D11VideoDecoder.Frame frame)
    {
        var (width, height) = GetSize();
        if (width != _outputWidth || height != _outputHeight)
        {
            Check(_swapChain->ResizeBuffers(0, (uint)width, (uint)height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, 0), "ResizeBuffers");
            (_outputWidth, _outputHeight) = (width, height);
            ReleaseProcessor();
        }
        if (frame.Texture == 0 || frame.Width <= 0 || frame.Height <= 0)
            throw new NotSupportedException("The decoded D3D11 frame has no texture or has invalid dimensions.");

        var texture = (ID3D11Texture2D*)frame.Texture;
        D3D11_TEXTURE2D_DESC textureDescription;
        texture->GetDesc(&textureDescription);
        if (textureDescription.Format != DXGI_FORMAT.DXGI_FORMAT_NV12 ||
            textureDescription.SampleDesc.Count != 1 || textureDescription.SampleDesc.Quality != 0)
        {
            Trace.TraceWarning("FFmpeg d3d11.present: reason=unsupported-texture format={0} samples={1} quality={2}",
                textureDescription.Format, textureDescription.SampleDesc.Count, textureDescription.SampleDesc.Quality);
            throw new NotSupportedException("The D3D11 video presenter requires single-sample NV12 output.");
        }
        if ((uint)frame.Width > textureDescription.Width || (uint)frame.Height > textureDescription.Height ||
            frame.Slice >= textureDescription.ArraySize || textureDescription.MipLevels == 0)
            throw new NotSupportedException("The decoded frame exceeds the D3D11 texture dimensions or array bounds.");

        if (_processor == null || _inputWidth != frame.Width || _inputHeight != frame.Height)
            CreateProcessor(frame.Width, frame.Height);

        ID3D11VideoProcessorInputView* input = null;
        ID3D11VideoProcessorOutputView* output = null;
        void* buffer = null;
        try
        {
            var result = CreateInputView(texture, frame.Slice, &input);
            if (result.Failed)
            {
                if (!_loggedCopyFallback)
                {
                    _loggedCopyFallback = true;
                    Trace.TraceWarning("FFmpeg d3d11.input-view: fallback=gpu-copy directHresult=0x{0:X8}", result.Value);
                }
                EnsureCopy(textureDescription.Width, textureDescription.Height);
                _context->CopySubresourceRegion((ID3D11Resource*)_copy, 0, 0, 0, 0, (ID3D11Resource*)texture,
                    frame.Slice * textureDescription.MipLevels, null);
                Check(CreateInputView(_copy, 0, &input), $"CreateVideoProcessorInputView (GPU copy; direct HRESULT=0x{result.Value:X8})");
            }

            Guid iid = typeof(ID3D11Texture2D).GUID;
            Check(_swapChain->GetBuffer(0, &iid, &buffer), "GetBuffer");
            var outputDescription = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
            {
                ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D
            };
            Check(_videoDevice->CreateVideoProcessorOutputView((ID3D11Resource*)buffer, _enumerator, &outputDescription, &output),
                "CreateVideoProcessorOutputView");
            var stream = new D3D11_VIDEO_PROCESSOR_STREAM { Enable = true, pInputSurface = input };
            Check(_videoContext->VideoProcessorBlt(_processor, output, 0, 1, &stream), "VideoProcessorBlt");
        }
        finally
        {
            if (output != null) output->Release();
            if (buffer != null) ((ID3D11Texture2D*)buffer)->Release();
            if (input != null) input->Release();
        }

        const int stillDrawing = unchecked((int)0x887A000A); // DXGI_ERROR_WAS_STILL_DRAWING
        var presentResult = _swapChain->Present(1, DXGI_PRESENT.DXGI_PRESENT_DO_NOT_WAIT);
        if (presentResult.Value != stillDrawing) Check(presentResult, "Present");
        if (presentResult.Value != 0 && presentResult.Value != _lastPresentStatus)
            Trace.TraceInformation("FFmpeg d3d11.present: frame-not-submitted hresult=0x{0:X8}", presentResult.Value);
        _lastPresentStatus = presentResult.Value;
        return presentResult.Value == 0;
    }

    private HRESULT CreateInputView(ID3D11Texture2D* texture, uint slice, ID3D11VideoProcessorInputView** view)
    {
        var description = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
        {
            ViewDimension = D3D11_VPIV_DIMENSION.D3D11_VPIV_DIMENSION_TEXTURE2D
        };
        description.Anonymous.Texture2D.ArraySlice = slice;
        return _videoDevice->CreateVideoProcessorInputView((ID3D11Resource*)texture, _enumerator, &description, view);
    }

    private void EnsureCopy(uint width, uint height)
    {
        if (_copy != null && width == _copyWidth && height == _copyHeight) return;
        var description = new D3D11_TEXTURE2D_DESC
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_NV12,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }, Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT
        };
        ID3D11Texture2D* copy = null;
        Check(_device->CreateTexture2D(&description, null, &copy), "CreateTexture2D (GPU copy)");
        if (_copy != null) _copy->Release();
        _copy = copy;
        (_copyWidth, _copyHeight) = (width, height);
    }

    private void CreateProcessor(int width, int height)
    {
        ReleaseProcessor();
        var description = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            InputFrameRate = new DXGI_RATIONAL { Numerator = 30, Denominator = 1 },
            OutputFrameRate = new DXGI_RATIONAL { Numerator = 30, Denominator = 1 },
            InputWidth = (uint)width, InputHeight = (uint)height, OutputWidth = (uint)_outputWidth, OutputHeight = (uint)_outputHeight,
            Usage = D3D11_VIDEO_USAGE.D3D11_VIDEO_USAGE_PLAYBACK_NORMAL
        };
        ID3D11VideoProcessorEnumerator* enumerator = null;
        Check(_videoDevice->CreateVideoProcessorEnumerator(&description, &enumerator), "CreateVideoProcessorEnumerator");
        _enumerator = enumerator;
        ID3D11VideoProcessor* processor = null;
        Check(_videoDevice->CreateVideoProcessor(enumerator, 0, &processor), "CreateVideoProcessor");
        _processor = processor;
        (_inputWidth, _inputHeight) = (width, height);
        double scale = Math.Min((double)_outputWidth / width, (double)_outputHeight / height);
        int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        int targetHeight = Math.Max(1, (int)Math.Round(height * scale));
        int left = (_outputWidth - targetWidth) / 2;
        int top = (_outputHeight - targetHeight) / 2;
        var source = new RECT { right = width, bottom = height };
        var destination = new RECT { left = left, top = top, right = left + targetWidth, bottom = top + targetHeight };
        var output = new RECT { right = _outputWidth, bottom = _outputHeight };
        _videoContext->VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
        _videoContext->VideoProcessorSetStreamSourceRect(processor, 0, true, &source);
        _videoContext->VideoProcessorSetStreamDestRect(processor, 0, true, &destination);
        _videoContext->VideoProcessorSetOutputTargetRect(processor, true, &output);
    }

    private (int Width, int Height) GetSize()
    {
        if (!PInvoke.GetClientRect(_window, out var rect))
        {
            int error = Marshal.GetLastWin32Error();
            Trace.TraceWarning("FFmpeg d3d11.GetClientRect: win32={0}", error);
            throw new Win32Exception(error);
        }
        return (Math.Max(1, rect.right), Math.Max(1, rect.bottom));
    }

    private void ReleaseProcessor()
    {
        if (_processor != null) _processor->Release();
        if (_enumerator != null) _enumerator->Release();
        _processor = null;
        _enumerator = null;
    }

    public void Dispose()
    {
        ReleaseProcessor();
        if (_copy != null) _copy->Release();
        if (_videoContext != null) _videoContext->Release();
        if (_videoDevice != null) _videoDevice->Release();
        if (_swapChain != null)
        {
            _swapChain->Release();
            // Release alone can leave a flip-model swap chain associated with this HWND.
            if (_context != null)
            {
                _context->ClearState();
                _context->Flush();
            }
        }
        if (_context != null) _context->Release();
        if (_device != null) _device->Release();
        _copy = null;
        _videoContext = null;
        _videoDevice = null;
        _swapChain = null;
        _context = null;
        _device = null;
    }

    private static void Check(HRESULT result, string operation)
    {
        if (result.Succeeded) return;
        Trace.TraceWarning("FFmpeg d3d11.{0}: hresult=0x{1:X8}", operation, result.Value);
        throw new COMException($"{operation}: HRESULT 0x{result.Value:X8}", result.Value);
    }
}
