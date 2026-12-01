using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FourierContour;

public sealed partial class TrainingSession
{
    private const long PixelCacheBytes = 64L * 1024 * 1024;
    private const long PreparedCacheBytes = 32L * 1024 * 1024;

    private sealed record DatasetImage(string Path, float[] Label, string Fingerprint, NetworkImage? Pixels, Sample? Prepared);

    private static (IReadOnlyList<DatasetImage> Training, IReadOnlyList<DatasetImage> Validation,
        HashSet<string> Paths, Original Preview) ReadDataset(string assetsDirectory, string? validationDirectory,
        string? modelPath, int maxInputSide, TrainingRandom random, CancellationToken cancellationToken)
    {
        string trainingRoot = Path.GetFullPath(assetsDirectory);
        string? validationRoot = null;
        if (validationDirectory is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(validationDirectory);
            validationRoot = Path.GetFullPath(validationDirectory);
            if (StringComparer.OrdinalIgnoreCase.Equals(ResolveDirectoryPath(trainingRoot), ResolveDirectoryPath(validationRoot)))
            {
                throw new ArgumentException("验证目录不能与训练目录相同。", nameof(validationDirectory));
            }
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        modelPath = modelPath is null ? null : ResolveParentPath(Path.GetFullPath(modelPath));
        string? modelTarget = modelPath is null ? null : ResolveImagePath(modelPath);
        long pixelBudget = PixelCacheBytes;
        long preparedBudget = PreparedCacheBytes;
        Original? preview = null;
        var originals = ReadDirectory(trainingRoot, cachePixels: true);
        if (validationRoot is not null)
        {
            if (originals.Length == 0)
            {
                throw new InvalidDataException("训练目录至少需要一张图片。");
            }

            // 训练优先：跨目录副本不得进入验证集，也不能从训练集中移除。
            var validation = ReadDirectory(validationRoot, cachePixels: false);
            if (validation.Length == 0)
            {
                throw new InvalidDataException("验证目录至少需要一张与训练图片不同的图片。");
            }

            return (originals, validation, paths, preview!);
        }

        if (originals.Length < 2)
        {
            throw new InvalidDataException("至少需要两张预处理后不同的图片，才能自动划分训练集和验证集。");
        }

        random.Shuffle(originals.AsSpan());
        int validationCount = Math.Max(1, originals.Length / 5);
        return (new ArraySegment<DatasetImage>(originals, validationCount, originals.Length - validationCount),
            new ArraySegment<DatasetImage>(originals, 0, validationCount), paths, preview!);

        DatasetImage[] ReadDirectory(string directory, bool cachePixels)
        {
            string directoryTarget = ResolveDirectoryPath(directory);
            var files = new List<string>();
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Path.GetExtension(file).ToUpperInvariant() is ".PNG" or ".JPG" or ".JPEG" or ".BMP" or ".GIF" or ".TIF" or ".TIFF")
                {
                    files.Add(file);
                }
            }

            files.Sort(StringComparer.Ordinal);
            var images = new List<DatasetImage>(files.Count);
            foreach (string path in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string normalizedPath = Path.Combine(directoryTarget, Path.GetFileName(path));
                string target = ResolveImagePath(normalizedPath);
                EnsureDistinctModelPath(modelPath, normalizedPath);
                EnsureDistinctModelPath(modelPath, target);
                EnsureDistinctModelPath(modelTarget, path);
                EnsureDistinctModelPath(modelTarget, target);
                paths.Add(normalizedPath);
                paths.Add(target);

                var image = ContourData.ReadNetworkImage(target, maxInputSide);
                string fingerprint = Fingerprint(image);
                if (!fingerprints.Add(fingerprint))
                {
                    continue;
                }

                var label = ContourData.ReadLabel(target);
                if (label.Length != ContourModel.OutputCount || label.Any(value => !float.IsFinite(value)))
                {
                    throw new InvalidDataException("训练数据包含无效的傅里叶系数。");
                }

                preview ??= new Original(path, image);
                long bytes = (long)image.Pixels.Length * sizeof(float);
                NetworkImage? pixels = null;
                if (cachePixels && bytes <= pixelBudget)
                {
                    pixelBudget -= bytes;
                    pixels = image;
                }

                Sample? prepared = null;
                if (preparedBudget > 0)
                {
                    var sample = CreateSample(image.Pixels, image.Width, image.Height, label);
                    bytes = (long)sample.Input.Length * sizeof(float);
                    if (bytes <= preparedBudget)
                    {
                        preparedBudget -= bytes;
                        prepared = sample;
                    }
                    else
                    {
                        preparedBudget = 0;
                    }
                }

                images.Add(new DatasetImage(target, label, fingerprint, pixels, prepared));
            }

            return images.ToArray();
        }
    }

    private static string Fingerprint(NetworkImage image)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<int> dimensions = [image.Width, image.Height];
        hash.AppendData(MemoryMarshal.AsBytes(dimensions));
        hash.AppendData(MemoryMarshal.AsBytes(image.Pixels.AsSpan()));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static NetworkImage LoadPixels(DatasetImage original, int maxInputSide)
    {
        if (original.Pixels is not null)
        {
            return original.Pixels;
        }

        var image = ContourData.ReadNetworkImage(original.Path, maxInputSide);
        if (Fingerprint(image) != original.Fingerprint)
        {
            throw new InvalidDataException("输入图片在训练会话期间已更改。");
        }

        return image;
    }

    private static string ResolveParentPath(string path) => Path.GetDirectoryName(path) is { } directory
        ? Path.Combine(ResolveDirectoryPath(directory), Path.GetFileName(path))
        : path;

    private static string ResolveDirectoryPath(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        string normalized = ResolveParentPath(path);
        if (Path.GetPathRoot(normalized) == normalized)
        {
            return normalized;
        }

        return ResolveLink(new DirectoryInfo(normalized));
    }

    private static string ResolveImagePath(string path) => ResolveLink(new FileInfo(path));

    private static string ResolveLink(FileSystemInfo entry)
    {
        var attributes = entry.Attributes;
        return attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.ReparsePoint) &&
            entry.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? ResolveParentPath(target.FullName) : entry.FullName;
    }
}

