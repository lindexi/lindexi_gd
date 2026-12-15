using System.Resources;

namespace FFmpeg.PlayerDemo;

internal static class Strings
{
    private static readonly ResourceManager s_resources = new("FFmpeg.PlayerDemo.Strings", typeof(Strings).Assembly);

    public static string Title => Get(nameof(Title));
    public static string Open => Get(nameof(Open));
    public static string Ready => Get(nameof(Ready));
    public static string Play => Get(nameof(Play));
    public static string Pause => Get(nameof(Pause));
    public static string Stop => Get(nameof(Stop));
    public static string Mute => Get(nameof(Mute));
    public static string Unmute => Get(nameof(Unmute));
    public static string Volume => Get(nameof(Volume));
    public static string Rate => Get(nameof(Rate));
    public static string Loop => Get(nameof(Loop));
    public static string LoopOff => Get(nameof(LoopOff));
    public static string Fullscreen => Get(nameof(Fullscreen));
    public static string ExitFullscreen => Get(nameof(ExitFullscreen));
    public static string Seek => Get(nameof(Seek));
    public static string SeekUnavailable => Get(nameof(SeekUnavailable));

    internal static string Filter => Get(nameof(Filter));
    internal static string Opening => Get(nameof(Opening));
    internal static string Ended => Get(nameof(Ended));
    internal static string NoFrame => Get(nameof(NoFrame));
    internal static string Timeout => Get(nameof(Timeout));

    public static string More => Get(nameof(More));
    public static string Feedback => Get(nameof(Feedback));
    public static string FeedbackPrivacy => Get(nameof(FeedbackPrivacy));
    public static string Subtitles => Get(nameof(Subtitles));

    internal static string Get(string key) => s_resources.GetString(key) ?? key;
}
