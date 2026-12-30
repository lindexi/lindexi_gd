using DotNetCampus.Localizations;

namespace FFmpeg.PlayerDemo;

[LocalizedConfiguration
(
    Default = "zh-Hans", EnsureKeysIdentical = true, DependencyMode = DependencyMode.NestedSource,
    NotificationMode = NotificationMode.CurrentCulturePropertyChanged
)]
internal static partial class Strings
{
    // x:Static 需要直接访问静态字符串属性。
    public static string Title => Current.Title;
    public static string Open => Current.Open;
    public static string Ready => Current.Ready;
    public static string Play => Current.Play;
    public static string Pause => Current.Pause;
    public static string Stop => Current.Stop;
    public static string Mute => Current.Mute;
    public static string Unmute => Current.Unmute;
    public static string Volume => Current.Volume;
    public static string Rate => Current.Rate;
    public static string Loop => Current.Loop;
    public static string LoopOff => Current.LoopOff;
    public static string Fullscreen => Current.Fullscreen;
    public static string ExitFullscreen => Current.ExitFullscreen;
    public static string Seek => Current.Seek;
    public static string SeekUnavailable => Current.SeekUnavailable;
    public static string More => Current.More;
    public static string Feedback => Current.Feedback;
    public static string FeedbackPrivacy => Current.FeedbackPrivacy;
    public static string Subtitles => Current.Subtitles;

    internal static string Filter => Current.Filter;
    internal static string Opening => Current.Opening;
    internal static string Ended => Current.Ended;
    internal static string NoFrame => Current.NoFrame;
    internal static string Timeout => Current.Timeout;
}
