using Xunit;

namespace VirtualFileExplorer.Core.Tests;

public class VirtualPathTests
{
    [Theory]
    [InlineData("/", "/")]
    [InlineData(".\\", "./")]
    [InlineData(".\\a/b/../c/", "./a/c")]
    [InlineData("/a/./b/../../", "/")]
    [InlineData("/a/ b ", "/a/ b ")]
    public void ParseNormalizesSeparatorsAndDotSegments(string input, string expected)
    {
        Assert.Equal(expected, VirtualPath.Parse(input).ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../x")]
    [InlineData("/a//")]
    [InlineData("//server")]
    [InlineData("a/../../")]
    [InlineData("a/C:drive")]
    [InlineData("a/\0")]
    public void TryParseRejectsInvalidInput(string? input)
    {
        Assert.False(VirtualPath.TryParse(input, out _));
    }

    [Fact]
    public void ResolveAndRelativePathRoundTrip()
    {
        var parent = VirtualPath.Parse("/a");
        var relative = VirtualPath.Parse("b/c");
        Assert.Equal((true, relative), (parent.TryGetRelativePath(parent.Resolve(relative), out var result), result));
    }

    [Fact]
    public void RelativePathRequiresACompleteSegmentPrefix()
    {
        Assert.False(VirtualPath.Parse("/a").TryGetRelativePath(VirtualPath.Parse("/ab"), out _));
    }

    [Fact]
    public void ASharedPrefixEqualsAnIndependentlyParsedPath()
    {
        var parent = VirtualPath.Parse("/a/b").Parent.GetValueOrDefault();
        Assert.Contains(parent, new HashSet<VirtualPath> { VirtualPath.Parse("/a") });
    }
}
