using System;
using System.Collections.Generic;

namespace StageTourCustomSongs.Charts;

/// <summary>Normalises Rock Band / YARG venue text events into one set of lighting names.</summary>
public static class LightingEvents
{
    /// <summary>Lighting cues (the names YARG uses inside "lighting (...)").</summary>
    public static readonly HashSet<string> Cues = new(StringComparer.Ordinal)
    {
        "default", "intro", "verse", "chorus", "manual_cool", "manual_warm", "dischord", "stomp", "loop_cool", "loop_warm",
        "harmony", "frenzy", "silhouettes", "silhouettes_spot", "searchlights", "sweep", "blackout_fast", "blackout_slow",
        "blackout_spot", "flare_slow", "flare_fast", "bre",
    };

    public static readonly HashSet<string> Strobes = new(StringComparer.Ordinal)
    {
        "strobe_slow", "strobe_medium", "strobe_fast", "strobe_fastest", "strobe_off",
    };

    /// <summary>
    /// Turns "[lighting (chorus)]", "lighting ()", "[verse]", "[next]", "[FogOn]", "[bonusfx]" and the like into
    /// "chorus", "default", "verse", "keyframe_next", "fog_on", "bonusfx". Anything else is not lighting.
    /// </summary>
    public static bool TryNormalise(string text, out string cue)
    {
        cue = string.Empty;
        var t = text.Trim();
        if (t.StartsWith("[", StringComparison.Ordinal) && t.EndsWith("]", StringComparison.Ordinal)) t = t.Substring(1, t.Length - 2).Trim();
        var lower = t.ToLowerInvariant();

        if (lower.StartsWith("lighting", StringComparison.Ordinal))
        {
            var open = lower.IndexOf('(');
            var close = lower.LastIndexOf(')');
            if (open < 0 || close < open) return false;
            var inner = lower.Substring(open + 1, close - open - 1).Trim();
            if (inner.Length == 0) { cue = "default"; return true; }
            inner = inner switch
            {
                "blackout_spot" or "blackout_spotlight" => "blackout_spot",
                "silhouettes_spotlight" => "silhouettes_spot",
                "big_rock_ending" => "bre",
                _ => inner,
            };
            if (Cues.Contains(inner) || Strobes.Contains(inner)) { cue = inner; return true; }
            return false;
        }

        switch (lower)
        {
            case "verse": case "chorus": cue = lower; return true;
            case "first": cue = "keyframe_first"; return true;
            case "next": cue = "keyframe_next"; return true;
            case "prev": case "previous": cue = "keyframe_previous"; return true;
            case "fogon": case "fog_on": cue = "fog_on"; return true;
            case "fogoff": case "fog_off": cue = "fog_off"; return true;
            case "bonusfx": case "bonusfx_optional": cue = "bonusfx"; return true;
        }

        if (Strobes.Contains(lower)) { cue = lower; return true; }
        return false;
    }
}
