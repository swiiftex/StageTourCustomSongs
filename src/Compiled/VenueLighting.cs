using System;
using System.Collections.Generic;
using StageTourCustomSongs.Charts;

namespace StageTourCustomSongs.Compiled;

/// <summary>
/// Turns a chart's lighting into what the game's venue reads: palette names for the stage lights, exact YARG cues
/// for the YALCY Stage Tour Link mod (as "yalcy:" venue triggers, which the game itself ignores), and moods.
/// Charts without lighting get palettes from their section names, like the game's own songs.
/// </summary>
public static class VenueLighting
{
    public const string TriggerPrefix = "yalcy:";

    public static List<TextEvent> Palettes(SongChart chart)
    {
        var result = new List<TextEvent> { new(0, "neutral") };
        var any = false;
        foreach (var e in chart.Lighting)
        {
            var palette = PaletteFor(e.Text);
            if (palette is null) continue;
            any = true;
            result.Add(new TextEvent(e.Tick, palette));
        }

        if (!any)
        {
            foreach (var s in chart.Sections) result.Add(new TextEvent(s.Tick, PaletteForSection(s.Text)));
        }

        return Collapse(result);
    }

    public static List<TextEvent> YalcyTriggers(SongChart chart)
    {
        var result = new List<TextEvent>();
        foreach (var e in chart.Lighting) result.Add(new TextEvent(e.Tick, TriggerPrefix + e.Text));
        return result;
    }

    public static List<(long Tick, byte Mood)> Moods(SongChart chart)
    {
        var result = new List<(long, byte)> { (0, 2) }; // neutral
        foreach (var s in chart.Sections)
        {
            var n = s.Text.ToLowerInvariant();
            byte mood = n.Contains("chorus") ? (byte)1 // excited
                : n.Contains("solo") ? (byte)3 // powerful
                : n.Contains("intro") || n.Contains("outro") || n.Contains("bridge") ? (byte)0 // light
                : (byte)2;
            if (result[^1].Item2 != mood) result.Add((s.Tick, mood));
        }

        return result;
    }

    /// <summary>The Stage Tour palette for a lighting cue, or null for strobes, keyframes and effects.</summary>
    public static string? PaletteFor(string cue) => cue switch
    {
        "default" or "intro" => "neutral",
        "verse" or "manual_warm" or "loop_warm" or "sweep" or "flare_slow" => "pop_verse",
        "manual_cool" or "loop_cool" or "harmony" or "silhouettes" or "silhouettes_spot" or "searchlights" => "harmonious_1",
        "chorus" or "frenzy" or "flare_fast" => "pop_chorus",
        "dischord" or "stomp" or "bre" => "metal_chorus",
        "blackout_fast" or "blackout_slow" or "blackout_spot" => "off",
        _ => null,
    };

    public static string PaletteForSection(string section)
    {
        var n = section.ToLowerInvariant();
        if (n.Contains("chorus")) return "pop_chorus";
        if (n.Contains("solo") || n.Contains("breakdown")) return "metal_chorus";
        if (n.Contains("verse")) return "pop_verse";
        if (n.Contains("bridge") || n.Contains("interlude")) return "harmonious_1";
        return "neutral";
    }

    private static List<TextEvent> Collapse(List<TextEvent> events)
    {
        var result = new List<TextEvent>();
        foreach (var e in events)
        {
            if (result.Count > 0 && result[^1].Text == e.Text) continue;
            if (result.Count > 0 && result[^1].Tick == e.Tick) result[^1] = e;
            else result.Add(e);
        }

        return result;
    }
}
