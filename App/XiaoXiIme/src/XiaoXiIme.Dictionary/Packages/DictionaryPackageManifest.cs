namespace XiaoXiIme.Dictionary;

public sealed record DictionaryPackageManifest
{
    public const int CurrentFormatVersion = 3;

    public const string ExpectedPackageKind = "XiaoXiImeSharedDictionary";

    public const string CurrentCompilerVersion = "3";

    public int FormatVersion { get; init; } = CurrentFormatVersion;

    public string PackageKind { get; init; } = ExpectedPackageKind;

    public string CreatedBy { get; init; } = string.Empty;

    public string CompilerVersion { get; init; } = CurrentCompilerVersion;

    public IReadOnlyList<DictionaryPackageShard> Shards { get; init; } = [];

    public DictionaryPackageCounts Counts { get; init; } = new();
}