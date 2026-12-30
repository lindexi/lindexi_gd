using MediaPlayerDemo.Subtitles;

namespace FFmpegDemo;

internal static class SubtitleCue
{
    internal static string At(IReadOnlyList<Cue> cues, TimeSpan position)
    {
        int left = 0, right = cues.Count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (cues[middle].Start <= position) left = middle + 1;
            else right = middle;
        }
        return left > 0 && position < cues[left - 1].End ? cues[left - 1].Text : string.Empty;
    }
}
