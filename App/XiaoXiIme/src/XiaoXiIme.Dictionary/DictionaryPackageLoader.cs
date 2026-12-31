using System.Text;
using System.Text.Json;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.Dictionary;

/// <summary>Loads shared release data and creates a view for the selected input projection.</summary>
public static class DictionaryPackageLoader
{
    private static readonly Dictionary<string, WeakReference<CompiledImeDictionary>> Shared = new(StringComparer.Ordinal);

    /// <summary>Loads the canonical dictionary and selects the requested input projection.</summary>
    public static CompiledImeDictionary Load(string packageDirectory, string? inputScheme = null)
    {
        var path = Path.GetFullPath(packageDirectory);
        var scheme = DictionaryPackageLocations.ResolveInputScheme(inputScheme);
        CompiledImeDictionary shared;
        lock (Shared)
        {
            if (!Shared.TryGetValue(path, out var reference) || !reference.TryGetTarget(out var existing))
            {
                shared = Guard(path, () => ReadShared(ReadInspection(path)));
                Shared[path] = new(shared);
            }
            else
            {
                shared = existing;
            }
        }

        if (scheme == DictionaryPackageLocations.FullPinyinInputScheme)
        {
            return shared;
        }

        var shapePath = DictionaryPackageLocations.GetMoqiDirectory(path);
        var shape = Directory.Exists(shapePath) ? LoadShape(shapePath) : [];
        return shared.WithProjection(ImeProjectionDefinition.ForScheme(scheme), shape);
    }

    /// <summary>Validates the mandatory shared and Moqi files of a complete release.</summary>
    public static void ValidateDistribution(string distributionRoot)
    {
        var sharedPath = DictionaryPackageLocations.GetDistributionPackageDirectory(distributionRoot);
        var dictionary = Guard(sharedPath, () => ReadShared(ReadInspection(sharedPath)));
        var shapePath = DictionaryPackageLocations.GetMoqiDirectory(sharedPath);
        var shapes = LoadShape(shapePath);
        if (!dictionary.Query(new("ni", int.MaxValue)).Any(candidate => candidate.Text == "你") ||
            !shapes.Any(shape => shape.Text == "你" && shape.ShapeCode.Length >= 2))
        {
            throw new DictionaryPackageException(distributionRoot, "发布词库校验失败：“你”必须能通过 ni 查到，且墨奇形码至少有两位。");
        }

        lock (Shared)
        {
            Shared[sharedPath] = new(dictionary);
        }
    }

    /// <summary>Validates the current shared format without retaining package files.</summary>
    public static DictionaryPackageInspection Inspect(string packageDirectory) => Guard(packageDirectory, () =>
    {
        var inspection = ReadInspection(Path.GetFullPath(packageDirectory));
        _ = ReadShared(inspection);
        return inspection;
    });

    /// <summary>Loads an independent shape scheme without reading phonetic data.</summary>
    public static IReadOnlyList<ShapeDictionaryEntry> LoadShape(string directory) => Guard(directory, () =>
    {
        using var reader = Open(Path.Combine(directory, DictionaryPackageFormat.ShapeFileName), DictionaryPackageFormat.ShapeMagic);
        var entries = new ShapeDictionaryEntry[ReadCount(reader, DictionaryPackageFormat.MaxCandidates)];
        for (var i = 0; i < entries.Length; i++)
        {
            var text = ReadString(reader);
            var code = ReadString(reader);
            var decomposition = ReadString(reader);
            if (code.Any(c => c is < 'a' or > 'z'))
            {
                throw new InvalidDataException($"形码分片第 {i + 1} 条记录的编码包含小写英文字母以外的字符。");
            }

            entries[i] = new(text, code, decomposition);
        }

        EnsureEnd(reader);
        return Array.AsReadOnly(entries);
    });

    private static DictionaryPackageInspection ReadInspection(string path)
    {
        var manifestPath = Path.Combine(path, DictionaryPackageFormat.ManifestFileName);
        using var stream = File.OpenRead(manifestPath);
        if (stream.Length > DictionaryPackageFormat.MaxManifestBytes)
        {
            throw new InvalidDataException($"词库清单大小超过 {DictionaryPackageFormat.MaxManifestBytes} 字节。");
        }

        var manifest = JsonSerializer.Deserialize<DictionaryPackageManifest>(stream, DictionaryPackageFormat.JsonOptions);
        if (manifest is null || manifest.FormatVersion != DictionaryPackageManifest.CurrentFormatVersion ||
            manifest.PackageKind != DictionaryPackageManifest.ExpectedPackageKind)
        {
            throw new InvalidDataException("词库清单为空，或词库包的格式版本或类型不受支持。");
        }

        if (manifest.Shards is not { Count: 2 } || manifest.Counts is null)
        {
            throw new InvalidDataException("词库清单必须包含两个分片及词条计数信息。");
        }

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("lexicon", DictionaryPackageFormat.LexiconFileName);
        Add("symbols", DictionaryPackageFormat.SymbolsFileName);
        return new(path, manifest, files);

        void Add(string role, string file)
        {
            var shard = manifest.Shards.FirstOrDefault(item => item is not null && item.Role == role);
            if (shard is null || shard.Path != file)
            {
                throw new InvalidDataException($"词库清单缺少 {role} 分片，或其路径不是“{file}”。");
            }

            var filePath = Path.Combine(path, file);
            if (shard.Length < 0 || shard.Length > DictionaryPackageFormat.MaxShardBytes ||
                new FileInfo(filePath).Length != shard.Length)
            {
                throw new InvalidDataException($"分片“{file}”的声明长度超出允许范围或与文件大小不符。");
            }

            files.Add(role, filePath);
        }
    }

