using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StageTourCustomSongs.Audio;

/// <summary>The game's audio stems (same numbers as its SongStem).</summary>
public enum Stem
{
    BackingTrack = 0,
    Guitar = 1,
    Bass = 2,
    Rhythm = 3,
    Keys = 4,
    Drums = 5,
    Vocals = 6,
    Crowd = 7,
    CountIn = 8,
}

/// <summary>Finds a custom song's audio files and sorts them into the game's stems.</summary>
public static class StemFiles
{
    /// <summary>
    /// Audio formats songs can use: the first four the game's FMOD plays itself, .opus and .m4a the mod decodes
    /// (see <see cref="Decoding.PcmReader"/>).
    /// </summary>
    public static readonly string[] Playable = { ".ogg", ".mp3", ".wav", ".flac", ".opus", ".m4a" };

    private static readonly Dictionary<string, Stem> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["song"] = Stem.BackingTrack,
        ["guitar"] = Stem.Guitar,
        ["bass"] = Stem.Bass,
        ["rhythm"] = Stem.Rhythm,
        ["keys"] = Stem.Keys,
        ["drums"] = Stem.Drums,
        ["drums_1"] = Stem.Drums,
        ["drums_2"] = Stem.Drums,
        ["drums_3"] = Stem.Drums,
        ["drums_4"] = Stem.Drums,
        ["vocals"] = Stem.Vocals,
        ["vocals_1"] = Stem.Vocals,
        ["vocals_2"] = Stem.Vocals,
        ["crowd"] = Stem.Crowd,
    };

    /// <summary>The playable files of each stem, and the names of audio files that cannot be played.</summary>
    public static Dictionary<Stem, List<string>> Find(string folder, out List<string> unplayable)
    {
        var stems = new Dictionary<Stem, List<string>>();
        unplayable = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!Names.TryGetValue(Path.GetFileNameWithoutExtension(file), out var stem)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (Playable.Contains(ext))
            {
                if (!stems.TryGetValue(stem, out var list)) stems[stem] = list = new List<string>();
                list.Add(file);
            }
            else if (ext is ".aac" or ".wma" or ".aiff" or ".aif")
            {
                unplayable.Add(Path.GetFileName(file));
            }
        }

        return stems;
    }

    /// <summary>The stem an FMOD programmer instrument of the game's song event plays, from its name.</summary>
    public static Stem? ForInstrument(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var n = new string(name.Where(char.IsLetter).ToArray()).ToLowerInvariant();
        if (n.Contains("backing") || n == "song") return Stem.BackingTrack;
        if (n.Contains("count")) return Stem.CountIn;
        if (n.Contains("crowd")) return Stem.Crowd;
        if (n.Contains("rhythm")) return Stem.Rhythm;
        if (n.Contains("bass")) return Stem.Bass;
        if (n.Contains("guitar") || n.Contains("lead")) return Stem.Guitar;
        if (n.Contains("key")) return Stem.Keys;
        if (n.Contains("drum")) return Stem.Drums;
        if (n.Contains("vocal") || n.Contains("vox")) return Stem.Vocals;
        return null;
    }
}
