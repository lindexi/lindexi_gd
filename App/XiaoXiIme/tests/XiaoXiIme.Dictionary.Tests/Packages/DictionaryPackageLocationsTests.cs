namespace XiaoXiIme.Dictionary.Tests;

public class DictionaryPackageLocationsTests
{
    [Fact]
    public void ResolvesExplicitSharedPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "explicit-package");

        Assert.Equal(Path.GetFullPath(path), DictionaryPackageLocations.ResolvePackageDirectory(path));
    }

    [Fact]
    public void ResolvesSharedPathFromReleaseRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "XiaoXiIme.HostRoot");

        Assert.Equal(Path.Combine(root, "Dictionaries", "Shared"),
            DictionaryPackageLocations.ResolvePackageDirectory(baseDirectory: root));
    }

    [Theory]
    [InlineData("FULLPINYIN", "fullPinyin")]
    [InlineData("xiaoheDoublePinyin", "xiaoheDoublePinyin")]
    [InlineData("unknown", "fullPinyin")]
    public void ResolvesRuntimeScheme(string requested, string expected)
    {
        Assert.Equal(expected, DictionaryPackageLocations.ResolveInputScheme(requested));
    }
}
