using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

/// <summary>
/// Owns the devices and both views of a shared render target. All exposed pointers are borrowed.
/// Stop frame transfers and detach D3DImage before resizing or disposing on the creating thread.
/// </summary>
internal sealed unsafe class SharedVideoSurface : IDisposable
{
    private const uint D3dFormatA8R8G8B8 = 21;
    private const uint D3dUsageRenderTarget = 1;
    private const uint D3dPoolDefault = 0;

    private readonly nint _hwnd;
    private nint _device9;
    private nint _device11;
    private nint _context;
    private nint _texture9;
    private nint _surface;
    private nint _texture11;

    internal nint Device => _device11;
    internal nint Texture => _texture11;
    internal nint Surface => _surface;

    internal SharedVideoSurface(nint hwnd)
    {
        if (hwnd == 0)
        {
            throw new ArgumentException(nameof(hwnd));
        }

        _hwnd = hwnd;
        try
        {
            long luid = CreateDevice9(hwnd);
            CreateDevice11(luid);
            Trace.WriteLine($"[SharedVideoSurface][Create] Hwnd={hwnd} AdapterLuid={luid} Device={Device}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private long CreateDevice9(nint hwnd)
    {
        const uint sdkVersion = 32;
        const uint hal = 1;
        const uint fpuPreserve = 0x2, multithreaded = 0x4, hardwareVertexProcessing = 0x40;
        const uint monitorDefaultToNearest = 2;
        nint monitor = MonitorFromWindow(hwnd, monitorDefaultToNearest);
        nint d3d = 0;
        try
        {
            Check(Direct3DCreate9Ex(sdkVersion, &d3d), nameof(Direct3DCreate9Ex));
            var table = VTable(d3d);
            var getAdapterCount = (delegate* unmanaged[Stdcall]<nint, uint>)table[4];
            var getAdapterMonitor = (delegate* unmanaged[Stdcall]<nint, uint, nint>)table[15];
            var createDeviceEx =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, PresentParameters*, void*, nint*, int>)table
                    [20];
            var getAdapterLuid = (delegate* unmanaged[Stdcall]<nint, uint, long*, int>)table[21];

            uint count = getAdapterCount(d3d);
            uint adapter = 0;
            for (uint i = 0; i < count; i++)
            {
                if (getAdapterMonitor(d3d, i) == monitor)
                {
                    adapter = i;
                    break;
                }
            }

            long luid = 0;
            Check(getAdapterLuid(d3d, adapter, &luid), "IDirect3D9Ex.GetAdapterLUID");
            var parameters = new PresentParameters
            {
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                BackBufferCount = 1,
                SwapEffect = 1, // D3DSWAPEFFECT_DISCARD
                DeviceWindow = hwnd,
                Windowed = 1
            };
            nint device = 0;
            Check
            (
                createDeviceEx
                (
                    d3d, adapter, hal, hwnd, fpuPreserve | multithreaded | hardwareVertexProcessing,
                    &parameters, null, &device
                ), "IDirect3D9Ex.CreateDeviceEx"
            );
            _device9 = device;
            return luid;
        }
        finally
        {
            Release(ref d3d);
        }
    }

    private void CreateDevice11(long luid)
    {
        const uint bgraSupport = 0x20, videoSupport = 0x800;
        const uint driverTypeUnknown = 0, sdkVersion = 7;
        Guid factory4Id = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
        Guid adapterId = new("2411e7e1-12ac-4ccf-bd14-9798e8534dc0");
        Guid multithreadId = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
        nint factory = 0, adapter = 0, multithread = 0;
        try
        {
            Check(CreateDXGIFactory1(&factory4Id, &factory), nameof(CreateDXGIFactory1));
            var enumAdapterByLuid = (delegate* unmanaged[Stdcall]<nint, long, Guid*, nint*, int>)VTable(factory)[26];
            Check(enumAdapterByLuid(factory, luid, &adapterId, &adapter), "IDXGIFactory4.EnumAdapterByLuid");

            nint device = 0, context = 0;
            Check
            (
                D3D11CreateDevice
                (
                    adapter, driverTypeUnknown, 0, bgraSupport | videoSupport, null, 0,
                    sdkVersion, &device, null, &context
                ), nameof(D3D11CreateDevice)
            );
            _device11 = device;
            _context = context;

            var queryInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VTable(device)[0];
            Check
            (
                queryInterface(device, &multithreadId, &multithread), "ID3D11Device.QueryInterface(ID3D10Multithread)"
            );
            var setMultithreadProtected = (delegate* unmanaged[Stdcall]<nint, int, int>)VTable(multithread)[5];
            _ = setMultithreadProtected(multithread, 1); // Returns the previous state, not an HRESULT.
        }
        finally
        {
            Release(ref multithread);
            Release(ref adapter);
            Release(ref factory);
        }
    }

    internal void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_device11 == 0, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        nint texture9 = 0, surface = 0, texture11 = 0;
        try
        {
            // The legacy shared handle belongs to the resource; it must not be closed with CloseHandle.
            nint sharedHandle = 0;
            var createTexture =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, uint, nint*, nint*, int>)VTable
                    (_device9)[23];
            Check
            (
                createTexture
                (
                    _device9, (uint)width, (uint)height, 1, D3dUsageRenderTarget, D3dFormatA8R8G8B8,
                    D3dPoolDefault, &texture9, &sharedHandle
                ), "IDirect3DDevice9Ex.CreateTexture"
            );
            var getSurfaceLevel = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)VTable(texture9)[18];
            Check(getSurfaceLevel(texture9, 0, &surface), "IDirect3DTexture9.GetSurfaceLevel");

            Guid texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            var openSharedResource = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)VTable(_device11)[28];
            Check
            (
                openSharedResource(_device11, sharedHandle, &texture2DId, &texture11), "ID3D11Device.OpenSharedResource"
            );

