using XiaoXiIme.Dictionary;

namespace XiaoXiIme.Cli;

internal static class DefaultDictionaryPackageBuilder
{
    internal static void Build(string sourceDirectory, string hostOutputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostOutputDirectory);
        var root = Path.GetFullPath(sourceDirectory);
        foreach (var required in new[] { "phonetic/sewzc-default.phonetic.tsv", XiaoXiImeProjectTerms.OutputRelativePath,
                     "shape/sewzc-moqi.shape.tsv", "symbols/sewzc-default.symbols.tsv" })
        {
            if (!File.Exists(Path.Combine(root, required)))
            {
                throw new InvalidOperationException($"Required XiaoXiIme default dictionary source was not found: {required}");
            }
        }

        DictionaryPackageCompiler.BuildDistribution(root, hostOutputDirectory);
    }
}
