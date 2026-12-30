using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace MediaPlayerDemo.Subtitles;

internal sealed class SubtitleParser
{
    private const RegexOptions Options =
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;

    private static readonly Regex Clock = new(@"^(?:([0-9]+):)?([0-9]+):([0-9]{1,2})(?:[.,]([0-9]{1,7}))?$", Options);

    private static readonly Regex Markup = new
        (@"</?(?:b|i|u|s|font|c|v|lang|ruby|rt)(?:[.\s][^<>]*)?>|<[0-9:.]+>", Options);

    private static readonly Regex Overrides = new(@"\{\\[^{}]*\}", Options);
    private static readonly Regex Frames = new(@"^\{([0-9]+)\}\{([0-9]+)\}(.*)$", Options);
    private static readonly Regex Tenths = new(@"^\[([0-9]+)\]\[([0-9]+)\](.*)$", Options);
    private static readonly Regex FrameStyle = new(@"\{[ycfsohP]:[^{}]*\}", Options);
    private static readonly Regex WordTime = new(@"<[0-9]+:[0-9]{2}(?:[.:][0-9]+)?>", Options);

    private readonly string[] _lines;
    private readonly string _format;
    private readonly CancellationToken _cancellationToken;
    private readonly List<Cue> _cues = [];
    private int? _firstError;

    internal SubtitleParser(string text, string extension, CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
        _lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        _format = extension.Trim().TrimStart('.').ToUpperInvariant() switch
        {
            "VTT" or "WEBVTT" => "WebVTT",
            "SUB" => DetectSubFormat(),
            "SUBVIEWER" or "SBV" => "SubViewer",
            "MICRODVD" => "MicroDVD",
            "MPL" => "MPL2",
            var name => name
        };
    }

    private string DetectSubFormat()
    {
        foreach (var raw in _lines)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (Frames.IsMatch(line))
            {
                return "MicroDVD";
            }

            if (line.Equals("[SUBTITLE]", StringComparison.OrdinalIgnoreCase) ||
                TryTimeline(line, true, out _, out _))
            {
                return "SubViewer";
            }
        }

