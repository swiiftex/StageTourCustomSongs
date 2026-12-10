using System;
using System.Collections.Generic;
using System.Text;

namespace StageTourCustomSongs.Tests;

/// <summary>
/// Reads the compiled chart format exactly as the two disassembly specs describe the game's loader, and throws
/// where the game would throw. Independent of the writer, so the tests check the writer against the format.
/// </summary>
public sealed class SpecDecoder
{
    private readonly byte[] _data;
    private int _pos;
    private readonly int _end;

    public SpecDecoder(byte[] data, int start = 0, int length = -1)
    {
        _data = data;
        _pos = start;
        _end = length < 0 ? data.Length : start + length;
    }

    public int Remaining => _end - _pos;

    private void Need(int n)
    {
        if (_pos + n > _end) throw new InvalidOperationException("read past the end");
    }

    public byte U8() { Need(1); return _data[_pos++]; }
    public int I32() { Need(4); var v = BitConverter.ToInt32(_data, _pos); _pos += 4; return v; }
    public long I64() { Need(8); var v = BitConverter.ToInt64(_data, _pos); _pos += 8; return v; }

    public long V32()
    {
        uint result = 0;
        for (var shift = 0; shift < 28; shift += 7)
        {
            var b = U8();
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return (int)result;
        }

        var last = U8();
        if (last > 0x0F) throw new FormatException("bad 7-bit int");
        result |= (uint)last << 28;
        return (int)result;
    }

    public string Str() { var n = (int)V32(); Need(n); var s = Encoding.UTF8.GetString(_data, _pos, n); _pos += n; return s; }

    public SpecDecoder Slice(int n) { Need(n); var s = new SpecDecoder(_data, _pos, n); _pos += n; return s; }

    // ---- the chart ----

    public sealed record Note(long Time, byte Lanes, int Style, int LaneCount, List<long> SustainEnds);

    public sealed class Guitar
    {
        public List<(long Start, long End)>[] Phrases = new List<(long, long)>[4];
        public List<Note>[] Difficulties = new List<Note>[4];
        public List<(long Time, byte Stem)> Stems = new();
    }

    /// <summary>Spec section 2 of the drum format: eight phrase lists, three animation lists, four difficulties, Expert flags.</summary>
    public sealed class Drums
    {
        public List<(long Start, long End)>[] Phrases = new List<(long, long)>[8];
        public List<(long Time, byte Lanes, byte Dynamics, byte Flags)>[] Difficulties = new List<(long, byte, byte, byte)>[4];
    }

    public sealed class Chart
    {
        public int Resolution;
        public long EndTime;
        public List<(long Tick, int Mpq)> Tempos = new();
        public List<(long Tick, int Num, int Exp)> TimeSigs = new();
        public List<(long Time, int Kind)> Beats = new();
        public List<(long Time, string Name)> Sections = new();
        public List<(long Time, string[] Names)> Lighting = new();
        public List<(long Time, string[] Names)> Triggers = new();
        public List<(long Time, byte Mood)> Moods = new();
        public Guitar? Lead, Rhythm;
        public Drums? Drums;
        public int[] TrackLengths = new int[10];
    }

    public static (long Pos, long Len)[] SongFileSections(byte[] file)
    {
        var d = new SpecDecoder(file);
        if (d.I32() != 1196643411) throw new FormatException("song file magic");
        if (d.I32() != 26071401) throw new FormatException("song file version");
        return new[] { (d.I64(), d.I64()), (d.I64(), d.I64()), (d.I64(), d.I64()) };
    }

    public static Chart ReadChart(byte[] data, int start = 0, int length = -1)
    {
        var d = new SpecDecoder(data, start, length);
        if (d.I32() != 1952666707) throw new FormatException("chart magic");
        if (d.I32() != 26110701) throw new FormatException("chart version");
        var chart = new Chart { Resolution = d.I32(), EndTime = d.I64() };
        for (var slot = 0; slot < 10; slot++)
        {
            if (d.I32() != 1802785875) throw new FormatException($"track magic in slot {slot}");
            var len = d.I32();
            chart.TrackLengths[slot] = len;
            if (slot == 0 && len <= 0) throw new FormatException("sync track is required");
            if (len <= 0) continue;
            var t = d.Slice(len);
            switch (slot)
            {
                case 0: t.ReadSync(chart); break;
                case 1: t.ReadBeats(chart); break;
                case 2: t.ReadSections(chart); break;
                case 3: t.ReadVenue(chart); break;
                case 4: chart.Lead = t.ReadGuitar(); break;
                case 5: chart.Rhythm = t.ReadGuitar(); break;
                case 6: chart.Drums = t.ReadDrums(); break;
            }

            if (t.Remaining != 0) throw new FormatException($"slot {slot} left {t.Remaining} bytes unread");
        }

        return chart;
    }

