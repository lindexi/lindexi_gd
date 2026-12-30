using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using SkiaSharp;
using XiaoXiIme.ImeUi.Avalonia.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace XiaoXiIme.ImeUi.Avalonia.Tests;

internal sealed class TestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        using var font = SKFontManager.Default.MatchCharacter('希')
            ?? throw new InvalidOperationException("截图测试需要安装中文字体，如微软雅黑或思源黑体。");
        return AppBuilder.Configure<TestApp>()
            .UseSkia()
            .With(new FontManagerOptions { DefaultFamilyName = font.FamilyName })
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
