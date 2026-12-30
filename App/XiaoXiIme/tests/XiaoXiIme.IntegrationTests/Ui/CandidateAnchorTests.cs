using System.Text.Json;
using Avalonia;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeHost;
using XiaoXiIme.ImeIpc;
using XiaoXiIme.ImeUi.Avalonia;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.IntegrationTests;

public class CandidateAnchorTests
{
    [Theory]
    [InlineData(248, 14, true, 262)]
    [InlineData(234, 14, true, 248)]
    [InlineData(248, 14, false, 248)]
    [InlineData(262, 0, false, 262)]
    public void AutomationCaret_UsesPhysicalInsertionEdge(int left, int width, bool previous, int x)
    {
        var editor = new PixelRect(209, 48, 985, 32);
        var caret = CandidateWindowPlacement.ResolveCaret(editor, [left, 54, width, 18], previous);
        Assert.Equal(new PixelRect(x, 54, 0, 18), caret);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(100, 54, 14, 18)]
    [InlineData(248, 78, 14, 18)]
    [InlineData(double.NaN, 54, 14, 18)]
    public void AutomationCaret_RejectsInvalidGeometry(double x, double y, double width, double height)
    {
        var editor = new PixelRect(209, 48, 985, 32);
        Assert.Null(CandidateWindowPlacement.ResolveCaret(editor, [x, y, width, height]));
    }

    [Fact]
    public void AutomationCaret_EmptyRangeHasNoPosition()
    {
        Assert.Null(CandidateWindowPlacement.ResolveCaret(new PixelRect(209, 48, 985, 32), []));
    }

    private static ImeHostService CreateHost() => new
    (
        productSettingsPath: Path.Combine
            (Path.GetTempPath(), "XiaoXiIme-anchor-tests", Guid.NewGuid().ToString("N"), "settings.json")
    );

    [Theory]
    [InlineData(1, 900, 900, 800, 700)]
    [InlineData(1.5, 900, 900, 700, 650)]
    [InlineData(2, 900, 900, 600, 600)]
    [InlineData(1, 0, 0, 0, 0)]
    public void Placement_UsesPhysicalSizeAndFlipsAtBottom(double scaling, int x, int y, int expectedX, int expectedY)
    {
        var result = CandidateWindowPlacement.Calculate
        (
            new PixelPoint(x, y), y - 100,
            new Size(200, 100), scaling, new PixelRect(0, 0, 1000, 900)
        );
        Assert.Equal(new PixelPoint(expectedX, expectedY), result);
    }

    [Fact]
    public void Placement_ShrinkingContentDoesNotReturnToBottomOrRightEdge()
    {
        var point = new PixelPoint(4200, 1277);
        var workArea = new PixelRect(1920, 0, 2560, 1380);
        var first = CandidateWindowPlacement.Calculate(point, 1250, new Size(519.2, 90.4), 1.25, workArea);

        var next = CandidateWindowPlacement.Calculate(point, 1250, new Size(320, 58.4), 1.25, workArea, previous: first);

        Assert.Equal(new PixelPoint(3831, 1137), next);
    }

    [Fact]
    public void Placement_GrowthMovesOnlyTheConstrainedAxis()
    {
        var position = CandidateWindowPlacement.Calculate(new PixelPoint(900, 850), 820, new Size(400, 110),
            1, new PixelRect(0, 0, 1000, 900), previous: new PixelPoint(700, 700));

        Assert.Equal(new PixelPoint(600, 700), position);
    }

    [Fact]
    public void Placement_NegativeMonitorOriginIsPreserved()
    {
        Assert.Equal
        (
            new PixelPoint(-1800, -100), CandidateWindowPlacement.Calculate
            (
                new PixelPoint(-1800, -100), -100, new Size(200, 100), 1,
                new PixelRect(-1920, -200, 1920, 1080)
            )
        );
    }

