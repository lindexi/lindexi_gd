using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MediaPlayerDemo.Subtitles;

internal static partial class EmbeddedSubtitleReader
{
    private readonly record struct Box(string Type, long Start, long End);

    private sealed partial class Reader
    {
        private string FourCC(long offset, long end) => Text(offset, 4, end);

        private IEnumerable<Box> Boxes(long offset, long end)
        {
            while (offset < end)
            {
                var size = Number(offset, 4, end);
                var type = FourCC(offset + 4, end);
                var header = 8;
                if (size == 1)
                {
                    size = Number(offset + 8, 8, end);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - offset;
                }

                if (size < header || size > end - offset)
                {
                    throw Invalid(offset, type);
                }

                yield return new Box(type, offset + header, offset + size);
                offset += size;
            }
        }

        private Box Child
            (Box parent, string type) => Boxes(parent.Start, parent.End).FirstOrDefault(b => b.Type == type);

        private long Field(Box box, long index, int width = 4) => Number(box.Start + index, width, box.End);
        private int ScaleOffset(Box header) => Field(header, 0, 1) == 1 ? 20 : 12;

        private void ReadMp4()
        {
            var movie = Boxes(0, _length).FirstOrDefault(b => b.Type == "moov");
            if (movie == default || Child(movie, "mvex") != default)
            {
                return;
            }

            var header = Child(movie, "mvhd");
            var movieScale = header == default ? 0 : Field(header, ScaleOffset(header));
            foreach (var track in Boxes(movie.Start, movie.End))
            {
                if (track.Type == "trak")
                {
                    ReadMp4Track(track, movieScale);
                }
            }
        }

        private void ReadMp4Track(Box track, long movieScale)
        {
            var media = Child(track, "mdia");
            var handler = Child(media, "hdlr");
            if (handler != default && FourCC
                    (handler.Start + 8, handler.End) is not ("subt" or "sbtl" or "text" or "clcp"))
            {
                return;
            }

            var table = Child(Child(media, "minf"), "stbl");
            var descriptions = Child(table, "stsd");
            if (descriptions == default || Field(descriptions, 4) == 0)
            {
                return;
            }

            var codecs = Boxes(descriptions.Start + 8, descriptions.End).Select(b => b.Type).ToArray();
            var codec = codecs.FirstOrDefault(c => c is "tx3g" or "text" or "wvtt");
            if (codec == null)
            {
                Trace.WriteLine
                    ($"[EmbeddedSubtitleReader][SkipTrack] Offset={track.Start} Codecs={string.Join(',', codecs)}");
                return;
            }

            var header = Child(media, "mdhd");
            var scaleOffset = ScaleOffset(header);
            var scale = Field(header, scaleOffset);
            if (scale == 0)
            {
                throw Invalid(header.Start, "TimeScale");
            }

            var packed = Field(header, scaleOffset == 12 ? 20 : 32, 2);
            var language = packed is 0 or >= 32768
                ? null
                : string.Concat
                (
                    (char)(96 + (packed >> 10)),
                    (char)(96 + ((packed >> 5) & 31)), (char)(96 + (packed & 31))
                );
            var extended = Child(media, "elng");
            if (extended != default)
            {
                language = Text(extended.Start + 4, extended.End - extended.Start - 4, extended.End);
            }

            var title = Child(Child(track, "udta"), "name");
            var name = title != default ? Text(title.Start, title.End - title.Start, title.End) :
                handler.End > handler.Start + 24 ? Text
                    (handler.Start + 24, handler.End - handler.Start - 24, handler.End) : "";
            var shift = EditShift(Child(Child(track, "edts"), "elst"), movieScale, scale);
            var cues = ReadSamples(table, codecs, scale, shift);
            AddTrack(name, language, codec, cues);
        }

        // Empty edits delay playback; media_time trims the beginning of the media timeline.
        private long EditShift(Box edits, long movieScale, long scale)
        {
            if (edits == default || movieScale == 0)
            {
                return 0;
            }

            var width = Field(edits, 0, 1) == 1 ? 8 : 4;
            var count = Field(edits, 4);
            long delay = 0;
            for (long i = 0; i < count; i++)
            {
                var index = 8 + i * (width * 2 + 4);
                var time = Field(edits, index + width, width);
                if (width == 4)
                {
                    time = unchecked((int)time);
                }

                if (time >= 0)
                {
                    return checked(Ticks(delay, movieScale) - Ticks(time, scale));
                }

                delay = checked(delay + Field(edits, index, width));
            }

            return 0;
        }

