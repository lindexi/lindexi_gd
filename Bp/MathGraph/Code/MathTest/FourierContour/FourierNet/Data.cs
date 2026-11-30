using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FourierContour;

public static partial class ContourData
{
    public const int Side = 32;
    public const int Order = 8;

    /// <summary>读取行优先排列的 32×32 前景对比强度，取值为 [0, 1]。</summary>
    public static float[] ReadImage(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        int stride = checked(width * 4);
        var source = new byte[checked(stride * height)];
        bitmap.CopyPixels(source, stride, 0);

        uint background = FindBackground(source, width, height, stride);
        var pixels = new float[Side * Side];
        for (int y = 0; y < Side; y++)
        {
            double top = (double)y * height / Side;
            double bottom = (double)(y + 1) * height / Side;
            for (int x = 0; x < Side; x++)
            {
                double left = (double)x * width / Side;
                double right = (double)(x + 1) * width / Side;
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
                        peak = Math.Max(peak, contrast);
                    }
                }

                double mean = sum / ((right - left) * (bottom - top));
                // 只用面积平均会让窄于下采样网格的笔画消失。
                pixels[y * Side + x] = (float)Math.Clamp((0.35 * mean + 0.65 * peak) / 255, 0, 1);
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
