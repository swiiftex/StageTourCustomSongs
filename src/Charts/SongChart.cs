using System;
using System.Collections.Generic;

namespace StageTourCustomSongs.Charts;

public enum BeatKind : byte
{
    Measure = 0,
    Strong = 1,
    Weak = 2,
}

public enum NoteStyle : byte
{
    Strum = 0,
    Hopo = 1,
    Tap = 2,
}

/// <summary>How a chart forces a note's strum/hopo state: .chart files flip the natural state, MIDI sets it.</summary>
public enum ForceKind : byte
{
    None,
    Flip,
    Hopo,
    Strum,
}

public enum GuitarPart
{
    Lead,
    Bass,
    Rhythm,
}

public readonly record struct TempoChange(long Tick, long MicrosPerQuarter);

public readonly record struct TimeSigChange(long Tick, int Numerator, int DenominatorExponent);

public readonly record struct BeatLine(long Tick, BeatKind Kind);

public readonly record struct TextEvent(long Tick, string Text);

public readonly record struct Phrase(long StartTick, long EndTick);

/// <summary>One strum, hopo or tap: every lane hit at one tick. Lane bits follow the game: open 1, green 2 … orange 32.</summary>
public sealed class GuitarChord
{
    public long Tick { get; init; }
    public byte LaneMask { get; set; }
    public NoteStyle Style { get; set; }
    public ForceKind Force { get; set; }

    /// <summary>Sustain length in ticks for each lane bit index (0 open … 5 orange); 0 means no sustain.</summary>
    public long[] Sustains { get; } = new long[6];

    public int LaneCount
    {
        get
        {
            var n = 0;
            for (var m = LaneMask; m != 0; m >>= 1) n += m & 1;
            return n;
        }
    }
}

public sealed class GuitarTrack
{
    /// <summary>Easy, Medium, Hard, Expert.</summary>
    public List<GuitarChord>[] Difficulties { get; } = { new(), new(), new(), new() };
    public List<Phrase> StarPower { get; } = new();
    public List<Phrase> Solos { get; } = new();

    public bool IsEmpty => Difficulties[0].Count + Difficulties[1].Count + Difficulties[2].Count + Difficulties[3].Count == 0;
}

/// <summary>A song converted from a YARG or Clone Hero chart, in ticks, before it is written in the game's format.</summary>
public sealed class SongChart
{
    public int Resolution { get; set; } = 192;
    public List<TempoChange> Tempos { get; } = new();
    public List<TimeSigChange> TimeSigs { get; } = new();
    public List<BeatLine> Beats { get; } = new();
    public List<TextEvent> Sections { get; } = new();

    /// <summary>Lighting, strobe, fog and effect events, normalised to YARG names such as "chorus", "strobe_fast", "keyframe_next", "fog_on", "bonusfx".</summary>
    public List<TextEvent> Lighting { get; } = new();

    public Dictionary<GuitarPart, GuitarTrack> Guitar { get; } = new();

    /// <summary>The drum part as pro drums, or null when the chart has none.</summary>
    public DrumTrack? Drums { get; set; }

    public long LastTick
    {
        get
        {
            long last = 0;
            foreach (var track in Guitar.Values)
            {
                foreach (var diff in track.Difficulties)
                {
                    foreach (var chord in diff)
                    {
                        long longest = 0;
                        foreach (var s in chord.Sustains) longest = Math.Max(longest, s);
                        last = Math.Max(last, chord.Tick + longest);
                    }
                }
            }

            if (Drums is not null)
            {
                foreach (var diff in Drums.Difficulties)
                {
                    if (diff.Count > 0) last = Math.Max(last, diff[^1].Tick);
                }
            }

            foreach (var e in Sections) last = Math.Max(last, e.Tick);
            foreach (var e in Lighting) last = Math.Max(last, e.Tick);
            return last;
        }
    }

    /// <summary>Sorts everything, fills in defaults, and generates beat lines when the chart has none.</summary>
    public void Finish()
    {
        Tempos.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        if (Tempos.Count == 0 || Tempos[0].Tick != 0) Tempos.Insert(0, new TempoChange(0, 500_000));
        TimeSigs.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        if (TimeSigs.Count == 0 || TimeSigs[0].Tick != 0) TimeSigs.Insert(0, new TimeSigChange(0, 4, 2));
        Sections.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        Lighting.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        foreach (var track in Guitar.Values)
        {
            foreach (var diff in track.Difficulties) diff.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            track.StarPower.Sort((a, b) => a.StartTick.CompareTo(b.StartTick));
            track.Solos.Sort((a, b) => a.StartTick.CompareTo(b.StartTick));
        }

        if (Drums is not null)
        {
            foreach (var diff in Drums.Difficulties) diff.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            foreach (var list in new[] { Drums.StarPower, Drums.Solos, Drums.Fills, Drums.Rolls, Drums.Trills })
                list.Sort((a, b) => a.StartTick.CompareTo(b.StartTick));
        }

        Beats.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        ExtendBeats();
    }

    /// <summary>
    /// Makes sure the beat lines run at least a measure past the last note: the game rates drums measure by measure
    /// and fails on a note after the last measure line, and some charts' BEAT tracks stop early. Charts with no beat
    /// lines get them all; charts whose lines stop short have them continued from their last measure line.
    /// </summary>
    private void ExtendBeats()
    {
        var end = LastTick + (Resolution * 4L);
        if (Beats.Count > 0 && Beats[^1].Tick >= end) return;
        var lastMeasure = Beats.FindLastIndex(b => b.Kind == BeatKind.Measure);
        var from = lastMeasure >= 0 ? Beats[lastMeasure].Tick : 0;
        Beats.RemoveAll(b => b.Tick >= from);
        GenerateBeats(from, end);
    }

    private void GenerateBeats(long from, long end)
    {
        var sig = 0;
        var tick = from;
        while (tick <= end)
        {
            while (sig + 1 < TimeSigs.Count && TimeSigs[sig + 1].Tick <= tick) sig++;
            var ts = TimeSigs[sig];
            var beatTicks = Math.Max(1, Resolution * 4L >> ts.DenominatorExponent);
            for (var beat = 0; beat < Math.Max(1, ts.Numerator) && tick <= end; beat++)
            {
                if (sig + 1 < TimeSigs.Count && tick >= TimeSigs[sig + 1].Tick) break;
                Beats.Add(new BeatLine(tick, beat == 0 ? BeatKind.Measure : BeatKind.Strong));
                tick += beatTicks;
            }
        }
    }
}
