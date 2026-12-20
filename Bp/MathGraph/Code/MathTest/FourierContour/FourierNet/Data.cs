using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FourierContour;

public static partial class ContourData
{
    public const int Order = 24;
    private const int LabelMaxSide = 512;

    /// <summary>读取行优先排列的前景对比强度（[0, 1]），仅在长边超出 32 到 1024 之间的指定上限时等比缩小。</summary>
    public static NetworkImage ReadNetworkImage(string path, int maxSide)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, ContourModel.MinNetworkSide);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxSide, ContourModel.MaxNetworkSide);

        var (pixels, columns, rows) = ReadIntensities(path, maxSide, forLabel: false);
        return new NetworkImage(columns, rows, pixels);
    }

    /// <summary>从原图的高分辨率前景强度提取最大连通域的外边界，并计算傅里叶系数。</summary>
    public static float[] ReadLabel(string path)
    {
        var (pixels, columns, rows) = ReadIntensities(path, LabelMaxSide, forLabel: true);
        return MakeHighResolutionLabel(pixels, columns, rows, path);
    }

    /// <summary>读取轮廓标签，在解码像素前限制原图第一帧的像素总数。</summary>
    public static float[] ReadLabel(string path, int maxPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPixels);
        var (pixels, columns, rows) = ReadIntensities(path, LabelMaxSide, forLabel: true, maxPixels);
        return MakeHighResolutionLabel(pixels, columns, rows, path);
    }

    private static (float[] Pixels, int Columns, int Rows) ReadIntensities(string path, int maxSide, bool forLabel, int? maxPixels = null)
    {
        var (source, width, height, stride) = ReadBitmap(path, maxPixels);
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(width, height));
        int columns = Math.Max(1, (int)Math.Round(width * scale));
        int rows = Math.Max(1, (int)Math.Round(height * scale));
        return (SampleIntensities(source, width, height, stride, columns, rows, forLabel), columns, rows);
    }

    private static (byte[] Source, int Width, int Height, int Stride) ReadBitmap(string path, int? maxPixels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        // OnLoad can cache pixels before the frame dimensions have been checked.
        var cache = maxPixels.HasValue ? BitmapCacheOption.None : BitmapCacheOption.OnLoad;
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, cache);
        var frame = decoder.Frames[0];
        int width = frame.PixelWidth;
        int height = frame.PixelHeight;
        if (maxPixels is int limit && (width <= 0 || height <= 0 || (long)width * height > limit))
        {
            throw new InvalidDataException($"Image dimensions {width}x{height} exceed the limit of {limit} pixels or are invalid.");
        }

        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        int stride = checked(width * 4);
        var source = new byte[checked(stride * height)];
        bitmap.CopyPixels(source, stride, 0);
        return (source, width, height, stride);
    }

    private static float[] SampleIntensities(byte[] source, int width, int height, int stride, int columns, int rows, bool forLabel)
    {
        uint background = FindBackground(source, width, height, stride);
        var pixels = new float[columns * rows];
        for (int y = 0; y < rows; y++)
        {
            double top = (double)y * height / rows;
            double bottom = (double)(y + 1) * height / rows;
            for (int x = 0; x < columns; x++)
            {
                double left = (double)x * width / columns;
                double right = (double)(x + 1) * width / columns;
                double sum = 0;
                double peak = 0;
                for (int sy = (int)top; sy < bottom; sy++)
                {
                    double rowWeight = Math.Min(sy + 1, bottom) - Math.Max(sy, top);
                    for (int sx = (int)left; sx < right; sx++)
                    {
                        double weight = rowWeight * (Math.Min(sx + 1, right) - Math.Max(sx, left));
                        double contrast = GetContrast(source, sy * stride + sx * 4, background);
                        sum += weight * contrast;
                        if (!forLabel)
                        {
                            peak = Math.Max(peak, contrast);
                        }
                    }
                }

                double mean = sum / ((right - left) * (bottom - top));
                // 只有网络输入需要峰值项来保留窄笔画；标签只使用面积平均。
                double intensity = forLabel ? mean : 0.35 * mean + 0.65 * peak;
                pixels[y * columns + x] = (float)Math.Clamp(intensity / 255, 0, 1);
            }
        }

        return pixels;
    }

    private static uint FindBackground(byte[] source, int width, int height, int stride)
    {
        var frequencies = new Dictionary<uint, int>();
        for (int x = 0; x < width; x++)
        {
            Count(x * 4);
            if (height > 1)
            {
                Count((height - 1) * stride + x * 4);
            }
        }

        for (int y = 1; y < height - 1; y++)
        {
            Count(y * stride);
            if (width > 1)
            {
                Count(y * stride + (width - 1) * 4);
            }
        }

        // 边缘颜色频率相同时选择 Alpha 更小、再按颜色值更小的背景。
        uint background = uint.MaxValue;
        int highest = 0;
        foreach (var (color, count) in frequencies)
        {
            if (count > highest || (count == highest && color < background))
            {
                background = color;
                highest = count;
            }
        }

        return background;

        void Count(int offset)
        {
            uint color = (uint)source[offset] | ((uint)source[offset + 1] << 8) |
                ((uint)source[offset + 2] << 16) | ((uint)source[offset + 3] << 24);
            frequencies[color] = frequencies.GetValueOrDefault(color) + 1;
        }
    }

    private static double GetContrast(byte[] source, int offset, uint background)
    {
        int alpha = source[offset + 3];
        int backgroundAlpha = (int)(background >> 24);
        if (backgroundAlpha == 0)
        {
            return alpha;
        }

        // 不透明背景按合成后的颜色比较，半透明笔画不会因为 Alpha 差而变亮。
        double backgroundScale = backgroundAlpha == 255 ? alpha / 255.0 : 1;
        double contrast = backgroundAlpha == 255 ? 0 : Math.Abs(alpha - backgroundAlpha);
        for (int channel = 0; channel < 3; channel++)
        {
            double expected = ((background >> (8 * channel)) & 255) * backgroundScale;
            contrast = Math.Max(contrast, Math.Abs(source[offset + channel] - expected));
        }

        return contrast;
    }
}
