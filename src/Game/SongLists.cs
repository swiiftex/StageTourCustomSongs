using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient.Common;
using Il2CppRebirthCommon.Info;
using Il2CppRebirthCommon.Song;
using Il2CppRebirthCommon.Utils;

namespace StageTourCustomSongs.Game;

/// <summary>
/// Builds song lists with the game's own sorting, and narrows a list to the songs every active player can play
/// on the instrument their profile has picked. Lists are cached by what they hold, so switching back is instant.
/// </summary>
internal static class SongLists
{
    private static readonly Dictionary<(IntPtr Source, string Instruments), SongContainer> Narrowed = new();

    /// <summary>The instruments the active players have picked, sorted, or empty when nobody has picked one.</summary>
    public static Instrument[] ActiveInstruments()
    {
        var players = GlobalVariables.Players;
        if (players is null) return Array.Empty<Instrument>();
        var picked = new SortedSet<Instrument>();
        foreach (var pair in players.ActivePlayers)
        {
            var player = pair.Item1;
            if (player is null) continue;
            var profile = player.Profile;
            if (profile is null) continue;
            var instrument = profile.Instrument;
            if (instrument != Instrument.Band) picked.Add(instrument);
        }

        return picked.ToArray();
    }

    /// <summary>The songs of <paramref name="source"/> that have a part for every instrument given.</summary>
    /// <summary>
    /// Whether the song has a part for the instrument. The game answers with a nullable number that comes back as no
    /// object at all when the part is missing, which the interop layer reports by throwing.
    /// </summary>
    private static bool HasPart(SongEntry entry, Instrument instrument)
    {
        try
        {
            return entry[instrument]?.HasValue == true;
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    public static SongContainer PlayableBy(SongContainer source, SongContainer original, Instrument[] instruments)
    {
        if (instruments.Length == 0) return source;
        var key = (source.Pointer, string.Join(",", instruments.Select(i => (int)i)));
        if (Narrowed.TryGetValue(key, out var cached)) return cached;

        var kept = new List<SongEntry>();
        foreach (var entry in source._songList)
        {
            if (instruments.All(i => HasPart(entry, i))) kept.Add(entry);
        }

        var list = Build(original, kept);
        Narrowed[key] = list;
        CustomSongsMod.Log.Msg($"{kept.Count} of {source._songList.Count} songs have parts for {string.Join(", ", instruments)}.");
        return list;
    }

    /// <summary>Forgets narrowed lists, for when the lists they came from are replaced.</summary>
    public static void Forget() => Narrowed.Clear();

    /// <summary>A list of <paramref name="songs"/>, keeping the original list's hidden songs, built by the game's own sorting.</summary>
    public static SongContainer Build(SongContainer original, List<SongEntry> songs)
    {
        var hidden = new Il2CppSystem.Collections.Generic.List<SongEntry>();
        var listed = new HashSet<IntPtr>();
        foreach (var entry in original._songList) listed.Add(entry.Pointer);
        foreach (var pair in original.SongsByID)
        {
            if (!listed.Contains(pair.Value.Pointer)) hidden.Add(pair.Value);
        }

        var genres = new Il2CppSystem.Collections.Generic.SortedDictionary<string, Il2CppSystem.Collections.Generic.List<string>>();
        foreach (var entry in songs) SongContainer.TryAddGenres(entry.Song, genres);
        return SongContainer.SortEntries(GcSafe.Touch(new Il2CppReferenceArray<SongEntry>(songs.ToArray())), hidden, genres);
    }
}
