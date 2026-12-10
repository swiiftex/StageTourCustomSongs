using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace StageTourCustomSongs.Charts;

/// <summary>Reads Clone Hero / Moonscraper .chart files.</summary>
public static class ChartFileReader
{
    private static readonly string[] DifficultyNames = { "Easy", "Medium", "Hard", "Expert" };
    private static readonly (string Name, GuitarPart Part)[] Parts =
    {
        ("Single", GuitarPart.Lead),
        ("DoubleBass", GuitarPart.Bass),
        ("DoubleRhythm", GuitarPart.Rhythm),
    };

    public static SongChart Read(string path, SongIni ini) => Parse(File.ReadAllText(path), ini);

    public static SongChart Parse(string text, SongIni ini)
    {
        var chart = new SongChart();
        var sections = SplitSections(text);

        if (sections.TryGetValue("Song", out var song))
        {
            foreach (var (key, value) in song)
            {
                if (key == "Resolution" && int.TryParse(Unquote(value), out var res) && res > 0) chart.Resolution = res;
            }
        }

        if (sections.TryGetValue("SyncTrack", out var sync))
        {
            foreach (var (key, value) in sync)
            {
                if (!long.TryParse(key, out var tick)) continue;
                var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (parts[0] == "B" && long.TryParse(parts[1], out var milliBpm) && milliBpm > 0)
                {
                    chart.Tempos.Add(new TempoChange(tick, (long)Math.Round(60_000_000_000.0 / milliBpm)));
                }
                else if (parts[0] == "TS" && int.TryParse(parts[1], out var num) && num > 0)
                {
                    var exp = parts.Length > 2 && int.TryParse(parts[2], out var e) ? e : 2;
                    chart.TimeSigs.Add(new TimeSigChange(tick, num, exp));
                }
            }
        }

        if (sections.TryGetValue("Events", out var events))
        {
            foreach (var (key, value) in events)
            {
                if (!long.TryParse(key, out var tick)) continue;
                var parts = value.Split(' ', 2);
                if (parts.Length < 2 || parts[0] != "E") continue;
                var text2 = Unquote(parts[1].Trim());
                if (text2.StartsWith("section ", StringComparison.OrdinalIgnoreCase))
                {
                    chart.Sections.Add(new TextEvent(tick, text2.Substring(8).Trim()));
                }
                else if (LightingEvents.TryNormalise(text2, out var cue))
                {
                    chart.Lighting.Add(new TextEvent(tick, cue));
                }
            }
        }

        var hopoThreshold = ini.HopoThresholdTicks(chart.Resolution, midi: false);
        var sustainCutoff = ini.SustainCutoffTicks(chart.Resolution);
        foreach (var (name, part) in Parts)
        {
            GuitarTrack? track = null;
            for (var d = 0; d < 4; d++)
            {
                if (!sections.TryGetValue(DifficultyNames[d] + name, out var lines)) continue;
                track ??= new GuitarTrack();
                ReadGuitarDifficulty(lines, track, d, hopoThreshold, sustainCutoff, readPhrases: d == 3);
            }

            if (track is { IsEmpty: false }) chart.Guitar[part] = track;
        }

        ReadDrums(sections, ini, chart);
        chart.Finish();
        return chart;
    }

    /// <summary>
    /// [EasyDrums] … [ExpertDrums]: N 0 kick, 1 red, 2 yellow, 3 blue, 4 green (orange on five-lane), 5 green on
    /// five-lane, 32 Expert+ kick, 34-38 accents and 40-44 ghosts for lanes 1-5, 66-68 cymbal markers for
    /// yellow, blue and green, 109 flam. S 2 star power, S 64 fill, S 65 roll, S 66 trill.
    /// </summary>
    private static void ReadDrums(Dictionary<string, List<(string Key, string Value)>> sections, SongIni ini, SongChart chart)
    {
        var difficulties = new List<(string Key, string Value)>?[4];
        for (var d = 0; d < 4; d++) sections.TryGetValue(DifficultyNames[d] + "Drums", out difficulties[d]);
        if (difficulties.All(l => l is null)) return;

        var parsed = new List<(int Difficulty, long Tick, string Kind, int Code, long Length)>();
        string? solo = null;
        long soloStart = 0;
        var track = new DrumTrack();
        for (var d = 0; d < 4; d++)
        {
            if (difficulties[d] is not { } lines) continue;
            foreach (var (key, value) in lines)
            {
                if (!long.TryParse(key, out var tick)) continue;
                var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && (parts[0] == "N" || parts[0] == "S") && int.TryParse(parts[1], out var code) && long.TryParse(parts[2], out var length))
                {
                    parsed.Add((d, tick, parts[0], code, length));
                }
                else if (parts[0] == "E" && parts.Length >= 2 && d == 3)
                {
                    solo = Unquote(string.Join(' ', parts, 1, parts.Length - 1));
                    if (solo == "solo") soloStart = tick;
                    else if (solo == "soloend") track.Solos.Add(new Phrase(soloStart, tick));
                }
            }
        }

        var fiveLane = ini.GetBool("five_lane_drums") || parsed.Any(p => p.Kind == "N" && p.Code == 5);
        var pro = !fiveLane && (ini.GetBool("pro_drums") || parsed.Any(p => p.Kind == "N" && p.Code is >= 66 and <= 68));