    private Drums ReadDrums()
    {
        var drums = new Drums();
        for (var p = 0; p < 8; p++)
        {
            drums.Phrases[p] = new();
            long end = 0;
            for (int i = 0, n = I32(); i < n; i++)
            {
                var start = end + V32();
                end = start + V32();
                drums.Phrases[p].Add((start, end));
            }
        }

        for (int i = 0, n = I32(); i < n; i++) { V32(); U8(); I32(); } // body animations: type, f32 speed
        for (var list = 0; list < 2; list++)
        {
            for (int i = 0, n = I32(); i < n; i++) { V32(); U8(); }    // leg, hi-hat animations
        }

        for (var d = 0; d < 4; d++)
        {
            drums.Difficulties[d] = new();
            long time = 0;
            for (int i = 0, n = I32(); i < n; i++)
            {
                time += V32();
                drums.Difficulties[d].Add((time, U8(), U8(), (byte)0));
            }
        }

        // Each flag goes on the first not-yet-flagged Expert note at or after its time; none left is a load failure.
        var expert = drums.Difficulties[3];
        long t = 0;
        var j = 0;
        for (int i = 0, n = I32(); i < n; i++)
        {
            t += V32();
            var flags = U8();
            while (j < expert.Count && expert[j].Time < t) j++;
            if (j >= expert.Count) throw new FormatException("an Expert flag with no note at or after it");
            expert[j] = (expert[j].Time, expert[j].Lanes, expert[j].Dynamics, flags);
            j++;
        }

        return drums;
    }

    private void ReadSync(Chart c)
    {
        long tick = 0;
        for (int i = 0, n = I32(); i < n; i++) { tick += V32(); c.Tempos.Add((tick, I32())); }
        tick = 0;
        for (int i = 0, n = I32(); i < n; i++) { tick += V32(); c.TimeSigs.Add((tick, U8(), U8())); }
    }

    private void ReadBeats(Chart c)
    {
        long time = 0;
        for (int i = 0, n = I32(); i < n; i++)
        {
            time += V32();
            var kind = U8();
            if (kind > 2) throw new FormatException("beat type");
            c.Beats.Add((time, kind));
        }
    }

    private void ReadSections(Chart c)
    {
        long time = 0;
        for (int i = 0, n = I32(); i < n; i++) { time += V32(); c.Sections.Add((time, Str())); }
    }

    private List<(long, string[])> TextList()
    {
        var list = new List<(long, string[])>();
        long time = 0;
        for (int i = 0, n = I32(); i < n; i++)
        {
            time += V32();
            var k = I32();
            var names = new string[k];
            for (var j = 0; j < k; j++) names[j] = Str();
            list.Add((time, names));
        }

        return list;
    }

    private List<(long, byte)> ByteList()
    {
        var list = new List<(long, byte)>();
        long time = 0;
        for (int i = 0, n = I32(); i < n; i++) { time += V32(); list.Add((time, U8())); }
        return list;
    }

    private void ReadVenue(Chart c)
    {
        TextList(); // camera cuts
        c.Lighting = TextList();
        c.Triggers = TextList();
        for (var i = 0; i < 4; i++) ByteList(); // priorities, avoidances, spotlights, sing-alongs
        c.Moods = ByteList();
    }

    private Guitar ReadGuitar()
    {
        var g = new Guitar();
        for (var p = 0; p < 4; p++)
        {
            g.Phrases[p] = new List<(long, long)>();
            long lastEnd = 0;
            for (int i = 0, n = I32(); i < n; i++)
            {
                var start = lastEnd + V32();
                var end = start + V32();
                g.Phrases[p].Add((start, end));
                lastEnd = end;
            }
        }

        for (int i = 0, n = I32(); i < n; i++) { V32(); U8(); } // fret positions
        long stemTime = 0;
        for (int i = 0, n = I32(); i < n; i++) { stemTime += V32(); g.Stems.Add((stemTime, U8())); } // active instrument events

        for (var diff = 0; diff < 4; diff++)
        {
            var notes = new List<Note>();
            long time = 0;
            for (int i = 0, n = I32(); i < n; i++)
            {
                time += V32();
                var laneStyle = U8();
                var sustain = V32();
                var style = laneStyle >> 6;
                if (style == 3) throw new ArgumentOutOfRangeException("style 3");
                var lanes = (byte)(laneStyle & 0x3F);
                var count = System.Numerics.BitOperations.PopCount(lanes);
                if (notes.Count > 0 && time <= notes[^1].Time)
                {
                    var prev = notes[^1];
                    notes[^1] = prev = prev with { Lanes = (byte)(prev.Lanes | lanes), Style = style, LaneCount = prev.LaneCount + count };
                    if (sustain > 0) prev.SustainEnds.Add(prev.Time + sustain);
                }
                else
                {
                    var note = new Note(time, lanes, style, count, new List<long>());
                    if (sustain > 0) note.SustainEnds.Add(time + sustain);
                    notes.Add(note);
                }
            }

            g.Difficulties[diff] = notes;
        }

        return g;
    }
}
