using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FFmpeg.PlayerDemo;

internal sealed partial class SubRipTrack
{
    private sealed record Cue(TimeSpan Start, TimeSpan End, string Text);

    private readonly Cue[] _cues;
    private readonly TimeSpan[] _maximumEnds;

    private SubRipTrack(List<Cue> cues)
    {
        _cues = cues.OrderBy(cue => cue.Start).ToArray();
        _maximumEnds = new TimeSpan[_cues.Length];
        TimeSpan end = TimeSpan.Zero;
        for (int i = 0; i < _cues.Length; i++)
        {
            if (_cues[i].End > end) end = _cues[i].End;
            _maximumEnds[i] = end;
        }
    }

    internal static async Task<SubRipTrack> LoadAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (stream.Length > 4 * 1024 * 1024) throw new FormatException(Strings.Current.SubtitleSize);

        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        string text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return Parse(text, cancellationToken);
    }

    private static SubRipTrack Parse(string text, CancellationToken cancellationToken)
    {
        using var reader = new StringReader(text);
        var cues = new List<Cue>();
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out _)) line = reader.ReadLine();
            var timing = TimingPattern().Match(line ?? string.Empty);
            if (!timing.Success || !TryTime(timing.Groups[1].Value, out var start) ||
                !TryTime(timing.Groups[2].Value, out var end) || end <= start)
            {
                throw new FormatException(Strings.Current.SubtitleInvalid);
            }

            var body = new StringBuilder();
            while (!string.IsNullOrWhiteSpace(line = reader.ReadLine()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (body.Length != 0) body.Append('\n');
                body.Append(FormattingPattern().Replace(line, string.Empty));
            }

            string caption = body.ToString().Trim();
            if (caption.Length == 0) throw new FormatException(Strings.Current.SubtitleInvalid);
            cues.Add(new Cue(start, end, caption));
        }

        return cues.Count == 0 ? throw new FormatException(Strings.Current.SubtitleInvalid) : new SubRipTrack(cues);
    }

    internal string GetText(TimeSpan position)
    {
        int low = 0, high = _cues.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_cues[middle].Start <= position) low = middle + 1;
            else high = middle;
        }

        int last = low - 1;
        int first = last;
        while (first >= 0 && _maximumEnds[first] > position) first--;
        string? single = null;
        StringBuilder? combined = null;
        for (int i = first + 1; i <= last; i++)
        {
            if (_cues[i].End <= position) continue;
            if (single == null) single = _cues[i].Text;
            else
            {
                combined ??= new StringBuilder(single);
                combined.Append('\n').Append(_cues[i].Text);
            }
        }

        return combined?.ToString() ?? single ?? string.Empty;
    }

    private static bool TryTime(string text, out TimeSpan time)
    {
        time = default;
        if (!int.TryParse(text.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours) ||
            !TimeSpan.TryParseExact(text.AsSpan(3), @"mm\:ss\,fff", CultureInfo.InvariantCulture, out var remainder))
        {
            return false;
        }

        time = TimeSpan.FromHours(hours) + remainder;
        return true;
    }

    [GeneratedRegex(@"^\s*([0-9]{2}:[0-9]{2}:[0-9]{2},[0-9]{3})\s*-->\s*([0-9]{2}:[0-9]{2}:[0-9]{2},[0-9]{3})(?:\s+.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TimingPattern();

    [GeneratedRegex(@"</?(?:b|i|u|s|font)(?:\s+[^<>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FormattingPattern();
}
