using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>按时间维度读取 GDI+ 合成的 GIF 帧。</summary>
internal sealed class AnimatedGifReader : IDisposable
{
    private const string GdiPlus = "gdiplus.dll";
    private const int PixelFormat32BppArgb = 0x26200A;
    private const int PropertyTagFrameDelay = 0x5100;
    private static readonly Guid FrameDimensionTime = new("6AEDBD6D-3FB5-418A-83A6-7F45229DC872");
    private static readonly Guid ImageFormatGif = new("B96B3CB0-0728-11D3-9D7B-0000F81EF32E");

    private readonly string _path;
    private readonly int _stride;
    private readonly int _byteCount;
    private readonly int[] _delays;
    private nint _token;
    private nint _image;

    internal AnimatedGifReader(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        var input = new StartupInput { Version = 1 };
        Check(GdiplusStartup(out var token, in input, 0), nameof(GdiplusStartup));
        _token = token;
        var opened = false;
        try
        {
            Check(GdipLoadImageFromFile(path, out var image), nameof(GdipLoadImageFromFile));
            _image = image;
            Check(GdipGetImageRawFormat(image, out var format), nameof(GdipGetImageRawFormat));
            if (format != ImageFormatGif)
            {
                throw new InvalidDataException($"GdipGetImageRawFormat Path={path} Format={format}");
            }

            Check(GdipGetImageWidth(image, out var width), nameof(GdipGetImageWidth));
            Check(GdipGetImageHeight(image, out var height), nameof(GdipGetImageHeight));
            Check(GdipImageGetFrameCount(image, in FrameDimensionTime, out var count), nameof(GdipImageGetFrameCount));
            Width = width;
            Height = height;
            Count = count;
            _stride = checked(width * 4);
            _byteCount = checked(_stride * height);
            _delays = ReadDelays();
            Trace.WriteLine($"[AnimatedGifReader][Open] Path={path} Width={width} Height={height} Count={count}");
            opened = true;
        }
        finally
        {
            if (!opened)
            {
                Dispose();
            }
        }
    }

    internal int Width { get; }
    internal int Height { get; }
    internal int Count { get; }

    internal TimeSpan ReadFrame(int index, byte[] bgra)
    {
        ObjectDisposedException.ThrowIf(_image == 0, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        ArgumentNullException.ThrowIfNull(bgra);
        ArgumentOutOfRangeException.ThrowIfLessThan(bgra.Length, _byteCount, nameof(bgra));

        Check(GdipImageSelectActiveFrame(_image, in FrameDimensionTime, index), nameof(GdipImageSelectActiveFrame));
        var buffer = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            Check
            (
                GdipCreateBitmapFromScan0
                (
                    Width, Height, _stride, PixelFormat32BppArgb,
                    buffer.AddrOfPinnedObject(), out var bitmap
                ), nameof(GdipCreateBitmapFromScan0)
            );
            try
            {
                Check(GdipGetImageGraphicsContext(bitmap, out var graphics), nameof(GdipGetImageGraphicsContext));
                try
                {
                    Check(GdipGraphicsClear(graphics, 0xFF000000), nameof(GdipGraphicsClear));
                    Check(GdipDrawImageRectI(graphics, _image, 0, 0, Width, Height), nameof(GdipDrawImageRectI));
                }
                finally
                {
                    Report(GdipDeleteGraphics(graphics), nameof(GdipDeleteGraphics));
                }
            }
            finally
            {
                Report(GdipDisposeImage(bitmap), nameof(GdipDisposeImage));
            }
        }
        finally
        {
            buffer.Free();
        }

        // GIF 延迟的单位为百分之一秒。
        var delay = index < _delays.Length ? (uint)_delays[index] : 0;
        return TimeSpan.FromMilliseconds(delay == 0 ? 100 : delay * 10L);
    }

