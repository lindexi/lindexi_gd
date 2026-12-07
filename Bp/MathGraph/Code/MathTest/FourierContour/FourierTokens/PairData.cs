using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourierContour;

namespace FourierTokens;

internal sealed record PairSample(string Id, string GroupId, int[] TokenIds, float[] Coefficients)
{
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal JsonElement Source { get; init; }
}

internal static class PairData
{
    internal const int MaxLineBytes = 256 * 1024;
    internal const int MaxTokenCount = 1024;
    internal const int MaxContourPixels = 16 * 1024 * 1024;
    private const float MaxCoefficientMagnitude = 2f;
    private const int CoefficientCount = 2 + 4 * ContourData.Order;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };
    private static readonly JsonSerializerOptions WriteOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IEnumerable<PairSample> Read(string path, int vocabSize, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vocabSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        return ReadCore(PairManifestPath.GetFullPath(path), vocabSize, Math.Min(maxLength, MaxTokenCount));
    }

    internal static IEnumerable<PairSample> ReadForSplit(string fullPath) => ReadCore(fullPath, null, MaxTokenCount);

    internal static void WriteLine(TextWriter writer, PairSample sample)
    {
        string line = JsonSerializer.Serialize(sample, WriteOptions);
        if (Utf8.GetByteCount(line) > MaxLineBytes)
        {
            throw new InvalidDataException($"Pair '{sample.Id}' exceeds the {MaxLineBytes}-byte line limit after serialization.");
        }

        writer.WriteLine(line);
    }

    private static IEnumerable<PairSample> ReadCore(string path, int? vocabSize, int maxLength)
    {
        PairManifestPath.Validate(path, directory: false);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
        byte[] buffer = new byte[16 * 1024];
        byte[] line = new byte[MaxLineBytes];
        int start = 0, end = 0;
        string directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("Expected a manifest file path.", nameof(path));
        long lineNumber = 0;
        while (true)
        {
            lineNumber++;
            PairSample sample;
            try
            {
                int length = ReadLine(stream, buffer, line, ref start, ref end);
                if (length < 0)
                {
                    yield break;
                }

                int offset = lineNumber == 1 && line.AsSpan(0, length).StartsWith("\uFEFF"u8) ? 3 : 0;
                sample = Parse(line.AsMemory(offset, length - offset), directory, vocabSize, maxLength);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException($"'{path}', line {lineNumber}: manifest is not valid UTF-8.", ex);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException
                or ArgumentException or UnauthorizedAccessException or FormatException or NotSupportedException)
            {
                throw new InvalidDataException($"'{path}', line {lineNumber}: {ex.Message}", ex);
            }

            yield return sample;
        }
    }

    private static int ReadLine(Stream stream, byte[] buffer, byte[] line, ref int start, ref int end)
    {
        int length = 0;
        while (true)
        {
            if (start == end)
            {
                start = 0;
                end = stream.Read(buffer);
                if (end == 0)
                {
                    return length == 0 ? -1 : length;
                }
            }

            var available = buffer.AsSpan(start, end - start);
            int newline = available.IndexOf((byte)'\n');
            int count = newline < 0 ? available.Length : newline;
            if (count > line.Length - length)
            {
                throw new InvalidDataException($"Manifest line exceeds the {MaxLineBytes}-byte limit.");
            }

            available[..count].CopyTo(line.AsSpan(length));
            length += count;
            start += count;
            if (newline >= 0)
            {
                start++;
                return length;
            }
        }
    }

    private static PairSample Parse(ReadOnlyMemory<byte> line, string directory, int? vocabSize, int maxLength)
    {
        _ = Utf8.GetCharCount(line.Span);
        using var document = JsonDocument.Parse(line, ReadOptions);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected a JSON object.");
        }

        string id = ReadRequiredString(root, "id");
        string groupId = ReadRequiredString(root, "groupId");
        if (!root.TryGetProperty("tokenIds", out var tokens) || tokens.ValueKind != JsonValueKind.Array || tokens.GetArrayLength() == 0)
        {
            throw new InvalidDataException("'tokenIds' must be a nonempty array.");
        }

        if (tokens.GetArrayLength() > maxLength)
        {
            throw new InvalidDataException($"'tokenIds' exceeds maxLength ({maxLength}); records are never truncated.");
        }

        int[] tokenIds = new int[tokens.GetArrayLength()];
        int index = 0;
        foreach (var token in tokens.EnumerateArray())
        {
            if (token.ValueKind != JsonValueKind.Number || !token.TryGetInt32(out int value) || value < 0 || value >= vocabSize)
            {
                throw new InvalidDataException(vocabSize.HasValue
                    ? $"'tokenIds[{index}]' must be an integer in [0, {vocabSize})."
                    : $"'tokenIds[{index}]' must be a nonnegative Int32.");
            }

            tokenIds[index++] = value;
        }

        bool hasCoefficients = root.TryGetProperty("coefficients", out var label);
        bool hasImage = root.TryGetProperty("contourImage", out _);
        if (hasCoefficients == hasImage)
        {
            throw new InvalidDataException("Specify exactly one of 'coefficients' and 'contourImage'.");
        }

        float[] coefficients;
        if (hasImage)
        {
            string image = PairManifestPath.GetFullPath(ReadRequiredString(root, "contourImage"), directory);
            PairManifestPath.Validate(image, directory: false);
            coefficients = ContourData.ReadLabel(image, MaxContourPixels);
        }
        else
        {
            if (label.ValueKind != JsonValueKind.Array || label.GetArrayLength() != CoefficientCount)
            {
                throw new InvalidDataException($"'coefficients' must contain {CoefficientCount} finite numbers.");
            }

            coefficients = new float[CoefficientCount];
            index = 0;
            foreach (var coefficient in label.EnumerateArray())
            {
                if (coefficient.ValueKind != JsonValueKind.Number || !coefficient.TryGetSingle(out float value))
                {
                    throw new InvalidDataException($"'coefficients[{index}]' must be a number.");
                }

                coefficients[index++] = value;
            }
        }

        if (coefficients.Length != CoefficientCount || Array.Exists(coefficients, static value => !(Math.Abs(value) <= MaxCoefficientMagnitude)))
        {
            throw new InvalidDataException($"Expected {CoefficientCount} finite coefficients in [-{MaxCoefficientMagnitude}, {MaxCoefficientMagnitude}].");
        }

        if (root.TryGetProperty("source", out var source) && source.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("'source' must be an object when present.");
        }

        return new PairSample(id, groupId, tokenIds, coefficients)
        {
            Source = source.ValueKind == JsonValueKind.Object ? source.Clone() : default
        };
    }

    private static string ReadRequiredString(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String &&
            element.GetString() is { } value && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        throw new InvalidDataException($"'{name}' must be a nonempty string.");
    }
}