    private static CompiledImeDictionary ReadShared(DictionaryPackageInspection inspection)
    {
        using var reader = Open(inspection.ShardPaths["lexicon"], DictionaryPackageFormat.LexiconMagic);
        var entries = new ImePhoneticEntry[ReadCount(reader, DictionaryPackageFormat.MaxCandidates)];
        if (entries.Length == 0 || entries.Length != inspection.Manifest.Counts.Candidates)
        {
            throw new InvalidDataException($"音码词条数必须大于零且与清单一致，实际为 {entries.Length}，清单为 {inspection.Manifest.Counts.Candidates}。");
        }

        var previous = string.Empty;
        for (var i = 0; i < entries.Length; i++)
        {
            var text = ReadString(reader);
            var reading = ReadString(reader);
            var frequency = reader.ReadInt32();
            if (frequency < 0 || !ImeLexiconValidator.IsReading(reading) || string.CompareOrdinal(previous, reading) > 0)
            {
                throw new InvalidDataException($"第 {i + 1} 条音码词条的词频为负、读音无效或读音顺序错误。");
            }

            entries[i] = new(text, reading, frequency);
            previous = reading;
        }

        var aliases = new ImeLookupAlias[ReadCount(reader, DictionaryPackageFormat.MaxCandidates)];
        var readings = CanonicalReadingRanges.ForEntries(entries);
        for (var i = 0; i < aliases.Length; i++)
        {
            var alias = new ImeLookupAlias(ReadString(reader), ReadString(reader), ReadString(reader));
            if (alias.Input.Any(c => c is < 'a' or > 'z') || !readings.Find(alias.CanonicalReading, false)
                    .Any(index => entries[index].Text == alias.Text))
            {
                throw new InvalidDataException($"第 {i + 1} 条查询别名的输入码无效或找不到对应的音码词条。");
            }

            aliases[i] = alias;
        }

        EnsureEnd(reader);
        using var symbolReader = Open(inspection.ShardPaths["symbols"], DictionaryPackageFormat.SymbolsMagic);
        var symbolCount = ReadCount(symbolReader, DictionaryPackageFormat.MaxCandidates);
        if (symbolCount != inspection.Manifest.Counts.SymbolInputs)
        {
            throw new InvalidDataException($"符号输入码数量为 {symbolCount}，与清单中的 {inspection.Manifest.Counts.SymbolInputs} 不符。");
        }

        var symbols = new Dictionary<string, IReadOnlyList<ImeCandidate>>(symbolCount, StringComparer.Ordinal);
        for (var i = 0; i < symbolCount; i++)
        {
            var input = ReadString(symbolReader);
            var candidates = new ImeCandidate[ReadCount(symbolReader, DictionaryPackageFormat.MaxCandidatesPerKey)];
            for (var j = 0; j < candidates.Length; j++)
            {
                candidates[j] = new(ReadString(symbolReader), input, candidates.Length - j);
            }

            if (candidates.Length == 0 || !symbols.TryAdd(input, candidates))
            {
                throw new InvalidDataException($"符号分片第 {i + 1} 条记录缺少候选或输入码重复。");
            }
        }

        EnsureEnd(symbolReader);
        return new(new(Array.AsReadOnly(entries), [], ImeProjectionDefinition.FullPinyin, 0)
            { LookupAliases = Array.AsReadOnly(aliases) }, symbols);
    }

    private static T Guard<T>(string directory, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            throw new DictionaryPackageException(directory, error.Message);
        }
    }

    private static BinaryReader Open(string path, ReadOnlySpan<byte> magic)
    {
        var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        try
        {
            if (reader.BaseStream.Length > DictionaryPackageFormat.MaxShardBytes ||
                !reader.ReadBytes(magic.Length).AsSpan().SequenceEqual(magic) ||
                reader.ReadInt32() != DictionaryPackageFormat.ShardVersion)
            {
                throw new InvalidDataException($"词库分片“{path}”过大、文件头标识错误或版本不受支持。");
            }

            return reader;
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            reader.Dispose();
            throw;
        }
    }

    private static int ReadCount(BinaryReader reader, int maximum)
    {
        var count = reader.ReadInt32();
        return count >= 0 && count <= maximum ? count : throw new InvalidDataException($"词库分片中的计数 {count} 超出范围 0 至 {maximum}。");
    }

    private static string ReadString(BinaryReader reader)
    {
        var count = ReadCount(reader, DictionaryPackageFormat.MaxStringUtf8Bytes);
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count || count == 0)
        {
            throw new InvalidDataException($"词库字符串为空或不完整：声明 {count} 字节，实际读取 {bytes.Length} 字节。");
        }

        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static void EnsureEnd(BinaryReader reader)
    {
        if (reader.BaseStream.Position != reader.BaseStream.Length)
        {
            throw new InvalidDataException("词库分片末尾存在多余数据。");
        }
    }
}
