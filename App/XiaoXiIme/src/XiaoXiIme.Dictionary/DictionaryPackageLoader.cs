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
            throw new DictionaryPackageException(distributionRoot, DictionaryResources.InvalidReleaseDictionaryProbe);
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
                throw new InvalidDataException(DictionaryResources.InvalidShapeCode);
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
            throw new InvalidDataException(DictionaryResources.InvalidManifestLength);
        }

        var manifest = JsonSerializer.Deserialize<DictionaryPackageManifest>(stream, DictionaryPackageFormat.JsonOptions);
        if (manifest is null || manifest.FormatVersion != DictionaryPackageManifest.CurrentFormatVersion ||
            manifest.PackageKind != DictionaryPackageManifest.ExpectedPackageKind)
        {
            throw new InvalidDataException(DictionaryResources.UnsupportedPackageVersion);
        }

        if (manifest.Shards is not { Count: 2 } || manifest.Counts is null)
        {
            throw new InvalidDataException(DictionaryResources.InvalidManifest);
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
                throw new InvalidDataException(DictionaryResources.InvalidShardSet);
            }

            var filePath = Path.Combine(path, file);
            if (shard.Length < 0 || shard.Length > DictionaryPackageFormat.MaxShardBytes ||
                new FileInfo(filePath).Length != shard.Length)
            {
                throw new InvalidDataException(DictionaryResources.InvalidShardLength);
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
            throw new InvalidDataException(DictionaryResources.InvalidPackageCount);
        }

        var previous = string.Empty;
        for (var i = 0; i < entries.Length; i++)
        {
            var text = ReadString(reader);
            var reading = ReadString(reader);
            var frequency = reader.ReadInt32();
            if (frequency < 0 || !ImeLexiconValidator.IsReading(reading) || string.CompareOrdinal(previous, reading) > 0)
            {
                throw new InvalidDataException(DictionaryResources.InvalidCandidateData);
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
                throw new InvalidDataException(DictionaryResources.InvalidCandidateData);
            }

            aliases[i] = alias;
        }

        EnsureEnd(reader);
        using var symbolReader = Open(inspection.ShardPaths["symbols"], DictionaryPackageFormat.SymbolsMagic);
        var symbolCount = ReadCount(symbolReader, DictionaryPackageFormat.MaxCandidates);
        if (symbolCount != inspection.Manifest.Counts.SymbolInputs)
        {
            throw new InvalidDataException(DictionaryResources.InvalidPackageCount);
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
                throw new InvalidDataException(DictionaryResources.InvalidCandidateData);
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
                throw new InvalidDataException(DictionaryResources.InvalidShardMagic);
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
        return count >= 0 && count <= maximum ? count : throw new InvalidDataException(DictionaryResources.InvalidPackageCount);
    }

    private static string ReadString(BinaryReader reader)
    {
        var count = ReadCount(reader, DictionaryPackageFormat.MaxStringUtf8Bytes);
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count || count == 0)
        {
            throw new InvalidDataException(DictionaryResources.InvalidCandidateData);
        }

        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static void EnsureEnd(BinaryReader reader)
    {
        if (reader.BaseStream.Position != reader.BaseStream.Length)
        {
            throw new InvalidDataException(DictionaryResources.InvalidShardLength);
        }
    }
}
