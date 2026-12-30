using System.Text;
using System.Text.Json;

namespace XiaoXiIme.Dictionary;

/// <summary>Builds the canonical dictionary and independent shape data for a release.</summary>
public static class DictionaryPackageCompiler
{
    /// <summary>Builds and validates the production dictionaries from local sources.</summary>
    public static void BuildDistribution(string sourceRoot, string distributionRoot)
    {
        RequireSource("phonetic/sewzc-default.phonetic.tsv");
        RequireSource(XiaoXiImeProjectTerms.OutputRelativePath);
        RequireSource("symbols/sewzc-default.symbols.tsv");
        var shapePath = RequireSource("shape/sewzc-moqi.shape.tsv");
        var phoneticPaths = Directory.GetFiles(sourceRoot, "*.phonetic.tsv", SearchOption.AllDirectories);
        var symbolPaths = Directory.GetFiles(sourceRoot, "*.symbols.tsv", SearchOption.AllDirectories);
        var shared = DictionaryPackageLocations.GetDistributionPackageDirectory(distributionRoot);
        var shape = DictionaryPackageLocations.GetMoqiDirectory(shared);
        var dictionaries = Path.GetDirectoryName(shared)!;
        if (Directory.Exists(dictionaries) && Directory.EnumerateFileSystemEntries(dictionaries).Any())
        {
            throw new IOException($"构建发布词库前，输出目录“{dictionaries}”必须为空。");
        }

        Compile(phoneticPaths.Order(StringComparer.Ordinal).SelectMany(path => Parse(path, PhoneticDictionarySourceParser.Parse)),
            shared, symbolEntries: symbolPaths.Order(StringComparer.Ordinal).SelectMany(path => Parse(path, SymbolDictionarySourceParser.Parse)));
        CompileShape(Parse(shapePath, ShapeDictionarySourceParser.Parse), shape);
        DictionaryPackageLoader.ValidateDistribution(distributionRoot);

        string RequireSource(string relativePath)
        {
            var path = Path.Combine(sourceRoot, relativePath);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"缺少构建发布词库所需的源文件“{path}”。", path);
            }