            (_texture11, texture11) = (texture11, _texture11);
            (_surface, surface) = (surface, _surface);
            (_texture9, texture9) = (texture9, _texture9);
        }
        finally
        {
            Release(ref texture11);
            Release(ref surface);
            Release(ref texture9);
        }

        Trace.WriteLine
            ($"[SharedVideoSurface][Resize] Width={width} Height={height} Texture={Texture} Surface={Surface}");
    }

    internal void CheckDevice()
    {
        ObjectDisposedException.ThrowIf(_device11 == 0 || _device9 == 0, this);

        var getDeviceRemovedReason = (delegate* unmanaged[Stdcall]<nint, int>)VTable(_device11)[39];
        Check(getDeviceRemovedReason(_device11), "ID3D11Device.GetDeviceRemovedReason");

        var checkDeviceState = (delegate* unmanaged[Stdcall]<nint, nint, int>)VTable(_device9)[128];
        Check(checkDeviceState(_device9, _hwnd), "IDirect3DDevice9Ex.CheckDeviceState");
    }

    internal void Flush()
    {
        ObjectDisposedException.ThrowIf(_context == 0, this);
        var flush = (delegate* unmanaged[Stdcall]<nint, void>)VTable(_context)[111];
        flush(_context);
    }

    /// <summary>Releases the shared target and devices after all borrowers have detached.</summary>
    public void Dispose()
    {
        Release(ref _texture11);
        Release(ref _surface);
        Release(ref _texture9);
        Release(ref _context);
        Release(ref _device11);
        Release(ref _device9);
    }

    private static void** VTable(nint instance) => *(void***)instance;

    private static void Release(ref nint instance)
    {
        nint pointer = instance;
        if (pointer != 0)
        {
            instance = 0;
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)VTable(pointer)[2];
            _ = release(pointer);
        }
    }

    private static void Check(int result, string api)
    {
        if (result < 0)
        {
            string message = $"[SharedVideoSurface][Failure] Api={api} HResult=0x{result:X8}";
            Trace.WriteLine(message);
            throw new COMException(message, result);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PresentParameters
    {
        internal uint BackBufferWidth, BackBufferHeight, BackBufferFormat, BackBufferCount;
        internal uint MultiSampleType, MultiSampleQuality, SwapEffect;
        internal nint DeviceWindow;
        internal int Windowed, EnableAutoDepthStencil;
        internal uint AutoDepthStencilFormat, Flags, FullScreenRefreshRateInHz, PresentationInterval;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("d3d9.dll", ExactSpelling = true)]
    private static extern int Direct3DCreate9Ex(uint sdkVersion, nint* d3d);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(Guid* iid, nint* factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice
    (
        nint adapter, uint driverType, nint software, uint flags,
        uint* featureLevels, uint featureLevelCount, uint sdkVersion, nint* device, uint* featureLevel,
        nint* immediateContext
    );
}
