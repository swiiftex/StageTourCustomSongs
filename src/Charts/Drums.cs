using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Charts;

/// <summary>Pro drum pads. Yellow, blue and green are toms unless they are also in <see cref="DrumChord.Cymbals"/>.</summary>
[Flags]
public enum DrumPad : byte
{
    None = 0,
    Kick = 1,
    Red = 2,
    Yellow = 4,
    Blue = 8,
    Green = 16,
    /// <summary>The second kick of Expert+ double-bass; only on Expert.</summary>
    DoubleKick = 32,
}

/// <summary>Every pad hit at one tick, in pro drums: four pads plus kick, each of yellow, blue and green a tom or a cymbal.</summary>
public sealed class DrumChord
{
    public long Tick { get; init; }
    public DrumPad Pads { get; set; }
    /// <summary>Which of the yellow, blue and green pads hit are cymbals.</summary>
    public DrumPad Cymbals { get; set; }
    public DrumPad Accents { get; set; }
    public DrumPad Ghosts { get; set; }
    public bool Flam { get; set; }

    public bool Has(DrumPad pad) => (Pads & pad) != 0;
    public bool IsCymbal(DrumPad pad) => (Cymbals & pad) != 0;
}

public sealed class DrumTrack
{
    /// <summary>Easy, Medium, Hard, Expert.</summary>
    public List<DrumChord>[] Difficulties { get; } = { new(), new(), new(), new() };
    public List<Phrase> StarPower { get; } = new();
    public List<Phrase> Solos { get; } = new();
    /// <summary>Drum fills, where star power is activated.</summary>
    public List<Phrase> Fills { get; } = new();
    /// <summary>Single-pad rolls.</summary>
    public List<Phrase> Rolls { get; } = new();
    /// <summary>Two-pad trills (swells).</summary>
    public List<Phrase> Trills { get; } = new();

    /// <summary>True when the chart was five-lane and was converted to pro drums.</summary>
    public bool FromFiveLane { get; set; }

    public bool IsEmpty => Difficulties.All(d => d.Count == 0);
}

/// <summary>
/// One tick of drum notes as a chart has them, before it is made pro. Lane order follows the chart:
/// four-lane red, yellow, blue, green; five-lane red, yellow, blue, orange, green.
/// </summary>
public sealed class RawDrumHit
{
    public long Tick { get; init; }
    public bool Kick, DoubleKick, Flam;
    public readonly bool[] Lanes = new bool[5];
    /// <summary>Four-lane only: a pro chart's marking of yellow, blue or green (lanes 1-3) as a tom or a cymbal.</summary>
    public readonly bool[] Cymbal = new bool[5];
    public readonly bool[] Accent = new bool[5];
    public readonly bool[] Ghost = new bool[5];
}

/// <summary>Turns a chart's drum notes into pro drums.</summary>
public static class DrumConverter
{
    private static readonly DrumPad[] FourLanePads = { DrumPad.Red, DrumPad.Yellow, DrumPad.Blue, DrumPad.Green };

    /// <summary>
    /// A four-lane hit as pro drums. A chart with no pro marking at all (<paramref name="pro"/> false) is played on toms,
    /// as plain four-lane drums have no cymbals.
    /// </summary>
    public static DrumChord FromFourLane(RawDrumHit hit, bool pro)
    {
        var chord = new DrumChord { Tick = hit.Tick, Flam = hit.Flam };
        if (hit.Kick) chord.Pads |= DrumPad.Kick;
        if (hit.DoubleKick) chord.Pads |= DrumPad.DoubleKick;
        for (var lane = 0; lane < 4; lane++)
        {
            if (!hit.Lanes[lane]) continue;
            var pad = FourLanePads[lane];
            chord.Pads |= pad;
            if (pro && lane > 0 && hit.Cymbal[lane]) chord.Cymbals |= pad;
            if (hit.Accent[lane]) chord.Accents |= pad;
            if (hit.Ghost[lane]) chord.Ghosts |= pad;
        }

        return chord;
    }

    /// <summary>
    /// A five-lane hit as pro drums, the usual way: red, yellow cymbal, blue tom, orange to green cymbal, green tom.
    /// When orange and green land together the green tom moves to the blue tom, or else orange to the yellow cymbal;
    /// if neither pad is free the green tom is dropped.
    /// </summary>
    public static DrumChord FromFiveLane(RawDrumHit hit)
    {
        var chord = new DrumChord { Tick = hit.Tick, Flam = hit.Flam };
        if (hit.Kick) chord.Pads |= DrumPad.Kick;
        if (hit.DoubleKick) chord.Pads |= DrumPad.DoubleKick;

        void Put(int lane, DrumPad pad, bool cymbal)
        {
            chord.Pads |= pad;
            if (cymbal) chord.Cymbals |= pad;
            if (hit.Accent[lane]) chord.Accents |= pad;
            if (hit.Ghost[lane]) chord.Ghosts |= pad;
        }

        bool red = hit.Lanes[0], yellow = hit.Lanes[1], blue = hit.Lanes[2], orange = hit.Lanes[3], green = hit.Lanes[4];
        if (red) Put(0, DrumPad.Red, false);
        if (yellow) Put(1, DrumPad.Yellow, true);
        if (blue) Put(2, DrumPad.Blue, false);

        if (orange && green)
        {
            if (!blue)
            {
                Put(3, DrumPad.Green, true);
                Put(4, DrumPad.Blue, false);
            }
            else if (!yellow)
            {
                Put(3, DrumPad.Yellow, true);
                Put(4, DrumPad.Green, false);
            }
            else
            {
                Put(3, DrumPad.Green, true);
            }
        }
        else if (orange) Put(3, DrumPad.Green, true);
        else if (green) Put(4, DrumPad.Green, false);

        return chord;
    }

    /// <summary>Converts one difficulty's hits, in tick order, dropping ticks with nothing on them.</summary>
    public static List<DrumChord> Convert(IEnumerable<RawDrumHit> hits, bool fiveLane, bool pro)
    {
        var list = new List<DrumChord>();
        foreach (var hit in hits.OrderBy(h => h.Tick))
        {
            var chord = fiveLane ? FromFiveLane(hit) : FromFourLane(hit, pro);
            if (chord.Pads != DrumPad.None) list.Add(chord);
        }

        return list;
    }
}
