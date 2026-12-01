using System;
using System.IO;
using System.Threading;

namespace FourierContour;

/// <summary>在 CPU 上将图像前景强度回归为 24 阶傅里叶轮廓系数。</summary>
public sealed class ContourModel
{
    private const int FileSignature = 0x544E4346; // FCNT
    private const int FileVersion = 4;
    private const int FileSize = 9 * sizeof(int) + ConvEncoder.ParameterCount * sizeof(float);
    internal const int MinNetworkSide = 32;
    internal const int MaxNetworkSide = 1024;
    internal const int OutputCount = 2 + 4 * ContourData.Order;

    private readonly float[] _parameters;

    private ContourModel(float[] parameters, int maxInputSide)
    {
        _parameters = parameters;
        MaxInputSide = maxInputSide;
    }

    /// <summary>图像输入的最长边上限。</summary>
    public int MaxInputSide { get; }

    internal static ContourModel CreateConvolutional(float[] parameters, int maxInputSide)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxInputSide, MinNetworkSide);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxInputSide, MaxNetworkSide);
        if (parameters.Length != ConvEncoder.ParameterCount)
        {
            throw new ArgumentException("卷积模型参数数量与配置不一致。", nameof(parameters));
        }

        return new ContourModel(parameters, maxInputSide);
    }

    internal ContourModel CreateSnapshot() => new((float[])_parameters.Clone(), MaxInputSide);

    /// <summary>按模型的最长边上限读取图像并预测轮廓系数。</summary>
    public float[] PredictImage(string path) => Predict(ContourData.ReadNetworkImage(path, MaxInputSide));

    /// <summary>用卷积模型预测预处理图像的轮廓系数；图像最长边不能超过 <see cref="MaxInputSide"/>。</summary>
    public float[] Predict(NetworkImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (Math.Max(image.Width, image.Height) > MaxInputSide)
        {
            throw new ArgumentException("图像最长边超过模型配置的上限。", nameof(image));
        }

        var output = new float[OutputCount];
        ConvEncoder.Forward(_parameters, ConvEncoder.Prepare(image.Pixels, image.Width, image.Height), output);
        foreach (float coefficient in output)
        {
            if (!float.IsFinite(coefficient))
            {
                throw new InvalidOperationException("模型产生了非有限系数。");
            }
        }

        return output;
    }

    /// <summary>读取 v4 模型并校验文件大小、网络维度及模型参数。</summary>
    public static ContourModel Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        const string invalidFormat = "轮廓模型的文件格式、版本或网络维度不匹配。";
        if (stream.Length != FileSize || reader.ReadInt32() != FileSignature || reader.ReadInt32() != FileVersion)
        {
            throw new InvalidDataException(invalidFormat);
        }

        int maxInputSide = reader.ReadInt32();
        if (maxInputSide is < MinNetworkSide or > MaxNetworkSide ||
            reader.ReadInt32() != ConvEncoder.GridSide || reader.ReadInt32() != ConvEncoder.ChannelCount ||
            reader.ReadInt32() != OutputCount || reader.ReadInt32() != ConvEncoder.KernelSide ||
            reader.ReadInt32() != ConvEncoder.CoarseSide || reader.ReadInt32() != ConvEncoder.ParameterCount)
        {
            throw new InvalidDataException(invalidFormat);
        }

        var parameters = new float[ConvEncoder.ParameterCount];
        for (int i = 0; i < parameters.Length; i++)
        {
            float value = reader.ReadSingle();
            if (!float.IsFinite(value))
            {
                throw new InvalidDataException("轮廓模型包含非有限参数。");
            }

            parameters[i] = value;
        }

        return new ContourModel(parameters, maxInputSide);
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
        bool committed = false;
        try
        {
            using (stream)
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FileSignature);
                writer.Write(FileVersion);
                writer.Write(MaxInputSide);
                writer.Write(ConvEncoder.GridSide);
                writer.Write(ConvEncoder.ChannelCount);
                writer.Write(OutputCount);
                writer.Write(ConvEncoder.KernelSide);
                writer.Write(ConvEncoder.CoarseSide);
                writer.Write(ConvEncoder.ParameterCount);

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
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