    [Fact]
    public void Placement_OversizeWindowClampsToWorkAreaOrigin()
    {
        Assert.Equal
        (
            new PixelPoint(10, 20), CandidateWindowPlacement.Calculate
            (
                new PixelPoint(100, 100), 100, new Size(2000, 2000), 2,
                new PixelRect(10, 20, 1000, 900)
            )
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void Placement_InvalidScalingIsRejected(double scaling)
    {
        Assert.Throws<ArgumentOutOfRangeException>
        (() => CandidateWindowPlacement.Calculate
            (
                default, 0, new Size(100, 100), scaling, new PixelRect(0, 0, 1000, 900)
            )
        );
    }

    [Fact]
    public void Anchor_AotJsonRoundTripPreservesIdentityAndZeroCoordinate()
    {
        var request = new ImeProcessKeyRequest
        (
            new ImeKey(ImeKeyKind.Character, 'n'), new("first"),
            Anchor: new ImeCandidateAnchor
            (
                new ImeInputTargetIdentity(new("first"), 123, 1, 2, "test-window", 42), 7,
                new ImeAnchorPosition(ImeAnchorSource.SystemCaret, 0, 200, 180, 144),
                CompositionStartSequence: 5
            )
        );
        var json = JsonSerializer.Serialize(request, XiaoXiImeIpcJsonSerializerContext.Default.ImeProcessKeyRequest);
        Assert.Equal
            (request, JsonSerializer.Deserialize(json, XiaoXiImeIpcJsonSerializerContext.Default.ImeProcessKeyRequest));
    }

    [Fact]
    public async Task Host_TwoSessionsKeepIndependentAnchors()
    {
        using var host = CreateHost();
        var first = new ImeSessionId("first");
        var second = new ImeSessionId("second");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), first, Anchor: CreateAnchor(first, 100)));
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), second, Anchor: CreateAnchor(second, 500)));
        Assert.Equal(100, (await host.GetUiStateAsync(first)).Anchor?.Position?.ClientX);
    }

    [Fact]
    public async Task Host_MismatchedIdentityDoesNotReuseOldAnchor()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), session, Anchor: CreateAnchor(session, 100)));
        await host.ProcessKeyAsync
        (
            new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'i'), session, Anchor: CreateAnchor(new("second"), 500))
        );
        Assert.Null((await host.GetUiStateAsync(session)).Anchor);
    }

    [Fact]
    public async Task Host_ResetSessionClearsAnchor()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), session, Anchor: CreateAnchor(session, 100)));
        await host.ResetSessionAsync(session);
        Assert.Null((await host.GetUiStateAsync(session)).Anchor);
    }

    [Fact]
    public void InvalidWindow_DoesNotProducePhysicalCoordinates()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.False(InputTargetMethods.TryGetPhysicalPoint(0, 100, 200, out _));
    }

    [Fact]
    public async Task Host_FocusReturnRestoresFirstSessionWithoutNewKey()
    {
        using var host = CreateHost();
        var first = new ImeSessionId("first");
        var second = new ImeSessionId("second");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), first, Anchor: CreateAnchor(first, 100)));
        await host.ProcessKeyAsync
        (
            new ImeProcessKeyRequest
            (
                new(ImeKeyKind.Character, 'i'), second,
                Anchor: CreateAnchor(second, 500, windowHandle: 456)
            )
        );

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(FocusWindowHandle: 123, FocusProcessId: 1));

        Assert.Equal(first, state.SessionId);
    }

    [Fact]
    public async Task Host_UnknownFocusDoesNotReturnLastActiveCandidates()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), session, Anchor: CreateAnchor(session, 100)));

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(FocusWindowHandle: 123, FocusProcessId: 2));

        Assert.Null(state.Anchor);
    }

    [Fact]
    public async Task Host_ExplicitSessionIgnoresFocusFilter()
    {
        using var host = CreateHost();
        var session = new ImeSessionId("first");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), session, Anchor: CreateAnchor(session, 100)));

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(session, 456, 2));

        Assert.Equal(100, state.Anchor?.Position?.ClientX);
    }

    [Fact]
    public async Task Host_AmbiguousTargetDoesNotSelectAnotherSession()
    {
        using var host = CreateHost();
        var first = new ImeSessionId("first");
        var second = new ImeSessionId("second");
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'n'), first, Anchor: CreateAnchor(first, 100)));
        await host.ProcessKeyAsync
            (new ImeProcessKeyRequest(new(ImeKeyKind.Character, 'i'), second, Anchor: CreateAnchor(second, 500)));

        var state = await host.GetUiStateAsync(new ImeUiStateRequest(FocusWindowHandle: 123, FocusProcessId: 1));

        Assert.Null(state.Anchor);
    }

    private static ImeCandidateAnchor CreateAnchor(ImeSessionId session, int x, long windowHandle = 123) =>
        new(new(session, windowHandle, 1, 2), 1, new(ImeAnchorSource.SystemCaret, x, 200, 180, 96));
}