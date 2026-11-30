using System;
using System.IO;
using System.Numerics;
using System.Threading;

namespace FourierContour;

/// <summary>在 CPU 上将 32×32 前景强度回归为八阶傅里叶轮廓系数。</summary>
public sealed class ContourModel
{
    private const int FileSignature = 0x544E4346; // FCNT
    private const int FileVersion = 1;
    private const int PooledSide = ContourData.Side / 2;
    internal const int InputCount = PooledSide * PooledSide;
    internal const int HiddenCount = 48;
    internal const int OutputCount = 2 + 4 * ContourData.Order;
    internal const int HiddenBiasOffset = HiddenCount * InputCount;
    internal const int OutputWeightOffset = HiddenBiasOffset + HiddenCount;
    internal const int OutputBiasOffset = OutputWeightOffset + OutputCount * HiddenCount;
    internal const int ParameterCount = OutputBiasOffset + OutputCount;

    private readonly float[] _parameters;

    internal ContourModel(float[] parameters) => _parameters = parameters;

    /// <summary>预测可以直接交给 <see cref="ContourData.Decode"/> 的轮廓系数。</summary>
    public float[] Predict(float[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        Span<float> input = stackalloc float[InputCount];
        Span<float> hidden = stackalloc float[HiddenCount];
        var output = new float[OutputCount];
        PrepareInput(pixels, input);
        Forward(input, hidden, output);
        foreach (float coefficient in output)
        {
            if (!float.IsFinite(coefficient))
            {
                throw new InvalidOperationException("模型产生了非有限系数。");
            }
        }

        return output;
    }

    /// <summary>读取并校验版本、网络维度及模型参数。</summary>
    public static ContourModel Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        const int headerSize = 6 * sizeof(int);
        if (stream.Length != headerSize + ParameterCount * sizeof(float) ||
            reader.ReadInt32() != FileSignature || reader.ReadInt32() != FileVersion ||
            reader.ReadInt32() != ContourData.Side || reader.ReadInt32() != InputCount ||
            reader.ReadInt32() != HiddenCount || reader.ReadInt32() != OutputCount)
        {
            throw new InvalidDataException("轮廓模型的文件格式、版本或网络维度不匹配。");
        }

        var parameters = new float[ParameterCount];
        for (int i = 0; i < parameters.Length; i++)
        {
            float value = reader.ReadSingle();
            if (!float.IsFinite(value))
            {
                throw new InvalidDataException("轮廓模型包含非有限参数。");
            }

            parameters[i] = value;
        }

        return new ContourModel(parameters);
    }

    /// <summary>将模型保存到指定路径；完整写入后才替换已有文件。</summary>
    public void Save(string path) => Save(path, CancellationToken.None);

    internal void Save(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        string destination = Path.GetFullPath(path);
        string directory = Directory.GetParent(destination)?.FullName
            ?? throw new ArgumentException("必须指定模型文件路径。", nameof(path));
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, $".contour-{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FileSignature);
                writer.Write(FileVersion);
                writer.Write(ContourData.Side);
                writer.Write(InputCount);
                writer.Write(HiddenCount);
                writer.Write(OutputCount);
                foreach (float value in _parameters)
                {
                    if (!float.IsFinite(value))
                    {
                        throw new InvalidOperationException("不能保存包含非有限参数的模型。");
                    }

                    writer.Write(value);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    internal static void PrepareInput(float[] pixels, Span<float> input)
    {
        const int side = ContourData.Side;
        if (pixels.Length != side * side)
        {
            throw new ArgumentException("输入必须包含 32×32 个像素。", nameof(pixels));
        }

        foreach (float pixel in pixels)
        {
            if (!float.IsFinite(pixel) || pixel < 0 || pixel > 1)
            {
                throw new ArgumentException("像素强度必须为 [0, 1] 内的有限数。", nameof(pixels));
            }
        }

        for (int y = 0; y < PooledSide; y++)
        {
            for (int x = 0; x < PooledSide; x++)
            {
                int index = 2 * (y * side + x);
                float a = pixels[index];
                float b = pixels[index + 1];
                float c = pixels[index + side];
                float d = pixels[index + side + 1];
                // 最大池化保留细线，平均池化保留局部覆盖率。
                input[y * PooledSide + x] = 0.5f * MathF.Max(MathF.Max(a, b), MathF.Max(c, d)) +
                    0.125f * (a + b + c + d);
            }
        }
    }

    internal void Forward(ReadOnlySpan<float> input, Span<float> hidden, Span<float> output)
    {
        for (int h = 0; h < HiddenCount; h++)
        {
            float sum = _parameters[HiddenBiasOffset + h] + Dot(input, h * InputCount);
            hidden[h] = MathF.Tanh(sum);
        }

        for (int o = 0; o < OutputCount; o++)
        {
            output[o] = _parameters[OutputBiasOffset + o] + Dot(hidden, OutputWeightOffset + o * HiddenCount);
        }
    }

    private float Dot(ReadOnlySpan<float> values, int offset)
    {
        int i = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var accumulator = Vector<float>.Zero;
            int width = Vector<float>.Count;
            for (; i <= values.Length - width; i += width)
            {
                accumulator += new Vector<float>(values.Slice(i, width)) * new Vector<float>(_parameters, offset + i);
            }

            sum = Vector.Sum(accumulator);
        }

        for (; i < values.Length; i++)
        {
            sum += values[i] * _parameters[offset + i];
        }

        return sum;
    }
}
