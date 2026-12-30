using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MediaPlayerDemo.Subtitles;

internal static partial class EmbeddedSubtitleReader
{
    private sealed partial class Reader
    {
        private const long Cluster = 0x1F43B675;
        private long _timestampScale = 1_000_000;
        private readonly Dictionary<long, MatroskaTrack> _subtitles = [];

        private sealed class MatroskaTrack(string codec, string name, string? language, long duration, long delay)
        {
            internal string Codec { get; } = codec;
            internal string Name { get; } = name;
            internal string? Language { get; } = language;
            internal long DefaultDuration { get; } = duration;
            internal long Delay { get; } = delay;
            internal List<Cue> Cues { get; } = [];
            internal int Pending { get; set; } = -1;
        }

        private long VInt(ref long offset, long end, bool identifier = false, bool size = false)
        {
            var first = Number(offset++, 1, end);
            if (first == 0)
            {
                throw Invalid(offset - 1, "VInt");
            }

            var marker = 128;
            var extra = 0;
            while ((first & marker) == 0)
            {
                marker >>= 1;
                extra++;
            }

            if (identifier && extra > 3)
            {
                throw Invalid(offset - 1, "ElementId");
            }

            var value = identifier ? first : first ^ marker;
            if (extra > 0)
            {
                value = (value << (extra * 8)) | Number(offset, extra, end);
            }

            offset += extra;
            return size && value == (1L << (7 * (extra + 1))) - 1 ? -1 : value;
        }

        private IEnumerable<Element> Elements(long offset, long end, bool openCluster = false)
        {
            while (offset < end)
            {
                var id = VInt(ref offset, end, true);
                if (openCluster && id is Cluster or 0x1549A966 or 0x1654AE6B or 0x1C53BB6B or 0x114D9B74 or 0x1254C367
                        or 0x1941A469 or 0x1043A770)
                {
                    yield break;
                }

                var size = VInt(ref offset, end, size: true);
                if (size > end - offset)
                {
                    throw Invalid(offset, "ElementSize");
                }

                var limit = size < 0 ? end : offset + size;
                if (size < 0 && id == Cluster)
                {
                    limit = offset;
                    foreach (var child in Elements(offset, end, true))
                    {
                        limit = child.End;
                    }
                }

                yield return new Element(id, offset, limit);
                offset = limit;
            }
        }

        private long Integer
            (Element e) => e.Size <= 8
            ? e.Size == 0 ? 0 : Number(e.Start, (int)e.Size, e.End)
            : throw Invalid(e.Start, "UnsignedInteger");

        private string StringValue(Element e) => Text(e.Start, e.Size, e.End);

        private void ReadMatroska()
        {
            var segment = Elements(0, _length).FirstOrDefault(e => e.Id == 0x18538067);
            var clusters = new List<Element>();
            foreach (var item in Elements(segment.Start, segment.End))
            {
                switch (item.Id)
                {
                    case 0x1549A966:
                        foreach (var field in Elements(item.Start, item.End))
                        {
                            if (field.Id == 0x2AD7B1)
                            {
                                _timestampScale = Integer(field);
                            }
                        }

                        break;
                    case 0x1654AE6B:
                        foreach (var entry in Elements(item.Start, item.End))
                        {
                            if (entry.Id == 0xAE)
                            {
                                ReadMatroskaTrack(entry);
                            }
                        }

                        if (_subtitles.Count == 0)
                        {
                            return;
                        }

                        break;
                    case Cluster: clusters.Add(item); break;
                }
            }

            if (_subtitles.Count == 0)
            {
                return;
            }

            foreach (var cluster in clusters)
            {
                long timestamp = 0;
                foreach (var item in Elements(cluster.Start, cluster.End))
                {
                    if (item.Id == 0xE7)
                    {
                        timestamp = Integer(item);
                    }
                    else if (item.Id == 0xA3)
                    {
                        ReadBlock(item, timestamp, null);
                    }
                    else if (item.Id == 0xA0)
                    {
                        Element block = default;
                        long? duration = null;
                        foreach (var child in Elements(item.Start, item.End))
                        {
                            if (child.Id == 0xA1)
                            {
                                block = child;
                            }
                            else if (child.Id == 0x9B)
                            {
                                duration = Integer(child);
                            }
                        }

                        if (block.Size > 0)
                        {
                            ReadBlock(block, timestamp, duration);
                        }
                    }
                }
            }

            foreach (var track in _subtitles.Values)
            {
                AddTrack(track.Name, track.Language, track.Codec, track.Cues);
            }
        }

