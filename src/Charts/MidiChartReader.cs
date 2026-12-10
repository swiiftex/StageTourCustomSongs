using System;
using System.Collections.Generic;
using System.Linq;

namespace StageTourCustomSongs.Charts;

/// <summary>Reads Rock Band / Clone Hero notes.mid files.</summary>
public static class MidiChartReader
{
    private const int SoloNote = 103;
    private const int TapNote = 104;

    private static readonly (string[] Names, GuitarPart Part)[] Parts =
    {
        (new[] { "PART GUITAR", "T1 GEMS" }, GuitarPart.Lead),
        (new[] { "PART BASS" }, GuitarPart.Bass),
        (new[] { "PART RHYTHM", "PART GUITAR COOP" }, GuitarPart.Rhythm),
    };

    public static SongChart Read(string path, SongIni ini) => Convert(MidiFile.Read(path), ini);

    public static SongChart Convert(MidiFile midi, SongIni ini)
    {
        var chart = new SongChart { Resolution = midi.Resolution };

        foreach (var track in midi.Tracks)
        {
            foreach (var e in track.Events)
            {
                if (e.Kind == MidiEventKind.Tempo && e.Value > 0) chart.Tempos.Add(new TempoChange(e.Tick, e.Value));
                else if (e.Kind == MidiEventKind.TimeSignature && e.Note > 0) chart.TimeSigs.Add(new TimeSigChange(e.Tick, e.Note, (int)e.Value));
            }
        }

        var byName = new Dictionary<string, MidiTrack>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in midi.Tracks.Skip(1))
        {
            if (track.Name.Length > 0 && !byName.ContainsKey(track.Name)) byName[track.Name] = track;
        }

        if (byName.TryGetValue("BEAT", out var beat)) ReadBeats(beat, chart);
        if (byName.TryGetValue("EVENTS", out var events)) ReadEvents(events, chart);
        if (byName.TryGetValue("VENUE", out var venue)) ReadVenue(venue, chart);
        if (byName.TryGetValue("LIGHTING", out var lighting)) ReadVenue(lighting, chart);

        var hopoThreshold = ini.HopoThresholdTicks(chart.Resolution, midi: true);
        var sustainCutoff = ini.SustainCutoffTicks(chart.Resolution);
        var starPowerNote = ini.StarPowerNote;
        foreach (var (names, part) in Parts)
        {
            var source = names.Select(n => byName.TryGetValue(n, out var t) ? t : null).FirstOrDefault(t => t is not null);
            if (source is null) continue;
            var track = ReadGuitar(source, hopoThreshold, sustainCutoff, starPowerNote);
            if (!track.IsEmpty) chart.Guitar[part] = track;
        }

        var drums = new[] { "PART DRUMS", "PART DRUMS_2X", "PART REAL_DRUMS_PS" }.Select(n => byName.TryGetValue(n, out var t) ? t : null).FirstOrDefault(t => t is not null);
        if (drums is not null)
        {
            var track = ReadDrums(drums, ini, starPowerNote);
            if (!track.IsEmpty) chart.Drums = track;
        }

