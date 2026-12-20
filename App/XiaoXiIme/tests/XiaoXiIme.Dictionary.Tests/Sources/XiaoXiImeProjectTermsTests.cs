using XiaoXiIme.Dictionary;

namespace XiaoXiIme.Dictionary.Tests;

public class XiaoXiImeProjectTermsTests
{
    [Fact]
    public void Parse_WhenCanonicalSourceIsEmbeddedThenCoversRequiredTerms()
    {
        var entries = XiaoXiImeProjectTerms.Parse();

        Assert.Contains(entries, entry => entry.Text == "小希" && entry.Reading == "xiao xi");
        Assert.Contains(entries, entry => entry.Text == "小希输入法" && entry.Reading == "xiao xi shu ru fa");
        Assert.Contains(entries, entry => entry.Text == "XiaoXiIme" && entry.Reading == "xiao xi ai mu yi");
        Assert.Contains(entries, entry => entry.Text == "输入法核心" && entry.Reading == "shu ru fa he xin");
        Assert.Contains(entries, entry => entry.Text == "候选窗口" && entry.Reading == "hou xuan chuang kou");
        Assert.Contains(entries, entry => entry.Text == "用户词库" && entry.Reading == "yong hu ci ku");
        Assert.Contains(entries, entry => entry.Text == "词库编译" && entry.Reading == "ci ku bian yi");
        Assert.Contains(entries, entry => entry.Text == "TSF" && entry.Reading == "ti e si e fu");
        Assert.Contains(entries, entry => entry.Text == "IME" && entry.Reading == "ai mu yi");
    }

    [Fact]
    public void SharedPackageQueriesProjectTermsIndependentlyOfProjection()
    {
        var entries = XiaoXiImeProjectTerms.Parse();
        var root = Path.Combine(Path.GetTempPath(), "XiaoXiIme.Dictionary.Tests", Guid.NewGuid().ToString("N"));
        var path = DictionaryPackageLocations.GetDistributionPackageDirectory(root);
        DictionaryPackageCompiler.Compile(entries, path);
        var fullPinyin = DictionaryPackageLoader.Load(path);
        var xiaohe = DictionaryPackageLoader.Load(path, DictionaryPackageLocations.XiaoheDoublePinyinInputScheme);

        var query = new ImeDictionaryQuery("xiao xi ai mu yi");
        Assert.Equal(Assert.Single(fullPinyin.Query(query)), Assert.Single(xiaohe.Query(query)));
    }

    [Fact]
    public void WriteTo_WhenPathIsProvidedThenCreatesParseableNativeSource()
    {
        var path = Path.Combine
        (
            Path.GetTempPath(), "XiaoXiIme.Dictionary.Tests", Guid.NewGuid().ToString("N"),
            XiaoXiImeProjectTerms.OutputRelativePath
        );

        XiaoXiImeProjectTerms.WriteTo(path);

        using var reader = File.OpenText(path);
        var entries = PhoneticDictionarySourceParser.Parse(reader, path);
        Assert.Equal(XiaoXiImeProjectTerms.Parse(), entries);
    }
}