        for (var d = 0; d < 4; d++)
        {
            var hits = new SortedDictionary<long, RawDrumHit>();
            RawDrumHit At(long tick) => hits.TryGetValue(tick, out var h) ? h : hits[tick] = new RawDrumHit { Tick = tick };
            foreach (var (_, tick, _, code, _) in parsed.Where(p => p.Difficulty == d && p.Kind == "N"))
            {
                var hit = At(tick);
                switch (code)
                {
                    case 0: hit.Kick = true; break;
                    case 32 when d == 3: hit.DoubleKick = true; break;
                    case >= 1 and <= 5 when code <= (fiveLane ? 5 : 4): hit.Lanes[code - 1] = true; break;
                    case >= 34 and <= 38: hit.Accent[code - 34] = true; break;
                    case >= 40 and <= 44: hit.Ghost[code - 40] = true; break;
                    case >= 66 and <= 68: hit.Cymbal[code - 65] = true; break;
                    case 109: hit.Flam = true; break;
                }
            }

            track.Difficulties[d].AddRange(DrumConverter.Convert(hits.Values, fiveLane, pro));
        }

        // Phrases are charted on every difficulty; read them from the hardest one that has any.
        var phraseDifficulty = Enumerable.Range(0, 4).Reverse().FirstOrDefault(d => parsed.Any(p => p.Difficulty == d && p.Kind == "S"), 3);
        foreach (var (_, tick, _, code, length) in parsed.Where(p => p.Difficulty == phraseDifficulty && p.Kind == "S"))
        {
            var phrase = new Phrase(tick, tick + length);
            switch (code)
            {
                case 2: track.StarPower.Add(phrase); break;
                case 64: track.Fills.Add(phrase); break;
                case 65: track.Rolls.Add(phrase); break;
                case 66: track.Trills.Add(phrase); break;
            }
        }

        track.FromFiveLane = fiveLane;
        if (!track.IsEmpty) chart.Drums = track;
    }

    private static void ReadGuitarDifficulty(List<(string Key, string Value)> lines, GuitarTrack track, int difficulty,
        long hopoThreshold, long sustainCutoff, bool readPhrases)
    {
        // Collect every note, flag and phrase per tick first: a tick's flags apply to all of its notes.
        var notes = new SortedDictionary<long, (byte Mask, long[] Lengths, bool Forced, bool Tap)>();
        long? soloStart = null;

        foreach (var (key, value) in lines)
        {
            if (!long.TryParse(key, out var tick)) continue;
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            if (parts[0] == "N" && parts.Length >= 3 && int.TryParse(parts[1], out var fret) && long.TryParse(parts[2], out var length))
            {
                notes.TryGetValue(tick, out var entry);
                entry.Lengths ??= new long[6];
                switch (fret)
                {
                    case >= 0 and <= 4:
                        entry.Mask |= (byte)(2 << fret);
                        entry.Lengths[fret + 1] = length;
                        break;
                    case 7:
                        entry.Mask |= 1;
                        entry.Lengths[0] = length;
                        break;
                    case 5:
                        entry.Forced = true;
                        break;
                    case 6:
                        entry.Tap = true;
                        break;
                }

                notes[tick] = entry;
            }
            else if (parts[0] == "S" && parts.Length >= 3 && parts[1] == "2" && long.TryParse(parts[2], out var spLength) && readPhrases)
            {
                track.StarPower.Add(new Phrase(tick, tick + spLength));
            }
            else if (parts[0] == "E" && readPhrases)
            {
                var ev = Unquote(string.Join(' ', parts, 1, parts.Length - 1));
                if (ev == "solo") soloStart = tick;
                else if (ev == "soloend" && soloStart is { } start)
                {
                    track.Solos.Add(new Phrase(start, tick));
                    soloStart = null;
                }
            }
        }

        var list = track.Difficulties[difficulty];
        foreach (var (tick, entry) in notes)
        {
            if (entry.Mask == 0) continue; // flags without notes
            var mask = entry.Mask;
            if ((mask & 1) != 0 && mask != 1) mask &= 0xFE; // an open note cannot be part of a chord
            var chord = new GuitarChord { Tick = tick, LaneMask = mask };
            for (var lane = 0; lane < 6; lane++)
            {
                if ((mask & (1 << lane)) != 0) chord.Sustains[lane] = entry.Lengths![lane] > sustainCutoff ? entry.Lengths[lane] : 0;
            }

            chord.Style = entry.Tap ? NoteStyle.Tap : NoteStyle.Strum;
            chord.Force = entry.Forced ? ForceKind.Flip : ForceKind.None;
            list.Add(chord);
        }

        GuitarStyles.Apply(list, hopoThreshold);
    }

    private static Dictionary<string, List<(string Key, string Value)>> SplitSections(string text)
    {
        var result = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
        List<(string, string)>? current = null;
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                current = new List<(string, string)>();
                result[line.Substring(1, line.Length - 2)] = current;
                continue;
            }

            if (current is null || line == "{" || line == "}") continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            current.Add((line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim()));
        }

        return result;
    }

    private static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s.Substring(1, s.Length - 2) : s;

    internal static bool TryParseInt(string s, out int value) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}
