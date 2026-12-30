using Avalonia;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using XiaoXiIme.ImeUi.Avalonia;
using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeCore;

namespace XiaoXiIme.IntegrationTests;

[Collection(nameof(CandidateWindowScreenshotCollection))]
public class CandidateWindowScreenshotTests(CandidateWindowScreenshotFixture fixture)
{
    [Fact(Timeout = 10_000)]
    public async Task CandidateWindow_WhenRenderedHeadlesslyThenWritesDesignScreenshot()
    {
        var screenshotPath = GetScreenshotPath("candidate-window.png");

        await fixture.Session.Dispatch
        (
            () =>
            {
                var window = new CandidateWindow
                {
                    DataContext = CreateState(),
                };
                window.Show();

                using var bitmap = window.CaptureRenderedFrame();
                Assert.NotNull(bitmap);
                Assert.InRange(bitmap.PixelSize.Width, 320, 760);
                Assert.InRange(bitmap.PixelSize.Height, 70, 140);

                Directory.CreateDirectory(Path.GetDirectoryName(screenshotPath)!);
                bitmap.Save(screenshotPath);
                window.Close();
            }, CancellationToken.None
        );

        Assert.True(new FileInfo(screenshotPath).Length > 0);
    }

    [Theory(Timeout = 10_000)]
    [InlineData("/zzc ", "", "", "start")]
    [InlineData("/zzc shi de", "是", "de", "select")]
    [InlineData("/zzc shi de ", "是的", "", "finish")]
    public async Task WordCreationShowsConfirmedTextAndReading(string keys, string text, string input, string stage)
    {
        var context = new ImeContext(new UserDictionary(new InMemoryImeDictionary(new ImeLexicon(
            [new("是", "shi", 100), new("的", "de", 90)], [], ImeProjectionDefinition.FullPinyin, 1))));
        foreach (var key in keys)
        {
            context.ProcessKey(key == ' ' ? new ImeKey(ImeKeyKind.Space) : ImeKey.FromCharacter(key));
        }

        var state = CandidateWindowStateMapper.Map(ImeUiState.FromSnapshot(context.Snapshot));
        Assert.Equal((true, "自造词", text, input, text + input), (state.IsVisible, state.ModeLabel,
            state.ConfirmedText, state.CompositionText, context.Snapshot.Composition.DisplayText));
        var path = GetScreenshotPath($"word-creation-{stage}.png");
        await fixture.Session.Dispatch(() =>
        {
            var window = new CandidateWindow { DataContext = state };
            window.Show();
            using var bitmap = window.CaptureRenderedFrame();
            Assert.NotNull(bitmap);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bitmap.Save(path);
            window.Close();
        }, CancellationToken.None);
    }

    [Fact(Timeout = 10_000)]
    public async Task ReopenedWindowUsesCurrentContentAtBottomRight()
    {
        await fixture.Session.Dispatch(() =>
        {
            var window = new CandidateWindow();
            try
            {
                var screen = Assert.Single(window.Screens.All);
                var area = screen.WorkingArea;
                var point = new PixelPoint(area.Right - 10, area.Bottom - 10);
                var state = CreateState();
                window.Present(state with { Candidates = [] }, point, point.Y - 20, null);
                window.Hide();
                Assert.Equal(CandidatePresentationResult.Presented, window.Present(state, point, point.Y - 20, null));
                var initial = window.Position;
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.Equal(new PixelPoint(area.Right - frame.PixelSize.Width, point.Y - 20 - frame.PixelSize.Height), initial);
                Assert.Equal(initial, window.Position);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact(Timeout = 10_000)]
    public async Task ReadingOnlyReservesSpaceForCandidatesNearBottom()
    {
        await fixture.Session.Dispatch(() =>
        {
            var window = new CandidateWindow();
            try
            {
                var area = Assert.Single(window.Screens.All).WorkingArea;
                var point = new PixelPoint(area.X + 10, area.Bottom - 70);
                var state = CreateState();
                window.Present(state with { Candidates = [] }, point, point.Y - 20, null);
                var initial = window.Position;
                window.Present(state, point, point.Y - 20, null);

                Assert.True(initial.Y < point.Y - 20);
                Assert.Equal(initial, window.Position);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact(Timeout = 10_000)]
    public async Task EquivalentCandidateListsSkipPresentation()
    {
        await fixture.Session.Dispatch(() =>
        {
            var window = new CandidateWindow();
            try
            {
                window.Present(CreateState(), new PixelPoint(100, 100), 80, null);
                Assert.Equal(CandidatePresentationResult.Unchanged, window.Present(CreateState(), new PixelPoint(100, 100), 80, null));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static CandidateWindowViewState CreateState()
    {
        return new CandidateWindowViewState
        (
            IsVisible: true,
            CompositionText: "nihao",
            Candidates:
            [
                new CandidateWindowCandidateViewModel(1, 0, "你好", "ni hao", true),
                new CandidateWindowCandidateViewModel(2, 1, "拟好", "ni hao", false),
                new CandidateWindowCandidateViewModel(3, 2, "你号", "ni hao", false),
                new CandidateWindowCandidateViewModel(4, 3, "尼豪", "ni hao", false),
                new CandidateWindowCandidateViewModel(5, 4, "倪浩", "ni hao", false),
            ],
            Selection: 0,
            PageStart: 0,
            PageSize: 5,
            CurrentPage: 1,
            TotalPages: 2,
            GuidelineText: string.Empty
        );
    }

    private static string GetScreenshotPath(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "data", "dictionaries")))
        {
            directory = directory.Parent;
        }

        var projectRoot = directory?.FullName
                          ?? throw new DirectoryNotFoundException("Could not locate the XiaoXiIme project root.");
        return Path.Combine(projectRoot, "artifacts", "test-screenshots", fileName);
    }
}

[CollectionDefinition(nameof(CandidateWindowScreenshotCollection), DisableParallelization = true)]
public sealed class CandidateWindowScreenshotCollection : ICollectionFixture<CandidateWindowScreenshotFixture>;

public sealed class CandidateWindowScreenshotFixture : IDisposable
{
    public CandidateWindowScreenshotFixture()
    {
        Session = HeadlessUnitTestSession.StartNew(typeof(CandidateWindowHeadlessProgram));
    }

    public HeadlessUnitTestSession Session { get; }

    public void Dispose()
    {
        Session.Dispose();
    }
}

public static class CandidateWindowHeadlessProgram
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless
            (
                new AvaloniaHeadlessPlatformOptions
                {
                    UseHeadlessDrawing = false,
                }
            )
            .WithInterFont()
            .LogToTrace();
    }
}