            return path;
        }

        static IReadOnlyList<T> Parse<T>(string path, Func<TextReader, string, IReadOnlyList<T>> parse)
        {
            using var reader = File.OpenText(path);
            return parse(reader, path);
        }
    }

    /// <summary>Writes one ordered canonical lexicon, including explicit word aliases.</summary>
    public static DictionaryPackageManifest CompileLexicon(ImeLexicon lexicon, string outputDirectory)
    {
        ImeLexiconValidator.Validate(lexicon);
        return WriteShared(lexicon.Entries, lexicon.LookupAliases, [], outputDirectory);
    }

    /// <summary>Compiles phonetic and symbol sources into the shared release directory.</summary>
    public static DictionaryPackageManifest Compile(IEnumerable<PhoneticDictionaryEntry> entries, string outputDirectory,
        IEnumerable<SymbolDictionaryEntry>? symbolEntries = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return WriteShared(entries.Select(entry => new ImePhoneticEntry(entry.Text.Trim(),
            PhoneticInputProjection.CanonicalizeReading(entry.Reading), entry.Frequency)), [], symbolEntries ?? [], outputDirectory);
    }

    /// <summary>Compiles one shape scheme without copying phonetic data.</summary>
    public static void CompileShape(IEnumerable<ShapeDictionaryEntry> entries, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var shapes = entries.DistinctBy(entry => (entry.Text, entry.ShapeCode)).OrderBy(entry => entry.ShapeCode, StringComparer.Ordinal)
            .ThenBy(entry => entry.Text, StringComparer.Ordinal).ToArray();
        Directory.CreateDirectory(outputDirectory);
        using var writer = CreateWriter(outputDirectory, DictionaryPackageFormat.ShapeFileName, DictionaryPackageFormat.ShapeMagic);
        writer.Write(shapes.Length);
        foreach (var entry in shapes)
        {
            WriteStrings(writer, entry.Text, entry.ShapeCode, entry.Decomposition);
        }
    }

    private static DictionaryPackageManifest WriteShared(IEnumerable<ImePhoneticEntry> entries,
        IReadOnlyList<ImeLookupAlias> aliases, IEnumerable<SymbolDictionaryEntry> symbols, string outputDirectory)
    {
        var ordered = entries.GroupBy(entry => (entry.Text, entry.CanonicalReading))
            .Select(group => group.OrderByDescending(entry => entry.BaseFrequency).First())
            .OrderBy(entry => entry.CanonicalReading, StringComparer.Ordinal).ThenBy(entry => entry.Text, StringComparer.Ordinal).ToArray();
        if (ordered.Length is 0 or > DictionaryPackageFormat.MaxCandidates)
        {
            throw new ArgumentException($"去重后的音码词条数为 {ordered.Length}，应为 1 至 {DictionaryPackageFormat.MaxCandidates}。", nameof(entries));
        }

        var symbolGroups = symbols.GroupBy(entry => entry.Input.Trim().ToLowerInvariant(), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new SymbolDictionaryEntry(group.Key, group.SelectMany(item => item.Candidates)
                .Select(text => text.Trim()).Distinct(StringComparer.Ordinal).ToArray())).ToArray();
        Directory.CreateDirectory(outputDirectory);
        using (var writer = CreateWriter(outputDirectory, DictionaryPackageFormat.LexiconFileName, DictionaryPackageFormat.LexiconMagic))
        {
            writer.Write(ordered.Length);
            foreach (var entry in ordered)
            {
                if (entry.BaseFrequency < 0 || !ImeLexiconValidator.IsReading(entry.CanonicalReading))
                {
                    throw new ArgumentException("编译音码词条时，基础词频不能为负，规范读音必须有效。", nameof(entries));
                }

                WriteStrings(writer, entry.Text, entry.CanonicalReading);
                writer.Write(entry.BaseFrequency);
            }

            var orderedAliases = aliases.Distinct().OrderBy(item => item.Input, StringComparer.Ordinal)
                .ThenBy(item => item.CanonicalReading, StringComparer.Ordinal).ThenBy(item => item.Text, StringComparer.Ordinal).ToArray();
            writer.Write(orderedAliases.Length);
            foreach (var alias in orderedAliases)
            {
                WriteStrings(writer, alias.Text, alias.CanonicalReading, alias.Input);
            }
        }

        using (var writer = CreateWriter(outputDirectory, DictionaryPackageFormat.SymbolsFileName, DictionaryPackageFormat.SymbolsMagic))
        {
            writer.Write(symbolGroups.Length);
            foreach (var symbol in symbolGroups)
            {
                WriteStrings(writer, symbol.Input);
                writer.Write(symbol.Candidates.Count);
                foreach (var text in symbol.Candidates)
                {
                    WriteStrings(writer, text);
                }
            }
        }

        var manifest = new DictionaryPackageManifest
        {
            CreatedBy = "XiaoXiIme.DictionaryCompiler",
            Shards = [Shard("lexicon", DictionaryPackageFormat.LexiconFileName), Shard("symbols", DictionaryPackageFormat.SymbolsFileName)],
            Counts = new() { Candidates = ordered.Length, SymbolInputs = symbolGroups.Length }
        };
        using var stream = File.Create(Path.Combine(outputDirectory, DictionaryPackageFormat.ManifestFileName));
        JsonSerializer.Serialize(stream, manifest, DictionaryPackageFormat.JsonOptions);
        return manifest;

        DictionaryPackageShard Shard(string role, string file) => new(role, file, new FileInfo(Path.Combine(outputDirectory, file)).Length);
    }

    private static BinaryWriter CreateWriter(string directory, string file, ReadOnlySpan<byte> magic)
    {
        var writer = new BinaryWriter(File.Create(Path.Combine(directory, file)), Encoding.UTF8);
        try
        {
            DictionaryPackageFormat.WriteHeader(writer, magic);
            return writer;
        }
        catch (IOException)
        {
            writer.Dispose();
            throw;
        }
    }

    private static void WriteStrings(BinaryWriter writer, params ReadOnlySpan<string> values)
    {
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidDataException("写入词库分片的字符串字段不能为空或仅包含空白字符。");
            }

            DictionaryPackageFormat.WriteString(writer, value);
        }
    }
}