    private int[] ReadDelays()
    {
        var status = GdipGetPropertyItemSize(_image, PropertyTagFrameDelay, out var size);
        Report(status, nameof(GdipGetPropertyItemSize));
        if (status != 0 || size < Marshal.SizeOf<PropertyItem>())
        {
            return [];
        }

        var memory = Marshal.AllocHGlobal(size);
        try
        {
            status = GdipGetPropertyItem(_image, PropertyTagFrameDelay, size, memory);
            Report(status, nameof(GdipGetPropertyItem));
            if (status != 0)
            {
                return [];
            }

            var item = Marshal.PtrToStructure<PropertyItem>(memory);
            if (item.Type != 4 || item.Value == 0 || item.Length <= 0 ||
                item.Length > size - Marshal.SizeOf<PropertyItem>())
            {
                Trace.WriteLine
                    ($"[AnimatedGifReader][ReadDelays] Path={_path} Type={item.Type} Length={item.Length} Size={size}");
                return [];
            }

            var delays = new int[Math.Min(Count, item.Length / sizeof(int))];
            Marshal.Copy(item.Value, delays, 0, delays.Length);
            return delays;
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    /// <summary>先释放源图像，再结束本次 GDI+ 会话。</summary>
    public void Dispose()
    {
        if (_image != 0)
        {
            Report(GdipDisposeImage(_image), nameof(GdipDisposeImage));
            _image = 0;
        }

        if (_token != 0)
        {
            GdiplusShutdown(_token);
            _token = 0;
        }
    }

    private void Check(int status, string operation)
    {
        if (status != 0)
        {
            throw new ExternalException($"[AnimatedGifReader][{operation}] Path={_path} Status={status}", status);
        }
    }

    private void Report(int status, string operation)
    {
        if (status != 0)
        {
            Trace.WriteLine($"[AnimatedGifReader][{operation}] Path={_path} Status={status}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput
    {
        internal int Version;
        internal nint DebugEventCallback;
        internal int SuppressBackgroundThread;
        internal int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyItem
    {
        internal int Id;
        internal int Length;
        internal short Type;
        internal nint Value;
    }

    [DllImport(GdiPlus)]
    private static extern int GdiplusStartup(out nint token, in StartupInput input, nint output);

    [DllImport(GdiPlus)]
    private static extern void GdiplusShutdown(nint token);

    [DllImport(GdiPlus, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GdipLoadImageFromFile(string path, out nint image);

    [DllImport(GdiPlus)]
    private static extern int GdipGetImageRawFormat(nint image, out Guid format);

    [DllImport(GdiPlus)]
    private static extern int GdipGetImageWidth(nint image, out int width);

    [DllImport(GdiPlus)]
    private static extern int GdipGetImageHeight(nint image, out int height);

    [DllImport(GdiPlus)]
    private static extern int GdipImageGetFrameCount(nint image, in Guid dimension, out int count);

    [DllImport(GdiPlus)]
    private static extern int GdipImageSelectActiveFrame(nint image, in Guid dimension, int index);

    [DllImport(GdiPlus)]
    private static extern int GdipGetPropertyItemSize(nint image, int id, out int size);

    [DllImport(GdiPlus)]
    private static extern int GdipGetPropertyItem(nint image, int id, int size, nint item);

    [DllImport(GdiPlus)]
    private static extern int GdipCreateBitmapFromScan0
        (int width, int height, int stride, int format, nint scan0, out nint bitmap);

    [DllImport(GdiPlus)]
    private static extern int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [DllImport(GdiPlus)]
    private static extern int GdipGraphicsClear(nint graphics, uint color);

    [DllImport(GdiPlus)]
    private static extern int GdipDrawImageRectI(nint graphics, nint image, int x, int y, int width, int height);

    [DllImport(GdiPlus)]
    private static extern int GdipDeleteGraphics(nint graphics);

    [DllImport(GdiPlus)]
    private static extern int GdipDisposeImage(nint image);
}
