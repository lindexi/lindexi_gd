using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace FourierTokens;

internal sealed class TokenTrainingSamples : IDisposable
{
    private const int LengthBucketWidth = 8;
    private readonly FileStream _stream;
    private readonly BinaryReader _reader;
    private readonly List<(long Offset, int Length)> _index = [];
    internal TokenSplitKeys Keys { get; } = new();

    private TokenTrainingSamples(string scratchDirectory)
    {
        string path = Path.Combine(scratchDirectory, $".samples-{Guid.NewGuid():N}.tmp");
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.DeleteOnClose | FileOptions.RandomAccess);
        _reader = new BinaryReader(_stream);
    }

    internal int Count => _index.Count;
    internal float[] Mean { get; } = new float[TokenContourModel.CoefficientCount];
    internal byte[] Fingerprint { get; private set; } = [];

    internal static TokenTrainingSamples Snapshot(string path, string scratchDirectory, int vocabularySize, int maxLength,
        bool computeMean, CancellationToken cancellationToken, TokenSplitKeys? prior = null)
    {
        var snapshot = new TokenTrainingSamples(scratchDirectory);
        bool complete = false;
        try
        {
            using var writer = new BinaryWriter(snapshot._stream, Encoding.UTF8, leaveOpen: true);
            var sums = new double[TokenContourModel.CoefficientCount];
            foreach (var sample in PairData.Read(path, vocabularySize, maxLength))
            {
                cancellationToken.ThrowIfCancellationRequested();
                snapshot.Keys.Add(TokenSampleKey.From(sample), prior);
                long offset = snapshot._stream.Position;
                writer.Write(sample.Id);
                writer.Write(sample.GroupId);
                snapshot._index.Add((offset, sample.TokenIds.Length));
                writer.Write(sample.TokenIds.Length);
                foreach (int token in sample.TokenIds)
                {
                    writer.Write(token);
                }

                for (int i = 0; i < sample.Coefficients.Length; i++)
                {
                    float coefficient = sample.Coefficients[i];
                    writer.Write(coefficient);
                    if (computeMean)
                    {
                        sums[i] += coefficient;
                    }
                }
            }

            if (snapshot.Count == 0)
            {
                throw new InvalidDataException($"配对清单为空：{path}");
            }

            if (computeMean)
            {
                for (int i = 0; i < sums.Length; i++)
                {
                    snapshot.Mean[i] = (float)(sums[i] / snapshot.Count);
                }
            }

            writer.Flush();
            snapshot._stream.Position = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            int count;
            while ((count = snapshot._stream.Read(buffer)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, count);
            }

            snapshot.Fingerprint = hash.GetHashAndReset();
            complete = true;
            return snapshot;
        }
        finally
        {
            if (!complete)
            {
                snapshot.Dispose();
            }
        }
    }

    internal PairSample Read(int index)
    {
        _stream.Position = _index[index].Offset;
        string id = _reader.ReadString();
        string group = _reader.ReadString();
        var tokens = new int[_reader.ReadInt32()];
        var coefficients = new float[TokenContourModel.CoefficientCount];
        for (int i = 0; i < tokens.Length; i++)
        {
            tokens[i] = _reader.ReadInt32();
        }

        for (int i = 0; i < coefficients.Length; i++)
        {
            coefficients[i] = _reader.ReadSingle();
        }

        return new PairSample(id, group, tokens, coefficients);
    }

    internal IEnumerable<ArraySegment<int>> Batches(int batchSize, int seed, int epoch, CancellationToken cancellationToken)
    {
        var random = new Random(unchecked(seed ^ (epoch * (int)0x9E3779B9u)));
        var buckets = new List<int>?[TokenContourModel.MaxSupportedLength / LengthBucketWidth];
        for (int i = 0; i < Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int bucket = (_index[i].Length - 1) / LengthBucketWidth;
            (buckets[bucket] ??= []).Add(i);
        }

        var batches = new List<ArraySegment<int>>();
        foreach (var bucket in buckets.OfType<List<int>>())
        {
            int[] indices = bucket.ToArray();
            random.Shuffle(indices);
            for (int offset = 0; offset < indices.Length;)
            {
                int count = Math.Min(batchSize, indices.Length - offset);
                batches.Add(new ArraySegment<int>(indices, offset, count));
                offset += count;
            }
        }

        var order = batches.ToArray();
        random.Shuffle(order);
        return order;
    }

    /// <summary>关闭并删除磁盘快照。</summary>
    public void Dispose() => _reader.Dispose();
}
