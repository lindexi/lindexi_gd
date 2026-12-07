using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace FourierTokens;

internal readonly record struct TokenSampleKey(string Group, string Id, string Tokens, string Coefficients)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static TokenSampleKey From(PairSample sample)
    {
        var pair = DatasetSplit.GetKey(sample);
        return new TokenSampleKey(Hash(sample.GroupId), Hash(sample.Id), pair.Tokens, pair.Label);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));

    internal string At(int index) => index switch
    {
        0 => Group,
        1 => Id,
        2 => Tokens,
        3 => Coefficients,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}

internal sealed class TokenSplitKeys
{
    internal const int MaxKeysPerKind = 250_000;
    private static readonly string[] KeyNames = ["groupId", "id", "tokenIds", "coefficients"];
    private readonly Dictionary<string, TokenSampleKey> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string>[] _keys = [new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal)];

    internal void Add(TokenSampleKey key, TokenSplitKeys? prior = null)
    {
        for (int i = 0; i < _keys.Length; i++)
        {
            if (prior?._keys[i].Contains(key.At(i)) == true)
            {
                throw Overlap("训练集与验证集", i);
            }
        }

        if (_ids.TryGetValue(key.Id, out var previous))
        {
            if (previous != key)
            {
                throw new InvalidDataException("同一清单内相同 id 对应不同分组、token 或系数。");
            }

            return;
        }

        if (_ids.Count == MaxKeysPerKind)
        {
            throw new InvalidDataException("清单的唯一 id 数超过训练模型支持的上限。");
        }

        _ids.Add(key.Id, key);
        for (int i = 0; i < _keys.Length; i++)
        {
            _keys[i].Add(key.At(i));
        }
    }

    internal string[][] Combine(TokenSplitKeys other)
    {
        var combined = new string[_keys.Length][];
        for (int i = 0; i < combined.Length; i++)
        {
            int count = _keys[i].Count + other._keys[i].Count;
            if (count > MaxKeysPerKind)
            {
                throw new InvalidDataException("训练和验证清单的排除指纹数超过模型支持的上限。");
            }

            var keys = new string[count];
            _keys[i].CopyTo(keys);
            other._keys[i].CopyTo(keys, _keys[i].Count);
            Array.Sort(keys, StringComparer.Ordinal);
            combined[i] = keys;
        }

        return combined;
    }

    internal static InvalidDataException Overlap(string splits, int index) => new($"{splits}存在重叠指纹：{KeyNames[index]}。");
}

internal sealed class TokenSampleExclusions(byte[][] tables)
{
    private const int Kinds = 4;
    private const int DigestSize = SHA256.HashSizeInBytes;

    internal void RejectOverlap(TokenSampleKey key)
    {
        Span<byte> digest = stackalloc byte[DigestSize];
        for (int i = 0; i < Kinds; i++)
        {
            Decode(key.At(i), digest);
            byte[] table = tables[i];
            int lo = 0, hi = table.Length / DigestSize - 1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                int order = digest.SequenceCompareTo(table.AsSpan(mid * DigestSize, DigestSize));
                if (order == 0)
                {
                    throw TokenSplitKeys.Overlap("测试集与训练集或验证集", i);
                }

                if (order < 0) hi = mid - 1;
                else lo = mid + 1;
            }
        }
    }

    internal static void Write(BinaryWriter writer, string[][] keys, CancellationToken cancellationToken)
    {
        Span<byte> digest = stackalloc byte[DigestSize];
        foreach (string[] table in keys)
        {
            writer.Write(table.Length);
            foreach (string key in table)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Decode(key, digest);
                writer.Write(digest);
            }
        }
    }

    internal static TokenSampleExclusions Read(BinaryReader reader, CancellationToken cancellationToken, string[][]? expected = null)
    {
        var tables = new byte[Kinds][];
        Span<byte> scratch = stackalloc byte[DigestSize];
        Span<byte> expectedDigest = stackalloc byte[DigestSize];
        var stream = reader.BaseStream;
        for (int kind = 0; kind < Kinds; kind++)
        {
            int count = reader.ReadInt32();
            if (count is <= 0 or > TokenSplitKeys.MaxKeysPerKind || stream.Length - stream.Position < (long)count * DigestSize
                || (expected is not null && count != expected[kind].Length))
            {
                throw new InvalidDataException("模型排除指纹数量或长度无效。");
            }

            byte[] table = expected is null ? new byte[count * DigestSize] : [];
            tables[kind] = table;
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expected is null)
                {
                    var entry = table.AsSpan(i * DigestSize, DigestSize);
                    stream.ReadExactly(entry);
                    if (i > 0 && table.AsSpan((i - 1) * DigestSize, DigestSize).SequenceCompareTo(entry) >= 0)
                    {
                        throw new InvalidDataException("模型排除指纹未排序或重复。");
                    }
                }
                else
                {
                    stream.ReadExactly(scratch);
                    Decode(expected[kind][i], expectedDigest);
                    if (!scratch.SequenceEqual(expectedDigest))
                    {
                        throw new InvalidDataException("检查点的排除指纹与训练及验证数据不匹配。");
                    }
                }
            }
        }

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("模型排除指纹存在多余数据。");
        }

        return new TokenSampleExclusions(tables);
    }

    private static void Decode(string hex, Span<byte> digest)
    {
        if (Convert.FromHexString(hex.AsSpan(), digest, out _, out int written) != System.Buffers.OperationStatus.Done || written != DigestSize)
        {
            throw new InvalidDataException("模型排除指纹无效。");
        }
    }
}
