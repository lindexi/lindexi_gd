using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeHost;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.IntegrationTests;

[Collection(nameof(ProductionDictionaryCollection))]
public class WordCreationHostTests(ProductionDictionaryFixture fixture)
{
    private readonly string _root = Path.Combine(fixture.HostRoot, Guid.NewGuid().ToString("N"));
    private string UserPath => Path.Combine(_root, "users", "words.json");

    private ImeHostService CreateHost() => new(new XiaoXiImeIpcOptions($"CreateWord_{Guid.NewGuid():N}"),
        inputScheme: "naturalCodeDoublePinyin", hostBaseDirectory: fixture.HostRoot, userDictionaryPath: UserPath,
        productSettingsPath: Path.Combine(_root, "settings.json"));

    private static async Task TypeAsync(ImeHostService host, string input)
    {
        foreach (var key in input)
        {
            await host.ProcessKeyAsync(key == ' ' ? new ImeKey(ImeKeyKind.Space) : ImeKey.FromCharacter(key));
        }
    }

    [Theory(Timeout = 60_000)]
    [InlineData("/zzc")]
    [InlineData("/ck")]
    [InlineData("/zc")]
    public async Task EditorRequestEndsCommandWithoutCommitting(string command)
    {
        using var host = CreateHost();
        var requests = 0;
        host.WordEditorRequested += () => requests++;
        await TypeAsync(host, command);
        var result = await host.ProcessKeyAsync(new ImeKey(ImeKeyKind.Space));
        Assert.Equal((1, true, false, (string?)null),
            (requests, result.Handled, result.Snapshot.IsComposing, result.CommitText));
    }

    [Fact(Timeout = 60_000)]
    public async Task NewWordUsesCharacterReadingsAndPersistsEditedPronunciation()
    {
        using (var host = CreateHost())
        {
            Assert.Equal("ni hao ni", await host.SuggestWordReadingAsync("你好你", CancellationToken.None));
            Assert.True(await host.SaveWordAsync("你好你", "ni hao ni"));
        }
        using var reopened = CreateHost();
        Assert.Contains(await reopened.QueryReverseConversionListAsync("你好你"), item => item.Reading == "nihaoni");
        Assert.Equal("ni hao ni", await reopened.SuggestWordReadingAsync("你好你", CancellationToken.None));
    }

    [Fact(Timeout = 60_000)]
    public async Task InvalidReadingIsNotRegistered()
    {
        using var host = CreateHost();
        Assert.False(await host.SaveWordAsync("你好你", "ni 123 ni"));
    }

    [Fact(Timeout = 60_000)]
    public async Task NaturalCodeWithAllFuzzyRulesFindsWordOnFirstPageAfterRestart()
    {
        using (var host = CreateHost())
        {
            var state = await host.GetProductSettingsAsync();
            var saved = await host.SaveProductSettingsAsync(new(state.HostInstanceId, Guid.NewGuid(), 0,
                state.Settings with { FuzzyRuleMask = 1023 }));
            Assert.Equal(1023, saved.Settings.FuzzyRuleMask);
            await TypeAsync(host, "/zzc ui de ");
            var result = await host.ProcessKeyAsync(new ImeKey(ImeKeyKind.Enter));
            Assert.Equal("是的", result.CommitText);
            await TypeAsync(host, "uide");
            Assert.Contains((await host.GetSnapshotAsync()).Candidates.Take(9), c => c.Text == "是的");
        }

        using var reopened = CreateHost();
        await TypeAsync(reopened, "uide");
        Assert.Contains((await reopened.GetSnapshotAsync()).Candidates.Take(9), c => c.Text == "是的");
        await reopened.ProcessKeyAsync(new ImeKey(ImeKeyKind.Escape));
        var settings = await reopened.GetProductSettingsAsync();
        var exact = await reopened.SaveProductSettingsAsync(new(settings.HostInstanceId, Guid.NewGuid(),
            settings.Settings.Revision, settings.Settings with { FuzzyRuleMask = 0 }));
        Assert.Equal(0, exact.Settings.FuzzyRuleMask);
        await TypeAsync(reopened, "uide");
        Assert.Contains((await reopened.GetSnapshotAsync()).Candidates.Take(9), c => c.Text == "是的");
    }

    [Fact(Timeout = 60_000)]
    public async Task IpcKeepsEmptyDraftAndCommitsOnlyOnEnter()
    {
        var options = new XiaoXiImeIpcOptions($"CreateWord_{Guid.NewGuid():N}");
        using var host = new ImeHostService(options, inputScheme: "naturalCodeDoublePinyin",
            hostBaseDirectory: fixture.HostRoot, userDictionaryPath: UserPath,
            productSettingsPath: Path.Combine(_root, "settings.json"));
        host.Start();
        await host.GetSnapshotAsync(ImeSessionId.Default);
        using var client = new XiaoXiImeIpcClient(options);
        await client.ConnectAsync();
        foreach (var key in "/ck ui de ")
        {
            var step = await client.ProcessKeyAsync(key == ' ' ? new ImeKey(ImeKeyKind.Space) : ImeKey.FromCharacter(key));
            Assert.Null(step.CommitText);
            Assert.True(step.Snapshot.IsComposing);
        }

        var ui = await client.GetUiStateAsync();
        Assert.Equal(("自造词", "是的"), (ui.Composition.ModeLabel, ui.Composition.ConfirmedText));
        var result = await client.ProcessKeyAsync(new ImeKey(ImeKeyKind.Enter));
        Assert.Equal("是的", result.CommitText);
    }

    [Fact(Timeout = 60_000)]
    public async Task FailedWriteRetainsDraftAndRetryPersistsOnce()
    {
        using var host = CreateHost();
        Directory.CreateDirectory(UserPath);
        await TypeAsync(host, "/zc ui de ");
        var failed = await host.ProcessKeyAsync(new ImeKey(ImeKeyKind.Enter));
        Assert.Equal(((string?)null, "是的"), (failed.CommitText, failed.Snapshot.Composition.ConfirmedText));
        Directory.Delete(UserPath);
        var result = await host.ProcessKeyAsync(new ImeKey(ImeKeyKind.Enter));
        Assert.Equal("是的", result.CommitText);
        Assert.Equal(1, Assert.Single(UserDictionaryStore.Load(UserPath).Entries).SelectionCount);
    }
}