        private static long Ticks(long value, long scale) => (long)((Int128)value * TimeSpan.TicksPerSecond / scale);

        private IEnumerable<long> SampleTimes(Box table)
        {
            var signed = table.Type == "ctts" && Field(table, 0, 1) == 1;
            var count = Field(table, 4);
            for (long i = 0; i < count; i++)
            {
                var repeat = Field(table, 8 + 8 * i);
                var value = Field(table, 12 + 8 * i);
                for (long n = 0; n < repeat; n++)
                {
                    yield return signed ? unchecked((int)value) : value;
                }
            }
        }

        private List<Cue> ReadSamples(Box table, string[] codecs, long scale, long shift)
        {
            var sizes = Child(table, "stsz");
            var mapping = Child(table, "stsc");
            var offsets = Child(table, "stco");
            if (offsets == default)
            {
                offsets = Child(table, "co64");
            }

            if (sizes == default || mapping == default || offsets == default)
            {
                return [];
            }

            var width = offsets.Type == "co64" ? 8 : 4;
            var chunks = Field(offsets, 4);
            var entries = Field(mapping, 4);
            var commonSize = Field(sizes, 4);
            var samples = Field(sizes, 8);
            using var durations = SampleTimes(Child(table, "stts")).GetEnumerator();
            var composition = Child(table, "ctts");
            using var shifts = composition == default ? null : SampleTimes(composition).GetEnumerator();
            var cues = new List<Cue>();
            long sample = 0, time = 0, entry = 0, perChunk = 0, nextChunk = 1;
            string codec = "";
            for (long chunk = 1; chunk <= chunks && sample < samples; chunk++)
            {
                if (chunk == nextChunk)
                {
                    var index = 8 + entry * 12;
                    if (entry >= entries || Field(mapping, index) != chunk)
                    {
                        throw Invalid(mapping.Start + index, "FirstChunk");
                    }

                    perChunk = Field(mapping, index + 4);
                    var description = Field(mapping, index + 8);
                    if (description < 1 || description > codecs.Length)
                    {
                        throw Invalid(mapping.Start + index, "SampleDescription");
                    }

                    codec = codecs[description - 1];
                    nextChunk = ++entry < entries ? Field(mapping, index + 12) : chunks + 1;
                }

                var offset = Field(offsets, 8 + (chunk - 1) * width, width);
                for (long i = 0; i < perChunk && sample < samples; i++, sample++)
                {
                    token.ThrowIfCancellationRequested();
                    var size = commonSize == 0 ? Field(sizes, 12 + sample * 4) : commonSize;
                    if (!durations.MoveNext() || shifts?.MoveNext() == false)
                    {
                        throw Invalid(table.Start, "SampleTime");
                    }

                    var pts = checked(time + (shifts?.Current ?? 0));
                    var start = Math.Max(0, checked(Ticks(pts, scale) + shift));
                    var end = checked(Ticks(pts + durations.Current, scale) + shift);
                    if (offset < 0 || offset > _length - size)
                    {
                        throw Invalid(offset, "SampleOffset");
                    }

                    if (end > start && size is > 0 and <= MaxTextBytes)
                    {
                        ReadSample
                            (codec, offset, offset + size, TimeSpan.FromTicks(start), TimeSpan.FromTicks(end), cues);
                    }

                    time = checked(time + durations.Current);
                    offset += size;
                }
            }

            return cues;
        }

        private void ReadSample(string codec, long offset, long limit, TimeSpan start, TimeSpan end, List<Cue> cues)
        {
            if (codec is "tx3g" or "text")
            {
                var count = Number(offset, 2, limit);
                if (count == 0)
                {
                    return;
                }

                var text = Text(offset + 2, count, limit, true).Trim('\uFEFF', '\0').ReplaceLineEndings("\n").Trim();
                if (text.Length > 0)
                {
                    cues.Add(new Cue(start, end, text));
                }
            }
            else if (codec == "wvtt")
            {
                foreach (var box in Boxes(offset, limit))
                {
                    if (box.Type != "vttc")
                    {
                        continue;
                    }

                    var payload = Child(box, "payl");
                    if (payload == default)
                    {
                        continue;
                    }

                    var text = Clean(Text(payload.Start, payload.End - payload.Start, payload.End));
                    if (text.Length > 0)
                    {
                        cues.Add(new Cue(start, end, text));
                    }
                }
            }
        }
    }
}
