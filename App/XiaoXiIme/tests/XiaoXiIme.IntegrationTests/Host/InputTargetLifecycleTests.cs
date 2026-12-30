using System.Text.Json;
using Avalonia;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeHost;
using XiaoXiIme.ImeIpc;
using XiaoXiIme.ImeUi.Avalonia;

namespace XiaoXiIme.IntegrationTests;

public class InputTargetLifecycleTests
{
    private static ImeHostService CreateHost() => new
    (
        productSettingsPath: Path.Combine
        (
            Path.GetTempPath(), "XiaoXiIme-target-tests", Guid.NewGuid().ToString("N"), "settings.json"
        )
    );

    private static ImeInputTargetUpdate Update
    (
        string session, long sequence, bool active = true,
        string context = "context", int x = 10, ImeAnchorSource source = ImeAnchorSource.CandidateExclude
    ) => new
    (
        "owner", sequence, new(session), context, active,
        new
        (
            new(new(session), 123, 456, 789), sequence,
            new(source, x, 30, 20, 96, source == ImeAnchorSource.CandidateExclude ? new ImeAnchorRectangle(0, 20, 100, 30) : null)
        )
    );

    [Fact]
    public async Task CompositionStartSurvivesNotificationsAndMoreKeys()
    {
        using var host = CreateHost();
        var first = Update("first", 1);
        await host.UpdateInputTargetAsync(first);
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), first.SessionId, Anchor: first.Anchor));
        await host.UpdateInputTargetAsync(Update("first", 2, x: 70));
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('i'), first.SessionId,
            Anchor: Update("first", 3, x: 90).Anchor));

        Assert.Equal(first.Anchor?.Position, (await host.GetUiStateAsync(first.SessionId)).Anchor?.Position);
    }

    [Theory]
    [InlineData(ImeKeyKind.Escape)]
    [InlineData(ImeKeyKind.Backspace)]
    [InlineData(ImeKeyKind.Enter)]
    public async Task NewCompositionUsesNewStartInSameSession(ImeKeyKind end)
    {
        using var host = CreateHost();
        var first = Update("first", 1);
        await host.UpdateInputTargetAsync(first);
        await host.ProcessKeyAsync(ImeKey.FromCharacter('n'), first.SessionId);
        await host.ProcessKeyAsync(new ImeKey(end), first.SessionId);
        var next = Update("first", 2, x: 70);
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('i'), first.SessionId, Anchor: next.Anchor));

        Assert.Equal(next.Anchor?.Position, (await host.GetUiStateAsync(first.SessionId)).Anchor?.Position);
    }

    [Theory]
    [InlineData(ImeAnchorSource.CandidatePosition, ImeAnchorQuality.Explicit)]
    [InlineData(ImeAnchorSource.CandidateExclude, ImeAnchorQuality.Explicit)]
    [InlineData(ImeAnchorSource.SystemCaret, ImeAnchorQuality.Text)]
    [InlineData(ImeAnchorSource.QueryCharPosition, ImeAnchorQuality.Text)]
    [InlineData(ImeAnchorSource.AutomationCaret, ImeAnchorQuality.Text)]
    [InlineData(ImeAnchorSource.CompositionPosition, ImeAnchorQuality.Composition)]
    [InlineData(ImeAnchorSource.CompositionRegion, ImeAnchorQuality.Fallback)]
    [InlineData(ImeAnchorSource.Cursor, ImeAnchorQuality.Fallback)]
    [InlineData(ImeAnchorSource.Window, ImeAnchorQuality.Fallback)]
    [InlineData(ImeAnchorSource.Unavailable, ImeAnchorQuality.Unavailable)]
    public void ClassifiesAnchorSource(ImeAnchorSource source, ImeAnchorQuality expected)
    {
        Assert.Equal(expected, source.GetQuality());
        Assert.Equal(expected, Update("first", 1, source: source).Anchor?.Quality);
    }

    [Fact]
    public void ReferenceRegionWithoutPositionSurvivesAotRoundTrip()
    {
        var region = new ImeAnchorRectangle(0, 20, 100, 30);
        var update = Update("first", 1);
        update = update with { Anchor = new(new(update.SessionId, 123, 456, 789), 1, null, region) };
        var typeInfo = XiaoXiImeIpcJsonSerializerContext.Default.ImeInputTargetUpdate;
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(update, typeInfo), typeInfo);

        Assert.Equal(region, restored?.Anchor?.ReferenceRegion);
        Assert.Null(restored?.Anchor?.Position);
        Assert.Equal(ImeAnchorQuality.Unavailable, restored?.Anchor?.Quality);
    }

    [Theory]
    [InlineData(ImeAnchorSource.CompositionPosition, ImeAnchorSource.SystemCaret, 70)]
    [InlineData(ImeAnchorSource.SystemCaret, ImeAnchorSource.QueryCharPosition, 10)]
    [InlineData(ImeAnchorSource.SystemCaret, ImeAnchorSource.CompositionPosition, 10)]
    [InlineData(ImeAnchorSource.SystemCaret, ImeAnchorSource.CandidateExclude, 70)]
    [InlineData(ImeAnchorSource.CandidatePosition, ImeAnchorSource.SystemCaret, 10)]
    public async Task OnlyBetterObservationReplacesStart(ImeAnchorSource initial, ImeAnchorSource later, int expectedX)
    {
        using var host = CreateHost();
        var first = Update("first", 1, source: initial);
        var next = Update("first", 2, x: 70, source: later);
        await host.UpdateInputTargetAsync(first);
        await host.SetCompositionAsync("ni", first.SessionId);
        var start = (await host.GetUiStateAsync(first.SessionId)).Anchor;
        await host.UpdateInputTargetAsync(next);
        var displayed = (await host.GetUiStateAsync(first.SessionId)).Anchor;

        Assert.Equal(expectedX, displayed?.Position?.ClientX);
        Assert.Equal(start?.CompositionStartSequence, displayed?.CompositionStartSequence);
    }

    [Fact]
    public async Task NextCompositionUsesLatestObservationEvenWithoutNewKeyAnchor()
    {
        using var host = CreateHost();
        var first = Update("first", 1);
        await host.UpdateInputTargetAsync(first);
        await host.SetCompositionAsync("ni", first.SessionId);
        var start = (await host.GetUiStateAsync(first.SessionId)).Anchor;
        await host.UpdateInputTargetAsync(Update("first", 2, x: 70));
        await host.ProcessKeyAsync(new ImeKey(ImeKeyKind.Escape), first.SessionId);
        await host.ProcessKeyAsync(ImeKey.FromCharacter('n'), first.SessionId);
        var next = (await host.GetUiStateAsync(first.SessionId)).Anchor;

        Assert.Equal(70, next?.Position?.ClientX);
        Assert.NotEqual(start?.CompositionStartSequence, next?.CompositionStartSequence);
    }

    [Fact]
    public async Task NextGenerationDiscardsPreviousComposition()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), session));

        var resumed = await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('i'), session, Generation: 1));

        Assert.Equal("i", resumed.Result.Snapshot.Composition.Reading);
    }

    [Fact]
    public async Task PreviousGenerationCannotChangeResumedComposition()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), session, Generation: 1));

        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('i'), session));
        var snapshot = await host.GetSnapshotAsync(session);

        Assert.Equal("n", snapshot.Composition.Reading);
    }

    [Fact]
    public async Task HostStillProcessesKeysWhenSettingsWriterIsBusy()
    {
        var path = Path.Combine(Path.GetTempPath(), "XiaoXiIme-target-tests", Guid.NewGuid().ToString("N"), "settings.json");
        using var writer = new ProductSettingsStore(path);
        using var host = new ImeHostService(productSettingsPath: path);

        var input = await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), new("first")));

        Assert.True(input.Result.Handled);
    }

    [Fact]
    public async Task ActivationWithoutKeyPublishesAnchor()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        Assert.Equal
        (
            10, (await host.GetUiStateAsync
            (
                new ImeUiStateRequest
                (
                    FocusWindowHandle: 123, FocusProcessId: 456
                )
            )).Anchor?.Position?.ClientX
        );
    }

    [Fact]
    public async Task FocusedKeyAnchorWithoutCoordinatesStillResolvesItsSession()
    {
        using var host = CreateHost();
        var target = Update("first", 1);
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), target.SessionId,
            Anchor: target.Anchor! with { Position = null }));

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(FocusWindowHandle: 123, FocusProcessId: 456));

        Assert.Equal(target.SessionId, state.SessionId);
    }

    [Fact]
    public async Task AnchorWithoutCoordinatesDoesNotResolveForAnotherWindow()
    {
        using var host = CreateHost();
        var target = Update("first", 1);
        await host.ProcessKeyAsync(new ImeProcessKeyRequest(ImeKey.FromCharacter('n'), target.SessionId,
            Anchor: target.Anchor! with { Position = null }));

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(FocusWindowHandle: 124, FocusProcessId: 456));

        Assert.Null(state.Anchor);
    }

    [Fact]
    public async Task SameWindowSwitchFollowsActiveContextWithoutAnotherKey()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1, context: "a"));
        await host.UpdateInputTargetAsync(Update("second", 2, context: "b", x: 70));
        await host.UpdateInputTargetAsync(Update("first", 3, context: "a"));
        Assert.Equal
        (
            new ImeSessionId("first"), (await host.GetUiStateAsync
            (
                new ImeUiStateRequest
                (
                    FocusWindowHandle: 123, FocusProcessId: 456
                )
            )).SessionId
        );
    }

    [Fact]
    public async Task DeactivationWithoutAnchorClearsActiveTarget()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        await host.UpdateInputTargetAsync(Update("first", 2, false) with { Anchor = null });
        Assert.Null
        (
            (await host.GetUiStateAsync
            (
                new ImeUiStateRequest
                (
                    FocusWindowHandle: 123, FocusProcessId: 456
                )
            )).Anchor
        );
    }

    [Fact]
    public async Task DeactivationAndReactivationPreserveComposition()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        await host.SetCompositionAsync("ni", new ImeSessionId("first"));
        await host.UpdateInputTargetAsync(Update("first", 2, false));
        await host.UpdateInputTargetAsync(Update("first", 3));
        Assert.Equal("ni", (await host.GetSnapshotAsync(new ImeSessionId("first"))).Composition.Reading);
    }

    [Fact]
    public async Task OldObservationCannotReplaceNewAnchor()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 5, x: 70));
        await host.UpdateInputTargetAsync(Update("first", 4, x: 10));
        Assert.Equal(70, (await host.GetUiStateAsync(new ImeSessionId("first"))).Anchor?.Position?.ClientX);
    }

    [Fact]
    public async Task ReusedContextHandleRejectsOldActivation()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        await host.UpdateInputTargetAsync(Update("replacement", 2));
        Assert.False((await host.UpdateInputTargetAsync(Update("first", 3))).Accepted);
    }

    [Fact]
    public async Task ReusedContextHandleRejectsOldKey()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        await host.UpdateInputTargetAsync(Update("replacement", 2));
        var response = await host.ProcessKeyAsync
        (
            new ImeProcessKeyRequest
            (
                new(ImeKeyKind.Character, 'n'), new("first")
            )
        );
        Assert.False(response.Result.Handled);
    }

    [Fact]
    public async Task ReusedContextHandleRejectsOldComposition()
    {
        using var host = CreateHost();
        await host.UpdateInputTargetAsync(Update("first", 1));
        await host.UpdateInputTargetAsync(Update("replacement", 2));
        var response = await host.SetCompositionAsync(new ImeSetCompositionRequest("ni", new("first")));
        Assert.False(response.Result.Handled);
    }

    [Fact]
    public void TargetUpdateAotRoundTripPreservesFullExclusionRectangle()
    {
        var update = Update("first", 1);
        var json = JsonSerializer.Serialize(update, XiaoXiImeIpcJsonSerializerContext.Default.ImeInputTargetUpdate);
        Assert.Equal
            (update, JsonSerializer.Deserialize(json, XiaoXiImeIpcJsonSerializerContext.Default.ImeInputTargetUpdate));
    }

    [Fact]
    public void PlacementClampedAtBottomAvoidsExclusionAbove()
    {
        Assert.Equal
        (
            new PixelPoint(100, 600), CandidateWindowPlacement.Calculate
            (
                new PixelPoint(100, 850), 800, new Size(200, 200), 1,
                new PixelRect(0, 0, 1000, 900), new PixelRect(0, 800, 500, 100)
            )
        );
    }

    [Fact]
    public void PlacementUsesFreeSideWhenNeitherVerticalSideFits()
    {
        Assert.Equal
        (
            new PixelPoint(500, 400), CandidateWindowPlacement.Calculate
            (
                new PixelPoint(100, 400), 0, new Size(200, 200), 1,
                new PixelRect(0, 0, 1000, 900), new PixelRect(0, 0, 500, 900)
            )
        );
    }
}