        chart.Finish();
        return chart;
    }

    private const int FlamNote = 109;
    private const int RollNote = 126;
    private const int TrillNote = 127;

    /// <summary>
    /// PART DRUMS: kick, red, yellow, blue, green (or orange and green on five-lane) from 60/72/84/96 per difficulty,
    /// Expert+ kick on 95, tom markers 110-112 on pro charts, dynamics by velocity when the chart enables them.
    /// </summary>
    private static DrumTrack ReadDrums(MidiTrack source, SongIni ini, int starPowerNote)
    {
        var track = new DrumTrack();
        var dynamics = source.Events.Any(e => e.Kind is MidiEventKind.Text or MidiEventKind.Lyric && e.Text.Trim('[', ']', ' ') == "ENABLE_CHART_DYNAMICS");

        var open = new Dictionary<int, (long Tick, int Velocity)>();
        var notes = new List<(long Start, long End, int Note, int Velocity)>();
        foreach (var e in source.Events)
        {
            if (e.Kind == MidiEventKind.NoteOn)
            {
                if (open.TryGetValue(e.Note, out var prev)) notes.Add((prev.Tick, e.Tick, e.Note, prev.Velocity));
                open[e.Note] = (e.Tick, e.Velocity);
            }
            else if (e.Kind == MidiEventKind.NoteOff && open.Remove(e.Note, out var start))
            {
                notes.Add((start.Tick, e.Tick, e.Note, start.Velocity));
            }
        }

        var fiveLane = ini.GetBool("five_lane_drums") || notes.Any(n => n.Note is 65 or 77 or 89 or 101);
        var pro = !fiveLane && (ini.GetBool("pro_drums") || notes.Any(n => n.Note is >= 110 and <= 112));
        var markers = new Dictionary<int, SpanIndex>();
        foreach (var marker in new[] { FlamNote, 110, 111, 112 })
            markers[marker] = new SpanIndex(notes.Where(n => n.Note == marker).Select(n => (n.Start, n.End)));
        bool Marked(long tick, int note) => markers[note].Contains(tick);

        for (var diff = 0; diff < 4; diff++)
        {
            var baseNote = 60 + (12 * diff);
            var hits = new SortedDictionary<long, RawDrumHit>();
            RawDrumHit At(long tick) => hits.TryGetValue(tick, out var h) ? h : hits[tick] = new RawDrumHit { Tick = tick };

            foreach (var (start, _, note, velocity) in notes)
            {
                if (note == baseNote)
                {
                    At(start).Kick = true;
                    continue;
                }

                if (diff == 3 && note == 95)
                {
                    At(start).DoubleKick = true;
                    continue;
                }

                var lane = note - baseNote - 1;
                if (lane < 0 || lane > (fiveLane ? 4 : 3)) continue;
                var hit = At(start);
                hit.Lanes[lane] = true;
                if (dynamics && velocity == 127) hit.Accent[lane] = true;
                else if (dynamics && velocity == 1) hit.Ghost[lane] = true;
            }

            foreach (var hit in hits.Values)
            {
                // On a pro chart yellow, blue and green are cymbals unless a tom marker covers them.
                for (var lane = 1; lane <= 3 && !fiveLane; lane++) hit.Cymbal[lane] = pro && !Marked(hit.Tick, 109 + lane);
                hit.Flam = Marked(hit.Tick, FlamNote);
            }

            track.Difficulties[diff].AddRange(DrumConverter.Convert(hits.Values, fiveLane, pro));
        }

        track.FromFiveLane = fiveLane;
        foreach (var (start, end, note, _) in notes)
        {
            if (note == starPowerNote) track.StarPower.Add(new Phrase(start, end));
            else if (note == SoloNote && starPowerNote != SoloNote) track.Solos.Add(new Phrase(start, end));
            else if (note == 120) track.Fills.Add(new Phrase(start, end));
            else if (note == RollNote) track.Rolls.Add(new Phrase(start, end));
            else if (note == TrillNote) track.Trills.Add(new Phrase(start, end));
        }

        return track;
    }

    private static void ReadBeats(MidiTrack track, SongChart chart)
    {
        foreach (var e in track.Events)
        {
            if (e.Kind != MidiEventKind.NoteOn) continue;
            if (e.Note == 12) chart.Beats.Add(new BeatLine(e.Tick, BeatKind.Measure));
            else if (e.Note == 13) chart.Beats.Add(new BeatLine(e.Tick, BeatKind.Strong));
        }
    }

    private static void ReadEvents(MidiTrack track, SongChart chart)
    {
        foreach (var e in track.Events)
        {
            if (e.Kind != MidiEventKind.Text && e.Kind != MidiEventKind.Lyric) continue;
            var text = e.Text.Trim().Trim('[', ']').Trim();
            if (text.StartsWith("section ", StringComparison.OrdinalIgnoreCase))
            {
                chart.Sections.Add(new TextEvent(e.Tick, text.Substring(8).Trim()));
            }
            else if (text.StartsWith("prc_", StringComparison.OrdinalIgnoreCase))
            {
                chart.Sections.Add(new TextEvent(e.Tick, text.Substring(4).Replace('_', ' ').Trim()));
            }
            else if (LightingEvents.TryNormalise(e.Text, out var cue) && cue != "verse" && cue != "chorus")
            {
                // Some charts keep lighting in EVENTS; plain [verse]/[chorus] there are crowd cues, not lights.
                chart.Lighting.Add(new TextEvent(e.Tick, cue));
            }
        }
    }

    private static void ReadVenue(MidiTrack track, SongChart chart)
    {
        foreach (var e in track.Events)
        {
            if (e.Kind == MidiEventKind.Text || e.Kind == MidiEventKind.Lyric)
            {
                if (LightingEvents.TryNormalise(e.Text, out var cue)) chart.Lighting.Add(new TextEvent(e.Tick, cue));
            }
            else if (e.Kind == MidiEventKind.NoteOn)
            {
                // Rock Band 2 era keyframes and effects as notes.
                var cue = e.Note switch
                {
                    50 => "keyframe_first",
                    49 => "keyframe_previous",
                    48 => "keyframe_next",
                    _ => null,
                };
                if (cue is not null) chart.Lighting.Add(new TextEvent(e.Tick, cue));
            }
        }
    }

    private static GuitarTrack ReadGuitar(MidiTrack source, long hopoThreshold, long sustainCutoff, int starPowerNote)
    {
        var track = new GuitarTrack();
        var enhancedOpens = source.Events.Any(e => e.Kind == MidiEventKind.Text && e.Text.Trim('[', ']', ' ') == "ENHANCED_OPENS");

        // Pair note-ons with note-offs.
        var open = new Dictionary<int, long>();
        var notes = new List<(long Start, long End, int Note)>();
        var sysex = new List<(long Start, long End, int Difficulty, int Type)>();
        var sysexOpen = new Dictionary<(int, int), long>();
        foreach (var e in source.Events)
        {
            switch (e.Kind)
            {
                case MidiEventKind.NoteOn:
                    if (open.TryGetValue(e.Note, out var prevStart)) notes.Add((prevStart, e.Tick, e.Note));
                    open[e.Note] = e.Tick;
                    break;
                case MidiEventKind.NoteOff:
                    if (open.Remove(e.Note, out var start)) notes.Add((start, e.Tick, e.Note));
                    break;
                case MidiEventKind.SysEx:
                    // Phase Shift sysex: 50 53 00 00 <difficulty|FF> <type> <on/off> F7
                    var d = e.Data;
                    if (d is { Length: >= 7 } && d[0] == 0x50 && d[1] == 0x53 && d[2] == 0 && d[3] == 0)
                    {
                        var key = (d[4] == 0xFF ? -1 : d[4], (int)d[5]);
                        if (d[6] != 0) sysexOpen[key] = e.Tick;
                        else if (sysexOpen.Remove(key, out var sStart)) sysex.Add((sStart, e.Tick, key.Item1, key.Item2));
                    }
                    break;
            }
        }

        var sysexIndex = new Dictionary<(int Difficulty, int Type), SpanIndex>();
        bool InSysex(long tick, int difficulty, int type)
        {
            if (!sysexIndex.TryGetValue((difficulty, type), out var index))
            {
                sysexIndex[(difficulty, type)] = index = new SpanIndex(sysex
                    .Where(s => s.Type == type && (s.Difficulty == -1 || s.Difficulty == difficulty))
                    .Select(s => (s.Start, s.End)));
            }

            return index.Contains(tick);
        }

        var noteIndex = new Dictionary<int, SpanIndex>();
        bool InNote(long tick, int note)
        {
            if (!noteIndex.TryGetValue(note, out var index))
                noteIndex[note] = index = new SpanIndex(notes.Where(n => n.Note == note).Select(n => (n.Start, n.End)));
            return index.Contains(tick);
        }

        for (var diff = 0; diff < 4; diff++)
        {
            var baseNote = 60 + (12 * diff);
            var chords = new SortedDictionary<long, GuitarChord>();
            foreach (var (start, end, note) in notes)
            {
                int lane;
                if (note >= baseNote && note <= baseNote + 4) lane = note - baseNote + 1;
                else if (enhancedOpens && note == baseNote - 1) lane = 0;
                else continue;

                if (!chords.TryGetValue(start, out var chord)) chords[start] = chord = new GuitarChord { Tick = start };
                chord.LaneMask |= (byte)(1 << lane);
                var length = end - start;
                chord.Sustains[lane] = length > sustainCutoff ? length : 0;
            }

            var list = track.Difficulties[diff];
            foreach (var chord in chords.Values)
            {
                // Phase Shift open-note sysex turns green into open.
                if (InSysex(chord.Tick, diff, 1) && (chord.LaneMask & 2) != 0)
                {
                    chord.LaneMask = (byte)((chord.LaneMask & ~2) | 1);
                    chord.Sustains[0] = chord.Sustains[1];
                    chord.Sustains[1] = 0;
                }

                if ((chord.LaneMask & 1) != 0 && chord.LaneMask != 1)
                {
                    chord.LaneMask &= 0xFE;
                    chord.Sustains[0] = 0;
                }

                if (InNote(chord.Tick, TapNote) || InSysex(chord.Tick, diff, 4)) chord.Style = NoteStyle.Tap;
                else if (InNote(chord.Tick, baseNote + 5)) chord.Force = ForceKind.Hopo;
                else if (InNote(chord.Tick, baseNote + 6)) chord.Force = ForceKind.Strum;
                list.Add(chord);
            }

            GuitarStyles.Apply(list, hopoThreshold);
        }

        foreach (var (start, end, note) in notes)
        {
            if (note == starPowerNote) track.StarPower.Add(new Phrase(start, end));
            else if (note == SoloNote && starPowerNote != SoloNote) track.Solos.Add(new Phrase(start, end));
        }

        return track;
    }
}
