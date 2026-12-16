using System.Xml.Linq;
using Xunit;

namespace FolderSync.Core.Tests;

public class SyncConfigurationTests
{
    [Fact]
    public void SavedTaskRoundTripsPathsRulesAndExcludedOperations()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "backup.foldersync");
        var task = new SyncConfiguration("A & B", @"C:\link\", @"D:\backup", true,
            "bin\r\n*\\obj\\*", new HashSet<Change> { Change.Equal, Change.Delete });
        task.Save(path);
        Assert.True(XNode.DeepEquals(task.ToXml(), SyncConfiguration.Load(path).ToXml()));
    }

    [Fact]
    public void SavingAgainReplacesTaskWithoutLeavingTemporaryFiles()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "backup.foldersync");
        new SyncConfiguration("old").Save(path);
        new SyncConfiguration("new").Save(path);
        Assert.Equal("new", SyncConfiguration.Load(directory.GetFiles().Single().FullName).Name);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("3")]
    [InlineData("Mixed")]
    public void UnsupportedFilterIsRejected(string value)
    {
        var xml = new SyncConfiguration("backup").ToXml();
        xml.Element("Filter")!.Add(new XElement("Exclude", value));
        Assert.Throws<InvalidDataException>(() => SyncConfiguration.FromXml(xml));
    }

    [Fact]
    public void UnsupportedVersionIsRejected()
    {
        var xml = new SyncConfiguration("backup").ToXml();
        xml.SetAttributeValue("Version", 2);
        Assert.Throws<InvalidDataException>(() => SyncConfiguration.FromXml(xml));
    }
}