        return "MicroDVD/SubViewer";
    }

    internal IReadOnlyList<Cue> Parse()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var first = Array.FindIndex(_lines, line => !string.IsNullOrWhiteSpace(line));
        if (first < 0)
        {
            return Array.Empty<Cue>();
        }

        switch (_format)
        {
            case "SRT":
            case "WebVTT":
            case "SubViewer": ParseBlocks(); break;
            case "ASS":
            case "SSA": ParseDialogue(); break;
            case "MicroDVD":
            case "MPL2": ParsePairs(); break;
            case "LRC": ParseLyrics(); break;
        }

        _cancellationToken.ThrowIfCancellationRequested();
        if (_cues.Count == 0)
        {
            throw new FormatException(Context(_firstError ?? first));
        }

        return _cues.OrderBy(cue => cue.Start).ToArray();
    }

    private string Context
        (int index) => $"[SubtitleReader][Parse] Format={_format} Line={index + 1} Text={_lines[index]}";

    private void Invalid(int index)
    {
        _firstError ??= index;
        Trace.WriteLine(Context(index));
    }

    private void Add(int index, TimeSpan start, TimeSpan end, string text)
    {
        if (end <= start || string.IsNullOrWhiteSpace(text))
        {
            Invalid(index);
            return;
        }

        _cues.Add(new Cue(start, end, text.Trim()));
    }

    private static bool Number(string value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private static bool TryClock(string value, out TimeSpan result)
    {
        result = default;
        var match = Clock.Match(value.Trim());
        var hours = 0;
        if (!match.Success || (match.Groups[1].Success && !Number(match.Groups[1].Value, out hours)) ||
            !Number(match.Groups[2].Value, out var minutes) || (match.Groups[1].Success && minutes >= 60) ||
            !Number(match.Groups[3].Value, out var seconds) || seconds >= 60 ||
            !Number(match.Groups[4].Value.PadRight(7, '0'), out var fraction))
        {
            return false;
        }

        var total = (hours * 60L + minutes) * 60 + seconds;
        if (total > (long.MaxValue - fraction) / TimeSpan.TicksPerSecond)
        {
            return false;
        }

        result = TimeSpan.FromTicks(total * TimeSpan.TicksPerSecond + fraction);
        return true;
    }

    private static bool TryTimeline(string line, bool subViewer, out TimeSpan start, out TimeSpan end)
    {
        start = end = default;
        var separator = subViewer ? "," : "-->";
        var split = line.IndexOf(separator, StringComparison.Ordinal);
        if (split < 0 || !TryClock(line[..split], out start))
        {
            return false;
        }

        var right = line[(split + separator.Length)..].Trim();
        var settings = right.AsSpan().IndexOfAny(' ', '\t');
        return TryClock(settings < 0 ? right : right[..settings], out end);
    }

    private static string PlainText(string text)
    {
        text = Regex.Replace(text, @"<br\s*/?>", "\n", Options);
        return WebUtility.HtmlDecode(Markup.Replace(text, string.Empty));
    }

    private void ParseBlocks()
    {
        var subViewer = _format == "SubViewer";
        var webVtt = _format == "WebVTT";
        for (var i = 0; i < _lines.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var line = _lines[i].Trim();
            if (line.Length == 0 || (subViewer && line.StartsWith('[')))
            {
                continue;
            }

            if (webVtt && (line is "STYLE" or "REGION" or "NOTE" || line.StartsWith
                               ("NOTE ", StringComparison.Ordinal) ||
                           line.StartsWith("NOTE\t", StringComparison.Ordinal)))
            {
                while (i + 1 < _lines.Length && !string.IsNullOrWhiteSpace(_lines[i + 1]))
                {
                    i++;
                }

                continue;
            }

            if (webVtt && (line.StartsWith("WEBVTT", StringComparison.Ordinal) ||
                           line.StartsWith("X-TIMESTAMP-MAP=", StringComparison.Ordinal)))
            {
                continue;
            }

            if (!TryTimeline(line, subViewer, out var start, out var end))
            {
                if (!subViewer && (webVtt || Number(line, out _)) && !line.Contains("-->", StringComparison.Ordinal) &&
                    i + 1 < _lines.Length && _lines[i + 1].Contains("-->", StringComparison.Ordinal))
                {
                    continue;
                }

                Invalid(i);
                continue;
            }

            var timeline = i;
            while (i + 1 < _lines.Length && !string.IsNullOrWhiteSpace(_lines[i + 1]))
            {
                var next = _lines[i + 1];
                if (subViewer ? TryTimeline(next, true, out _, out _) : next.Contains("-->", StringComparison.Ordinal))
                {
                    break;
                }

                if (!subViewer && Number(next.Trim(), out _) && i + 2 < _lines.Length &&
                    _lines[i + 2].Contains("-->", StringComparison.Ordinal))
                {
                    break;
                }

                i++;
            }

            var text = string.Join("\n", _lines, timeline + 1, i - timeline);
            if (subViewer)
            {
                text = text.Replace("[br]", "\n", StringComparison.OrdinalIgnoreCase);
                text = Regex.Replace(text, @"\[(?:font|colf|size|style)\][^\[\r\n]*\n", string.Empty, Options);
            }

            if (!webVtt)
            {
                text = Overrides.Replace(text, string.Empty);
            }

            Add(timeline, start, end, PlainText(text));
        }
    }

    private void ParseDialogue()
    {
        var startColumn = 1;
        var endColumn = 2;
        var textColumn = 9;
        var events = true;
        for (var i = 0; i < _lines.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var line = _lines[i].Trim();
            if (line.StartsWith('['))
            {
                events = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase);
            }

            if (!events || line.Length == 0 || line.StartsWith(';') || line.StartsWith('['))
            {
                continue;
            }

            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var columns = line[7..].ToUpperInvariant().Split(',', StringSplitOptions.TrimEntries);
                var start = Array.IndexOf(columns, "START");
                var end = Array.IndexOf(columns, "END");
                var text = Array.IndexOf(columns, "TEXT");
                if (start < 0 || end < 0 || text != columns.Length - 1)
                {
                    Invalid(i);
                }
                else
                {
                    (startColumn, endColumn, textColumn) = (start, end, text);
                }

                continue;
            }

            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                if (!line.StartsWith("Comment:", StringComparison.OrdinalIgnoreCase))
                {
                    Invalid(i);
                }

                continue;
            }

            var fields = line[9..].Split(',', textColumn + 1);
            if (fields.Length <= textColumn || !TryClock(fields[startColumn], out var from) ||
                !TryClock(fields[endColumn], out var to))
            {
                Invalid(i);
                continue;
            }

            var content = Overrides.Replace(fields[textColumn], string.Empty)
                .Replace(@"\N", "\n").Replace(@"\n", "\n").Replace(@"\h", "\u00A0");
            Add(i, from, to, content);
        }
    }

    private void ParsePairs()
    {
        var microDvd = _format == "MicroDVD";
        var pattern = microDvd ? Frames : Tenths;
        var rate = microDvd ? 25m : 10m;
        for (var i = 0; i < _lines.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var line = _lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var match = pattern.Match(line);
            if (!match.Success || !Number(match.Groups[1].Value, out var start) ||
                !Number(match.Groups[2].Value, out var end))
            {
                Invalid(i);
                continue;
            }

            var text = match.Groups[3].Value;
            if (microDvd && start == end && start is 0 or 1)
            {
                if (decimal.TryParse
                    (
                        text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var fps
                    ) && fps >= 0.01m)
                {
                    rate = fps;
                }
                else
                {
                    Invalid(i);
                }

                continue;
            }

            text = microDvd ? FrameStyle.Replace(text, string.Empty) : text.Replace("|/", "|").TrimStart('/');

            TimeSpan Timestamp(int value) => TimeSpan.FromTicks
                ((long)decimal.Round(value * (decimal)TimeSpan.TicksPerSecond / rate));

            Add(i, Timestamp(start), Timestamp(end), PlainText(text.Replace('|', '\n')));
        }
    }

    private void ParseLyrics()
    {
        var entries = new List<(TimeSpan Start, string Text)>();
        var offset = 0;
        var times = new List<TimeSpan>();
        for (var i = 0; i < _lines.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var line = _lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && line.EndsWith(']'))
            {
                if (int.TryParse(line[8..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    offset = value;
                }
                else
                {
                    Invalid(i);
                }

                continue;
            }

            if (Regex.IsMatch(line, @"^\[[a-z]+:.*\]$", Options))
            {
                continue;
            }

            times.Clear();
            var position = 0;
            while (position < line.Length && line[position] == '[')
            {
                var close = line.IndexOf(']', position);
                if (close < 0)
                {
                    break;
                }

                var stamp = line[(position + 1)..close];
                if (!TryClock(stamp, out var time) || time > TimeSpan.MaxValue - TimeSpan.FromMilliseconds
                        (int.MaxValue + 5001L))
                {
                    break;
                }

                times.Add(time);
                position = close + 1;
                while (position < line.Length && char.IsWhiteSpace(line[position]))
                {
                    position++;
                }
            }

            if (times.Count == 0)
            {
                Invalid(i);
                continue;
            }

            var text = WordTime.Replace(line[position..], string.Empty).Trim();
            foreach (var time in times)
            {
                entries.Add((time, text));
            }
        }

        var shift = TimeSpan.FromMilliseconds(offset);
        var groups = entries.GroupBy(entry => entry.Start).OrderBy(group => group.Key).ToArray();
        for (var i = 0; i < groups.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var start = groups[i].Key - shift;
            var end = i + 1 < groups.Length ? groups[i + 1].Key - shift : start + TimeSpan.FromSeconds(5);
            if (end <= TimeSpan.Zero)
            {
                continue;
            }

            foreach (var entry in groups[i])
            {
                if (entry.Text.Length != 0)
                {
                    _cues.Add(new Cue(start < TimeSpan.Zero ? TimeSpan.Zero : start, end, entry.Text));
                }
            }
        }
    }
}
