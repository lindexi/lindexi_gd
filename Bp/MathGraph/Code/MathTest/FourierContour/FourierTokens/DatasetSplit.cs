using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FourierTokens;

internal sealed record DatasetSplitStatistics(int GeometryGroups, int IndependentGroups, int UniquePairs,
    int[] GroupsBySplit, int[] SamplesBySplit);

internal static class DatasetSplit
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static void Split(string input, string outputDirectory, int seed) => Split(input, outputDirectory, seed, out _);

    internal static void Split(string input, string outputDirectory, int seed, out DatasetSplitStatistics? statistics)
    {
        statistics = null;
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        input = PairManifestPath.GetFullPath(input);
        outputDirectory = PairManifestPath.GetFullPath(outputDirectory);
        string[] outputs = [Path.Combine(outputDirectory, "train.jsonl"), Path.Combine(outputDirectory, "validation.jsonl"),
            Path.Combine(outputDirectory, "test.jsonl")];
        if (Array.Exists(outputs, path => string.Equals(path, input, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("The input manifest must not be one of the output files.", nameof(input));
        }

        var groups = new Dictionary<string, Component>(StringComparer.Ordinal);
        var ids = new Dictionary<string, (Component Group, PairKey Key)>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, Component>(StringComparer.Ordinal);
        var labels = new Dictionary<string, Component>(StringComparer.Ordinal);
        var pairs = new HashSet<PairKey>();
        var retained = new List<Component>();

        // Resolve image labels once and spool canonical rows; only IDs, digests and group links stay in memory.
        using var spool = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        using (var writer = new StreamWriter(spool, Utf8, bufferSize: 64 * 1024, leaveOpen: true))
        {
            foreach (var sample in PairData.ReadForSplit(input))
            {
                var key = GetKey(sample);
                if (!groups.TryGetValue(sample.GroupId, out var group))
                {
                    group = new Component(sample.GroupId);
                    groups.Add(sample.GroupId, group);
                }

                if (!ids.TryAdd(sample.Id, (group, key)))
                {
                    var previous = ids[sample.Id];
                    if (previous.Group != group || previous.Key != key)
                    {
                        throw new InvalidDataException($"'{input}': conflicting records for id '{sample.Id}'.");
                    }

                    continue;
                }

                // Ambiguous mappings are retained, but all their links participate in the same component.
                Link(tokens, key.Tokens, group);
                Link(labels, key.Label, group);
                if (pairs.Add(key))
                {
                    PairData.WriteLine(writer, sample);
                    retained.Add(group);
                }
            }
        }

        var components = groups.Values.Where(static group => group.Root == group)
            .OrderBy(group => Rank(seed, group.Key), StringComparer.Ordinal)
            .ThenBy(static group => group.Key, StringComparer.Ordinal)
            .ToArray();
        int[] groupCounts = new int[3];
        int[] sampleCounts = new int[3];
        statistics = new(groups.Count, components.Length, pairs.Count, groupCounts, sampleCounts);
        if (components.Length < 3)
        {
            throw new InvalidDataException($"'{input}': at least three independent groups are required after deduplication; found {components.Length}.");
        }

        int holdoutCount = Math.Max(1, components.Length / 10);
        int trainCount = components.Length - 2 * holdoutCount;
        for (int i = 0; i < components.Length; i++)
        {
            int split = i < trainCount ? 0 : i < trainCount + holdoutCount ? 1 : 2;
            components[i].Split = split;
            groupCounts[split]++;
        }

        foreach (string output in outputs)
        {
            PairManifestPath.Validate(output, directory: false, allowMissing: true);
        }

        Directory.CreateDirectory(outputDirectory);
        spool.Position = 0;
        using var reader = new StreamReader(spool, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);
        using var train = new StreamWriter(outputs[0], append: false, Utf8) { NewLine = "\n" };
        using var validation = new StreamWriter(outputs[1], append: false, Utf8) { NewLine = "\n" };
        using var test = new StreamWriter(outputs[2], append: false, Utf8) { NewLine = "\n" };
        StreamWriter[] writers = [train, validation, test];
        foreach (var group in retained)
        {
            string line = reader.ReadLine() ?? throw new InvalidDataException("The split spool ended before all retained records were read.");
            int split = group.Root.Split;
            writers[split].WriteLine(line);
            sampleCounts[split]++;
        }
    }

    private static void Link(Dictionary<string, Component> index, string key, Component group)
    {
        if (index.TryGetValue(key, out var previous))
        {
            Component.Union(group, previous);
        }
        else
        {
            index.Add(key, group);
        }
    }

    private static string Rank(int seed, string groupId)
    {
        byte[] bytes = new byte[sizeof(int) + Utf8.GetByteCount(groupId)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, seed);
        Utf8.GetBytes(groupId.AsSpan(), bytes.AsSpan(sizeof(int)));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static PairKey GetKey(PairSample sample)
    {
        Span<byte> label = stackalloc byte[sample.Coefficients.Length * sizeof(float)];
        for (int i = 0; i < sample.Coefficients.Length; i++)
        {
            float coefficient = sample.Coefficients[i];
            BinaryPrimitives.WriteSingleLittleEndian(label[(i * sizeof(float))..], coefficient == 0 ? 0f : coefficient);
        }

        // All supported Windows architectures use little-endian Int32 token IDs.
        return new PairKey(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(sample.TokenIds.AsSpan()))),
            Convert.ToHexString(SHA256.HashData(label)));
    }

    internal readonly record struct PairKey(string Tokens, string Label);

    private sealed class Component(string key)
    {
        private Component? _parent;
        private int _size = 1;
        public string Key { get; private set; } = key;
        public int Split { get; set; }

        public Component Root
        {
            get
            {
                var root = this;
                while (root._parent is { } parent)
                {
                    root = parent;
                }

                var node = this;
                while (node._parent is { } next && next != root)
                {
                    node._parent = root;
                    node = next;
                }

                return root;
            }
        }

        public static void Union(Component left, Component right)
        {
            left = left.Root;
            right = right.Root;
            if (left == right)
            {
                return;
            }

            if (left._size < right._size)
            {
                (left, right) = (right, left);
            }

            right._parent = left;
            left._size += right._size;
            if (string.CompareOrdinal(right.Key, left.Key) < 0)
            {
                left.Key = right.Key;
            }
        }
    }
}