        private void ReadMatroskaTrack(Element entry)
        {
            long number = 0, duration = 0, delay = 0;
            string name = "", codec = "", language = "eng";
            string? ietf = null;
            var encoded = false;
            foreach (var field in Elements(entry.Start, entry.End))
            {
                switch (field.Id)
                {
                    case 0x83:
                        if (Integer(field) != 17)
                        {
                            return;
                        }

                        break;
                    case 0xD7: number = Integer(field); break;
                    case 0x86: codec = StringValue(field); break;
                    case 0x536E: name = StringValue(field); break;
                    case 0x22B59C: language = StringValue(field); break;
                    case 0x22B59D: ietf = StringValue(field); break;
                    case 0x23E383: duration = Integer(field); break;
                    case 0x56AA: delay = Integer(field); break;
                    case 0x6D80: encoded = true; break;
                }
            }

            if (encoded || codec is not ("S_TEXT/UTF8" or "S_TEXT/ASS" or "S_TEXT/SSA" or "S_ASS" or "S_SSA"
                    or "S_TEXT/WEBVTT" or "D_WEBVTT/SUBTITLES" or "D_WEBVTT/CAPTIONS"))
            {
                Trace.WriteLine($"[EmbeddedSubtitleReader][SkipTrack] Number={number} Codec={codec} Encoded={encoded}");
                return;
            }

            _subtitles[number] = new MatroskaTrack(codec, name, ietf ?? language, duration, delay);
        }

        private void ReadBlock(Element block, long timestamp, long? duration)
        {
            var offset = block.Start;
            var number = VInt(ref offset, block.End);
            if (!_subtitles.TryGetValue(number, out var track))
            {
                return;
            }

            var relative = unchecked((short)Number(offset, 2, block.End));
            var flags = Number(offset + 2, 1, block.End);
            offset += 3;
            if ((flags & 6) != 0 || block.End - offset > MaxTextBytes)
            {
                Trace.WriteLine
                    ($"[EmbeddedSubtitleReader][SkipBlock] Offset={offset} Flags={flags} Size={block.End - offset}");
                return;
            }

            var start = TimeSpan.FromTicks(checked(((timestamp + relative) * _timestampScale - track.Delay) / 100));
            if (track.Pending >= 0)
            {
                var pending = track.Cues[track.Pending];
                if (start > pending.Start)
                {
                    track.Cues[track.Pending] = pending with { End = start };
                }

                track.Pending = -1;
            }

            var text = Text(offset, block.End - offset, block.End);
            if (track.Codec.StartsWith("D_WEBVTT/", StringComparison.Ordinal))
            {
                var lines = text.ReplaceLineEndings("\n").Split('\n', 3);
                text = lines[^1];
            }

            text = Clean(text, track.Codec is "S_TEXT/ASS" or "S_TEXT/SSA" or "S_ASS" or "S_SSA");
            if (text.Length == 0)
            {
                return;
            }

            var nanos = duration.HasValue ? checked(duration.Value * _timestampScale) : track.DefaultDuration;
            // SimpleBlock has no end timestamp. Use the next block, with a finite fallback for the last cue.
            var end = start + (nanos == 0 ? TimeSpan.FromSeconds(5) : TimeSpan.FromTicks(nanos / 100));
            if (end <= TimeSpan.Zero || end <= start)
            {
                return;
            }

            if (nanos == 0)
            {
                track.Pending = track.Cues.Count;
            }

            track.Cues.Add(new Cue(start < TimeSpan.Zero ? TimeSpan.Zero : start, end, text));
        }
    }
}
