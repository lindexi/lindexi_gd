using System.IO;
using System.Text.Json;

namespace FourierLab;

internal static class PredictionFile
{
    private const int MaxBytes = 64 * 1024;

    internal static async Task<float[]> ReadAsync(string path, int coefficientCount, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxBytes)
        {
            throw new InvalidDataException(LabText.Get("FileTooLarge"));
        }

        var bytes = new byte[MaxBytes + 1];
        int length = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false,
            cancellationToken).ConfigureAwait(false);
        if (length > MaxBytes)
        {
            throw new InvalidDataException(LabText.Get("FileTooLarge"));
        }

        int start = bytes.AsSpan(0, length).StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
        using var document = JsonDocument.Parse(bytes.AsMemory(start, length - start), new JsonDocumentOptions { MaxDepth = 4 });
        return ReadCoefficients(document.RootElement, coefficientCount);
    }

    private static float[] ReadCoefficients(JsonElement root, int coefficientCount)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw InvalidFormat();
        }

        JsonElement coefficients = default;
        bool hasFormula = false;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (property.NameEquals("coefficients") && coefficients.ValueKind == JsonValueKind.Undefined)
            {
                coefficients = property.Value;
            }
            else if (property.NameEquals("formula") && !hasFormula && property.Value.ValueKind == JsonValueKind.String)
            {
                hasFormula = true;
            }
            else
            {
                throw InvalidFormat();
            }
        }

        if (!hasFormula || coefficients.ValueKind != JsonValueKind.Array || coefficients.GetArrayLength() != coefficientCount)
        {
            throw InvalidFormat();
        }

        var values = new float[coefficientCount];
        int index = 0;
        foreach (JsonElement value in coefficients.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out float coefficient) || !float.IsFinite(coefficient))
            {
                throw InvalidFormat();
            }

            values[index++] = coefficient;
        }

        return values;
    }

    private static InvalidDataException InvalidFormat() => new(LabText.Get("InvalidFormat"));
}
