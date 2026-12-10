using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace StageTourCustomSongs.Charts;

/// <summary>The [song] section of a song.ini, with the values the converter needs.</summary>
public sealed class SongIni
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public static SongIni Read(string path) => Parse(File.Exists(path) ? File.ReadAllText(path) : string.Empty);

    public static SongIni Parse(string text)
    {
        var ini = new SongIni();
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var eq = line.IndexOf('=');
            if (eq <= 0 || line.TrimStart().StartsWith("[", StringComparison.Ordinal)) continue;
            ini._values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }

        return ini;
    }

    public string Get(string key, string fallback = "") => _values.TryGetValue(key, out var v) ? v : fallback;

    public int GetInt(string key, int fallback) =>
        _values.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

    public long GetLong(string key, long fallback) =>
        _values.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

    public bool GetBool(string key) =>
        _values.TryGetValue(key, out var v) && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    public string Name => StripTags(Get("name", "Unknown Song"));
    public string Artist => StripTags(Get("artist", "Unknown Artist"));
    public string Album => StripTags(Get("album"));
    public string Genre => StripTags(Get("genre"));
    public string Charter => StripTags(Get("charter", Get("frets")));
    public int Year => int.TryParse(new string(Get("year").TrimStart(',', ' ').Split(' ')[0].ToCharArray()), out var y) ? y : 0;
    public long SongLengthMs => GetLong("song_length", 0);
    public long PreviewStartMs => GetLong("preview_start_time", -1);
    public long DelayMs => GetLong("delay", 0);
    public int StarPowerNote => GetInt("multiplier_note", GetInt("star_power_note", 116));

    /// <summary>Notes this close or closer after another become natural hopos.</summary>
    public long HopoThresholdTicks(int resolution, bool midi)
    {
        var explicitTicks = GetLong("hopo_frequency", 0);
        if (explicitTicks > 0) return explicitTicks;
        if (GetBool("eighthnote_hopo")) return resolution / 2 + 1;
        // Clone Hero's defaults: 65/192 of a beat in .chart files, 170/480 in MIDI files.
        return midi ? resolution * 170L / 480 : resolution * 65L / 192;
    }

    /// <summary>Sustains this short or shorter are played as plain notes.</summary>
    public long SustainCutoffTicks(int resolution)
    {
        var explicitTicks = GetLong("sustain_cutoff_threshold", -1);
        return explicitTicks >= 0 ? explicitTicks : resolution / 3;
    }

    /// <summary>Removes Clone Hero rich-text tags such as &lt;color=#ffa500&gt;.</summary>
    public static string StripTags(string s)
    {
        var result = new System.Text.StringBuilder(s.Length);
        var depth = 0;
        foreach (var c in s)
        {
            if (c == '<') { depth++; continue; }
            if (c == '>' && depth > 0) { depth--; continue; }
            if (depth == 0) result.Append(c);
        }

        return result.ToString().Trim();
    }
}
