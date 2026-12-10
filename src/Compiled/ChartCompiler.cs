using System;
using System.Collections.Generic;
using System.Linq;
using StageTourCustomSongs.Charts;

namespace StageTourCustomSongs.Compiled;

/// <summary>
/// Writes a <see cref="SongChart"/> in the game's compiled chart format (what Chart.LoadCompiled reads):
/// a header, then ten framed tracks in fixed slots. Every time in the file is in microseconds except the
/// tick positions of the sync track.
/// </summary>
public static class ChartCompiler
{
    public const int FileMagic = 1952666707;
    public const int TrackMagic = 1802785875;
    public const int FileVersion = 26110701;

    // SongStem values in the game.
    public const byte StemGuitar = 1, StemBass = 2, StemRhythm = 3;


    public static byte[] Compile(SongChart chart, long delayMicros = 0, long endMicros = 0)
    {
        var tempo = new TempoMap(chart.Resolution, chart.Tempos);
        long Us(long tick) => tempo.ToMicros(tick) + delayMicros;

        var w = new CompiledWriter();
        w.Int32(FileMagic);
        w.Int32(FileVersion);
        w.Int32(chart.Resolution);
        w.Int64(Math.Max(0, endMicros)); // end time; 0 lets the game work it out from the notes

        Track(w, SyncTrack(chart));
        Track(w, BeatTrack(chart, Us));
        Track(w, SectionsTrack(chart, Us));
        Track(w, VenueTrack(chart, Us));
        Track(w, chart.Guitar.TryGetValue(GuitarPart.Lead, out var lead) ? GuitarTrack(lead, StemGuitar, Us) : null);
        // The game's second guitar slot is "rhythm or bass": bass when the song has it, rhythm otherwise.
        if (chart.Guitar.TryGetValue(GuitarPart.Bass, out var bass)) Track(w, GuitarTrack(bass, StemBass, Us));
        else if (chart.Guitar.TryGetValue(GuitarPart.Rhythm, out var rhythm)) Track(w, GuitarTrack(rhythm, StemRhythm, Us));
        else Track(w, null);
        Track(w, chart.Drums is { IsEmpty: false } drums ? DrumTrack(drums, Us) : null);
        Track(w, null); // lead vocals
        Track(w, null); // four-lane pad
        Track(w, null); // five-lane pad
        return w.ToArray();
    }

    /// <summary>Wraps a compiled chart in the game's song file header (56 bytes, then the sections).</summary>
    public static byte[] SongFile(byte[] chart, byte[]? albumArt = null)
    {
        const int headerSize = 56;
        var w = new CompiledWriter();
        w.Int32(1196643411);
        w.Int32(26071401);
        long pos = headerSize;
        if (albumArt is { Length: > 0 }) { w.Int64(pos); w.Int64(albumArt.Length); pos += albumArt.Length; }
        else { w.Int64(-1); w.Int64(0); }
        w.Int64(pos); w.Int64(chart.Length);
        w.Int64(-1); w.Int64(0); // no lip sync
        if (albumArt is { Length: > 0 }) w.Bytes(albumArt);
        w.Bytes(chart);
        return w.ToArray();
    }

    private static void Track(CompiledWriter w, CompiledWriter? payload)
    {
        w.Int32(TrackMagic);
        if (payload is null || payload.Length == 0) { w.Int32(0); return; }
        var bytes = payload.ToArray();
        w.Int32(bytes.Length);
        w.Bytes(bytes);
    }

    private static CompiledWriter SyncTrack(SongChart chart)
    {
        var w = new CompiledWriter();
        w.Int32(chart.Tempos.Count);
        long last = 0;
        foreach (var t in chart.Tempos)
        {
            w.Var(t.Tick - last);
            w.Int32((int)Math.Clamp(t.MicrosPerQuarter, 1, int.MaxValue));
            last = t.Tick;
        }

        w.Int32(chart.TimeSigs.Count);
        last = 0;
        foreach (var ts in chart.TimeSigs)
        {
            w.Var(ts.Tick - last);
            w.Byte((byte)Math.Clamp(ts.Numerator, 1, 255));
            w.Byte((byte)Math.Clamp(ts.DenominatorExponent, 0, 8));
            last = ts.Tick;
        }

        return w;
    }

    private static CompiledWriter BeatTrack(SongChart chart, Func<long, long> us)
    {
        var w = new CompiledWriter();
        w.Int32(chart.Beats.Count);
        long last = 0;
        foreach (var b in chart.Beats)
        {
            var time = us(b.Tick);
            w.Var(Math.Max(0, time - last));
            w.Byte((byte)b.Kind);
            last = Math.Max(last, time);
        }

        return w;
    }

