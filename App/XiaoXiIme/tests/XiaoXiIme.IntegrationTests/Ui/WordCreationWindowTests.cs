using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using XiaoXiIme.ImeHost;
using XiaoXiIme.ImeIpc;
using XiaoXiIme.ImeUi.Avalonia;

namespace XiaoXiIme.IntegrationTests;

[Collection(nameof(ProductionDictionaryCollection))]
public sealed class WordCreationWindowTests(ProductionDictionaryFixture fixture)
{
    [Fact(Timeout = 60_000)]
    public async Task WordCreationWindowPreservesCorrectionsAcrossFailedSaveAndRetry()
    {
        var root = Path.Combine(fixture.HostRoot, Guid.NewGuid().ToString("N"));
        var userPath = Path.Combine(root, "words.json");
        using var host = new ImeHostService(new XiaoXiImeIpcOptions($"Editor_{Guid.NewGuid():N}"),
            hostBaseDirectory: fixture.HostRoot, userDictionaryPath: userPath,
            productSettingsPath: Path.Combine(root, "settings.json"));
        Directory.CreateDirectory(userPath);
        using var session = HeadlessUnitTestSession.StartNew(typeof(CandidateWindowHeadlessProgram));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await session.Dispatch(async () =>
        {
            var window = new WordCreationWindow { Host = host };
            window.Show();
            var word = window.FindControl<TextBox>("Word")!;
            var reading = window.FindControl<TextBox>("Reading")!;
            var save = window.FindControl<Button>("Save")!;
            Assert.True(word.IsFocused);
            Assert.False(save.IsEnabled);
            Capture("initial");
            await window.Clipboard!.SetTextAsync("重庆银行");
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
            await WaitForAsync(() => save.IsEnabled);
            Assert.Equal("chong qing yin hang", reading.Text);
            Capture("paste");
            word.Text = "XYZ123";
            await WaitForAsync(() => reading.IsFocused);
            Assert.False(save.IsEnabled);
            Capture("unknown");
            reading.Text = "123";
            Assert.False(save.IsEnabled);
            word.Text = "重庆银行";
            reading.Text = "chong qing yin hang";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await WaitForAsync(() => window.FindControl<Canvas>("ErrorIcon")!.IsVisible);
            Assert.Equal("chong qing yin hang", reading.Text);
            Capture("failed");
            Directory.Delete(userPath);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await WaitForAsync(() => !window.IsVisible);
            Assert.True(File.Exists(userPath));

            async Task WaitForAsync(Func<bool> ready)
            {
                while (!ready()) await Task.Delay(20, timeout.Token);
            }

            void Capture(string state)
            {
                using var bitmap = window.CaptureRenderedFrame();
                Assert.NotNull(bitmap);
                bitmap.Save(Path.Combine(AppContext.BaseDirectory, $"word-editor-{state}.png"));
            }
        }, timeout.Token);
    }
}
