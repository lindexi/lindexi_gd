using System.IO;
using System.Text.RegularExpressions;

namespace PoolScope;

internal static class PoolTagCatalog
{
    private static readonly Lazy<ILookup<string, TagEntry>> Entries = new(Load);

    internal static DriverCandidate? Find(string tag)
    {
        var entries = Entries.Value[tag].ToArray();
        if (entries.Length == 0)
            return null;

        var name = string.Join("；", entries.Select(entry => entry.Binary).Distinct(StringComparer.OrdinalIgnoreCase));
        var path = string.Empty;
        if (tag is "Toke" or "MmCa" && entries.Any(entry => entry.Binary.StartsWith("nt!", StringComparison.OrdinalIgnoreCase)))
        {
            const string kernelImage = "ntoskrnl.exe";
            name = $"{name} ({kernelImage})";
            var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (Path.IsPathFullyQualified(systemDirectory))
            {
                var kernelPath = Path.Combine(systemDirectory, kernelImage);
                if (File.Exists(kernelPath))
                    path = kernelPath;
            }
        }

        return new DriverCandidate(
            name,
            "Windows Kits 参考",
            path,
            string.Join("；", entries.Select(entry => entry.Description).Distinct(StringComparer.Ordinal)));
    }

    private static ILookup<string, TagEntry> Load()
    {
        const string resourceName = "PoolScope.Assets.pooltag.txt";
        using var stream = typeof(PoolTagCatalog).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource: {resourceName}");
        using var reader = new StreamReader(stream);
        return ReadEntries(reader).ToLookup(entry => entry.Tag, StringComparer.Ordinal);
    }

    private static IEnumerable<TagEntry> ReadEntries(TextReader reader)
    {
        var pattern = new Regex(@"^(.{1,4}?)[ \t]+-[ \t]+(.+?)[ \t]+-[ \t]+(\S.*)$", RegexOptions.NonBacktracking);
        while (reader.ReadLine() is { } line)
        {
            var match = pattern.Match(line);
            if (!match.Success)
                continue;

            var tag = match.Groups[1].Value;
            // 通配条目不是已确认的标签；短标签在内核池数据中以空格补足。
            if (string.IsNullOrWhiteSpace(tag) || tag.Contains('*') || tag.Contains('?'))
                continue;

            yield return new TagEntry(tag.PadRight(4), match.Groups[2].Value.Trim(), match.Groups[3].Value.TrimEnd());
        }
    }

    private sealed record TagEntry(string Tag, string Binary, string Description);
}