    private static CompiledWriter SectionsTrack(SongChart chart, Func<long, long> us)
    {
        var w = new CompiledWriter();
        w.Int32(chart.Sections.Count);
        long last = 0;
        foreach (var s in chart.Sections)
        {
            var time = us(s.Tick);
            w.Var(Math.Max(0, time - last));
            w.String(s.Text);
            last = Math.Max(last, time);
        }

        return w;
    }

    private static CompiledWriter VenueTrack(SongChart chart, Func<long, long> us)
    {
        var palettes = VenueLighting.Palettes(chart).Select(e => (us(e.Tick), new[] { e.Text })).ToList();
        var triggers = VenueLighting.YalcyTriggers(chart).Select(e => (us(e.Tick), new[] { e.Text })).ToList();
        var moods = VenueLighting.Moods(chart).Select(e => (us(e.Tick), e.Mood)).ToList();

        var w = new CompiledWriter();
        TextList(w, new List<(long, string[])>()); // camera cuts
        TextList(w, palettes);
        TextList(w, triggers);
        ByteList(w, new List<(long, byte)>()); // performer priorities
        ByteList(w, new List<(long, byte)>()); // performer avoidances
        ByteList(w, new List<(long, byte)>()); // spotlights
        ByteList(w, new List<(long, byte)>()); // sing-alongs
        ByteList(w, moods);
        return w;
    }

    private static void TextList(CompiledWriter w, List<(long Time, string[] Names)> items)
    {
        w.Int32(items.Count);
        long last = 0;
        foreach (var (time, names) in items)
        {
            w.Var(Math.Max(0, time - last));
            w.Int32(names.Length);
            foreach (var n in names) w.String(n);
            last = Math.Max(last, time);
        }
    }

    private static void ByteList(CompiledWriter w, List<(long Time, byte Value)> items)
    {
        w.Int32(items.Count);
        long last = 0;
        foreach (var (time, value) in items)
        {
            w.Var(Math.Max(0, time - last));
            w.Byte(value);
            last = Math.Max(last, time);
        }
    }

    private static CompiledWriter GuitarTrack(Charts.GuitarTrack track, byte stem, Func<long, long> us)
    {
        var w = new CompiledWriter();
        Phrases(w, track.StarPower, us);
        Phrases(w, track.Solos, us);
        Phrases(w, new List<Phrase>(), us); // face-off player 1
        Phrases(w, new List<Phrase>(), us); // face-off player 2
        w.Int32(0); // fret positions
        w.Int32(1); // active instrument events: this part's audio stem for the whole song
        w.Var(0);
        w.Byte(stem);

        foreach (var chords in track.Difficulties)
        {
            var records = new List<(long Delta, byte LaneStyle, long Sustain)>();
            long last = 0;
            foreach (var chord in chords)
            {
                var time = us(chord.Tick);
                var style = (byte)((byte)chord.Style << 6);

                // Lanes with the same sustain share a record; a chord with mixed sustains needs one record per length,
                // the rest at delta 0, shortest first so sustain end times stay in order.
                var groups = new SortedDictionary<long, byte>();
                for (var lane = 0; lane < 6; lane++)
                {
                    if ((chord.LaneMask & (1 << lane)) == 0) continue;
                    var len = chord.Sustains[lane] > 0 ? Math.Max(0, us(chord.Tick + chord.Sustains[lane]) - time) : 0;
                    groups[len] = (byte)(groups.GetValueOrDefault(len) | (1 << lane));
                }

                var first = true;
                foreach (var (len, mask) in groups)
                {
                    records.Add((first ? Math.Max(0, time - last) : 0, (byte)(mask | style), len));
                    first = false;
                }

                if (!first) last = Math.Max(last, time);
            }

            w.Int32(records.Count);
            foreach (var (delta, laneStyle, sustain) in records)
            {
                w.Var(delta);
                w.Byte(laneStyle);
                w.Var(sustain);
            }
        }

        return w;
    }

    // The game's drum lane bits: kick, snare, three toms, three cymbals.
    public const byte LaneKick = 0x01, LaneSnare = 0x02, LaneYellowTom = 0x04, LaneBlueTom = 0x08, LaneGreenTom = 0x10,
        LaneYellowCymbal = 0x20, LaneBlueCymbal = 0x40, LaneGreenCymbal = 0x80;
    public const byte FlagPlusKickOnly = 0x01, FlagFlam = 0x04;

