namespace XiaoXiIme.Dictionary;

/// <summary>Resolves release dictionary paths independently of the input projection.</summary>
public static class DictionaryPackageLocations
{
    public const string FullPinyinInputScheme = DictionaryPackageFormat.FullPinyinInputScheme;
    public const string XiaoheDoublePinyinInputScheme = DictionaryPackageFormat.XiaoheDoublePinyinInputScheme;
    public const string InputSchemeEnvironmentVariableName = "XIAOXIIME_INPUT_SCHEME";

    /// <summary>Resolves an explicit shared package path or the release's shared directory.</summary>
    public static string ResolvePackageDirectory(string? packageDirectory = null, string? baseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(packageDirectory))
        {
            return Path.GetFullPath(packageDirectory);
        }

        var root = baseDirectory ?? AppContext.BaseDirectory;
        if (baseDirectory is null && string.Equals(Path.GetFileName(Environment.ProcessPath), "XiaoXiIme.exe", StringComparison.OrdinalIgnoreCase))
        {
            root = Path.GetDirectoryName(Environment.ProcessPath) ?? root;
        }

        return GetDistributionPackageDirectory(root);
    }

    /// <summary>Gets the single shared dictionary directory in a release.</summary>
    public static string GetDistributionPackageDirectory(string distributionRoot) =>
        Path.Combine(Path.GetFullPath(distributionRoot), "Dictionaries", "Shared");

    internal static string GetMoqiDirectory(string sharedDirectory) =>
        Path.GetFullPath(Path.Combine(sharedDirectory, "..", "Shape", "Moqi"));

    /// <summary>Resolves an explicit product input scheme, defaulting to full Pinyin.</summary>
    public static string ResolveInputScheme(string? inputScheme = null) => PhoneticSchemeCatalog.All.FirstOrDefault(
        item => item.ProductScheme.HasValue && string.Equals(item.SchemeId, inputScheme, StringComparison.OrdinalIgnoreCase))
        ?.SchemeId ?? FullPinyinInputScheme;
}
