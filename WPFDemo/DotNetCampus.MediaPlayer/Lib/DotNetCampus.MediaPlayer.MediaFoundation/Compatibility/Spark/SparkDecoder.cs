using System.IO;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

internal sealed class SparkDecoder
{
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    internal byte[] Pixels { get; private set; } = [];

    private byte[] _reference = [];
    private byte[] _work = [];

    private readonly record struct Vector(int X, int Y);

    // SWF H263VIDEOPACKET, starting at PictureStartCode (no FLV video tag byte).
    internal bool Decode(ReadOnlySpan<byte> packet)
    {
        var bits = new SparkBits(packet);
        if (bits.Read(17) != 1)
        {
            throw new InvalidDataException("FLV1 图像起始码错误。");
        }

        int version = bits.Read(5);
        if (version > 1)
        {
            throw new InvalidDataException("FLV1 版本不受支持。");
        }

        bits.Read(8);
        var (width, height) = bits.Read(3) switch
        {
            0 => (bits.Read(8), bits.Read(8)),
            1 => (bits.Read(16), bits.Read(16)),
            2 => (352, 288),
            3 => (176, 144),
            4 => (128, 96),
            5 => (320, 240),
            6 => (160, 120),
            _ => throw new InvalidDataException("FLV1 图像尺寸码无效。")
        };
        int type = bits.Read(2);
        bits.Read(1); // Deblocking is an optional display post-process, not part of prediction.
        int quant = bits.Read(5);
        if (type == 3 || quant == 0)
        {
            throw new InvalidDataException("FLV1 图像类型或量化参数无效。");
        }

        while (bits.Read(1) != 0)
        {
            bits.Read(8);
        }

        int columns = (width + 15) / 16;
        int rows = (height + 15) / 16;
        int count = columns * rows;
        if (count == 0 || count > 65536 || bits.Remaining < count * (type == 0 ? 51 : 1))
        {
            throw new InvalidDataException("FLV1 尺寸超限或宏块数据不足。");
        }

        if (type != 0 && (Width != width || Height != height))
        {
            throw new InvalidDataException("FLV1 预测帧缺少同尺寸参考帧。");
        }

        if (_work.Length != count * 384)
        {
            _work = new byte[count * 384];
        }

        int pitch = columns * 2 + 2;
        var vectors = new Vector[pitch * (rows * 2 + 1)];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                int mode;
                do
                {
                    mode = type == 0 ? bits.Symbol(SparkCodes.Intra) + 12 :
                        bits.Read(1) != 0 ? -1 : bits.Symbol(SparkCodes.Predicted);
                } while (mode == (type == 0 ? 20 : 24));

                int pattern = 0;
                bool intra = mode is >= 12 and < 20;
                int index = (2 * y + 1) * pitch + 2 * x + 1;
                if (mode >= 0)
                {
                    int luma = bits.Symbol(SparkCodes.Luma);
                    pattern = ((intra ? luma : 15 - luma) << 2) | (mode & 3);
                    int kind = mode >> 2;
                    if (kind is 1 or 4 or 5)
                    {
                        int delta = bits.Read(2) switch { 0 => -1, 1 => -2, 2 => 1, _ => 2 };
                        quant = Math.Clamp(quant + delta, 1, 31);
                    }

                    if (!intra)
                    {
                        ReadVectors(ref bits, vectors, index, pitch, y == 0, kind is 2 or 5);
                    }
                }

                int stride = columns * 16;
                int sumX = 0, sumY = 0;
                for (int b = 0; b < 4; b++)
                {
                    Vector mv = vectors[index + (b & 1) + (b >> 1) * pitch];
                    sumX += mv.X;
                    sumY += mv.Y;
                    Block
                    (
                        ref bits, version, quant, intra, (pattern & (32 >> b)) != 0, mv,
                        0, stride, width, height, x * 16 + (b & 1) * 8, y * 16 + (b >> 1) * 8
                    );
                }

                var chroma = new Vector(Chroma(sumX), Chroma(sumY));
                for (int c = 0; c < 2; c++)
                {
                    Block
                    (
                        ref bits, version, quant, intra, (pattern & (2 >> c)) != 0, chroma,
                        count * (256 + 64 * c), stride / 2, (width + 1) / 2, (height + 1) / 2, x * 8, y * 8
                    );
                }
            }
        }

        // Publish only after every block succeeded. Disposable P pictures never replace the reference.
        if (Pixels.Length != width * height * 4)
        {
            Pixels = new byte[width * height * 4];
        }

        ConvertPixels(width, height, columns * 16, count * 64);
        Width = width;
        Height = height;
        if (type != 2)
        {
            (_reference, _work) = (_work, _reference);
        }

        return true;
    }

    private static void ReadVectors(ref SparkBits bits, Vector[] grid, int i, int pitch, bool firstRow, bool four)
    {
        Vector left = grid[i - 1];
        Vector right = grid[i - pitch + 2];
        grid[i] = ReadVector(ref bits, firstRow ? left : Median(left, grid[i - pitch], right));
        if (!four)
        {
            grid[i + 1] = grid[i + pitch] = grid[i + pitch + 1] = grid[i];
            return;
        }

        grid[i + 1] = ReadVector(ref bits, firstRow ? grid[i] : Median(grid[i], grid[i - pitch + 1], right));
        grid[i + pitch] = ReadVector(ref bits, Median(grid[i + pitch - 1], grid[i], grid[i + 1]));
        grid[i + pitch + 1] = ReadVector(ref bits, Median(grid[i + pitch], grid[i], grid[i + 1]));
    }

    private static Vector Median(Vector a, Vector b, Vector c)
    {
        static int Mid(int x, int y, int z) => Math.Clamp(z, Math.Min(x, y), Math.Max(x, y));
        return new Vector(Mid(a.X, b.X, c.X), Mid(a.Y, b.Y, c.Y));
    }

    private static Vector ReadVector(ref SparkBits bits, Vector predictor) =>
        new(Component(ref bits, predictor.X), Component(ref bits, predictor.Y));

    private static int Component(ref SparkBits bits, int prediction)
    {
        int delta = bits.Symbol(SparkCodes.Motion);
        if (delta != 0 && bits.Read(1) != 0)
        {
            delta = -delta;
        }

        if (delta == 32)
        {
            throw new InvalidDataException("FLV1 运动矢量码无效。");
        }

        return ((prediction + delta + 32) & 63) - 32;
    }

    // H.263 Figure F.2: sixteenth-pel sum to chroma half-pels.
    private static int Chroma(int sum) => (sum >> 4) * 2 + ((sum & 15) switch { < 3 => 0, < 14 => 1, _ => 2 });

    private void Block
    (
        ref SparkBits bits, int version, int quant, bool intra, bool coded, Vector mv,
        int plane, int stride, int width, int height, int x, int y
    )
    {
        int dest = plane + y * stride + x;
        if (!intra)
        {
            Predict(plane, stride, width, height, x, y, mv);
            if (!coded)
            {
                return;
            }
        }

        int dc = 0;
        if (intra)
        {
            dc = bits.Read(8);
            if (dc is 0 or 128)
            {
                throw new InvalidDataException("FLV1 帧内直流系数无效。");
            }

            if (dc == 255)
            {
                dc = 128;
            }

            if (!coded)
            {
                for (int r = 0; r < 8; r++)
                {
                    _work.AsSpan(dest + r * stride, 8).Fill((byte)dc);
                }

                return;
            }
        }

        Span<int> coefficients = stackalloc int[64];
        coefficients.Clear();
        coefficients[0] = dc * 8;
        int position = intra ? 1 : 0;
        bool last;
        do
        {
            int symbol = bits.Symbol(SparkCodes.Coefficients);
            int level;
            if (symbol == SparkCodes.Escape)
            {
                int size = version == 0 ? 8 : bits.Read(1) == 0 ? 7 : 11;
                last = bits.Read(1) != 0;
                position += bits.Read(6);
                level = (bits.Read(size) << (32 - size)) >> (32 - size);
                if (level == 0 || (version == 0 && level == -128))
                {
                    throw new InvalidDataException("FLV1 转义系数无效。");
                }
            }
            else
            {
                last = symbol >= 1024;
                position += symbol & 63;
                level = (symbol >> 6) & 15;
                if (bits.Read(1) != 0)
                {
                    level = -level;
                }
            }

            if (position >= 64)
            {
                throw new InvalidDataException("FLV1 系数游程超出 8×8 块。");
            }

            int value = 2 * quant * level + Math.Sign(level) * ((quant - 1) | 1);
            coefficients[ZigZag[position++]] = Math.Clamp(value, -2048, 2047);
        } while (!last);

        Transform(coefficients, dest, stride, intra);
    }

    private void Predict(int plane, int stride, int width, int height, int x, int y, Vector mv)
    {
        int dest = plane + y * stride + x;
        if (mv == default)
        {
            for (int r = 0; r < 8; r++)
            {
                _reference.AsSpan(dest, 8).CopyTo(_work.AsSpan(dest, 8));
                dest += stride;
            }

            return;
        }

        int sx = x + (mv.X >> 1), sy = y + (mv.Y >> 1);
        for (int r = 0; r < 8; r++)
        {
            int top = plane + Math.Clamp(sy + r, 0, height - 1) * stride;
            int bottom = plane + Math.Clamp(sy + r + (mv.Y & 1), 0, height - 1) * stride;
            for (int c = 0; c < 8; c++)
            {
                int a = Math.Clamp(sx + c, 0, width - 1);
                int b = Math.Clamp(sx + c + (mv.X & 1), 0, width - 1);
                _work[dest + c] = (byte)((_reference[top + a] + _reference[top + b] +
                                          _reference[bottom + a] + _reference[bottom + b] + 2) >> 2);
            }

            dest += stride;
        }
    }

    private static ReadOnlySpan<byte> ZigZag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63
    ];

    private static readonly double[] Basis = CreateBasis();

    private static double[] CreateBasis()
    {
        var basis = new double[64];
        for (int x = 0; x < 8; x++)
        for (int k = 0; k < 8; k++)
        {
            basis[x * 8 + k] = k == 0 ? Math.Sqrt(0.125) : 0.5 * Math.Cos(Math.PI * (2 * x + 1) * k / 16);
        }

        return basis;
    }

    private void Transform(ReadOnlySpan<int> coefficients, int dest, int stride, bool intra)
    {
        Span<double> temp = stackalloc double[64];
        for (int row = 0; row < 8; row++)
        for (int x = 0; x < 8; x++)
        {
            double sum = 0;
            for (int k = 0; k < 8; k++)
            {
                sum += coefficients[row * 8 + k] * Basis[x * 8 + k];
            }

            temp[x * 8 + row] = sum;
        }

        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            double sum = 0;
            for (int k = 0; k < 8; k++)
            {
                sum += temp[x * 8 + k] * Basis[y * 8 + k];
            }

            int i = dest + y * stride + x;
            _work[i] = Clip((intra ? 0 : _work[i]) + (int)Math.Floor(sum + 0.5));
        }
    }

    private static byte Clip(int value) => (byte)Math.Clamp(value, 0, 255);

    private void ConvertPixels(int width, int height, int stride, int chromaSize)
    {
        int p = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int c = 4 * chromaSize + (y / 2) * (stride / 2) + x / 2;
            int u = _work[c] - 128, v = _work[c + chromaSize] - 128;
            int luma = 298 * (_work[y * stride + x] - 16) + 128;
            Pixels[p++] = Clip((luma + 516 * u) >> 8);
            Pixels[p++] = Clip((luma - 100 * u - 208 * v) >> 8);
            Pixels[p++] = Clip((luma + 409 * v) >> 8);
            Pixels[p++] = 255;
        }
    }
}