    /// <summary>
    /// The pro drum track (what FourLaneDrumTrack.LoadFromDat reads): eight phrase lists, three empty drummer
    /// animation lists, four difficulties of one record per chord (time, lanes, dynamics), then the Expert-only flags
    /// for Expert+ kicks and flams. The game plays the same track as pro drums and, folding cymbals onto toms, as drums.
    /// </summary>
    public static CompiledWriter DrumTrack(Charts.DrumTrack track, Func<long, long> us)
    {
        var w = new CompiledWriter();
        Phrases(w, track.StarPower, us);
        Phrases(w, track.Solos, us);
        Phrases(w, track.Rolls, us);
        Phrases(w, track.Trills, us);
        Phrases(w, track.Fills, us);
        Phrases(w, new List<Phrase>(), us); // disco flips (already applied to the notes)
        Phrases(w, new List<Phrase>(), us); // face-off player 1
        Phrases(w, new List<Phrase>(), us); // face-off player 2
        w.Int32(0); // drummer body animations
        w.Int32(0); // drummer leg animations
        w.Int32(0); // drummer hi-hat animations

        var flags = new List<(long Time, byte Flags)>();
        for (var d = 0; d < 4; d++)
        {
            var records = new List<(long Time, byte Lanes, byte Dynamics, byte Flags)>();
            foreach (var chord in track.Difficulties[d])
            {
                var (lanes, dynamics) = Encode(chord);
                if (lanes == 0) continue;
                var time = us(chord.Tick);
                byte flag = 0;
                if (d == 3)
                {
                    // An Expert+ kick on its own is a kick only Expert+ plays; with a normal kick it is just the kick.
                    if (chord.Has(DrumPad.DoubleKick) && !chord.Has(DrumPad.Kick)) flag |= FlagPlusKickOnly;
                    if (chord.Flam) flag |= FlagFlam;
                }

                // One record per time: the game makes a separate note of every record.
                if (records.Count > 0 && time <= records[^1].Time)
                {
                    var prev = records[^1];
                    records[^1] = (prev.Time, (byte)(prev.Lanes | lanes), (byte)(prev.Dynamics | dynamics), (byte)(prev.Flags & flag));
                    continue;
                }

                records.Add((time, lanes, dynamics, flag));
            }

            w.Int32(records.Count);
            long last = 0;
            foreach (var (time, lanes, dynamics, flag) in records)
            {
                w.Var(time - last);
                w.Byte(lanes);
                w.Byte(dynamics);
                last = time;
                if (flag != 0) flags.Add((time, flag));
            }
        }

        w.Int32(flags.Count);
        long lastFlag = 0;
        foreach (var (time, flag) in flags)
        {
            w.Var(time - lastFlag);
            w.Byte(flag);
            lastFlag = time;
        }

        return w;
    }

    /// <summary>A chord's lane bits (tom or cymbal per colour) and its dynamics: accents in the low nibble, ghosts in the high.</summary>
    public static (byte Lanes, byte Dynamics) Encode(DrumChord chord)
    {
        byte lanes = 0, dynamics = 0;
        if (chord.Has(DrumPad.Kick) || chord.Has(DrumPad.DoubleKick)) lanes |= LaneKick;
        if (chord.Has(DrumPad.Red)) lanes |= LaneSnare;
        if (chord.Has(DrumPad.Yellow)) lanes |= chord.IsCymbal(DrumPad.Yellow) ? LaneYellowCymbal : LaneYellowTom;
        if (chord.Has(DrumPad.Blue)) lanes |= chord.IsCymbal(DrumPad.Blue) ? LaneBlueCymbal : LaneBlueTom;
        if (chord.Has(DrumPad.Green)) lanes |= chord.IsCymbal(DrumPad.Green) ? LaneGreenCymbal : LaneGreenTom;

        var colours = new[] { DrumPad.Red, DrumPad.Yellow, DrumPad.Blue, DrumPad.Green };
        for (var i = 0; i < 4; i++)
        {
            if (!chord.Has(colours[i])) continue;
            if ((chord.Accents & colours[i]) != 0) dynamics |= (byte)(1 << i);
            else if ((chord.Ghosts & colours[i]) != 0) dynamics |= (byte)(0x10 << i);
        }

        return (lanes, dynamics);
    }

    /// <summary>Phrase starts are stored relative to the previous phrase's end.</summary>
    private static void Phrases(CompiledWriter w, List<Phrase> phrases, Func<long, long> us)
    {
        w.Int32(phrases.Count);
        long lastEnd = 0;
        foreach (var p in phrases)
        {
            var start = Math.Max(lastEnd, us(p.StartTick));
            var end = Math.Max(start, us(p.EndTick));
            w.Var(start - lastEnd);
            w.Var(end - start);
            lastEnd = end;
        }
    }
}
