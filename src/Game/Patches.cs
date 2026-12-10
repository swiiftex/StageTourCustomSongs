using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppCysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient;
using Il2CppRebirthClient.Common.Achievements;
using Il2CppRebirthClient.Common.Audio;
using Il2CppRebirthClient.Common.Helpers;
using Il2CppRebirthClient.Common.Progression;
using Il2CppRebirthClient.Common.Song;
using Il2CppRebirthClient.Gameplay;
using Il2CppRebirthClient.Menu.MusicLibrary;
using Il2CppRebirthCommon.Info;
using Il2CppRebirthCommon.Parsing;
using Il2CppRebirthCommon.Song;
using Il2CppSystem.Threading;
using StageTourCustomSongs.Audio;
using StageTourCustomSongs.Library;

namespace StageTourCustomSongs.Game;

// ---- Loading custom songs: the game asks its song nodes, the mod answers for custom ones. ----

[HarmonyPatch(typeof(SongManager), nameof(SongManager.GetSongNode))]
internal static class GetSongNodePatch
{
    private static bool Prefix(string id, ref SongNode __result)
    {
        if (!CustomSong.IsCustomId(id) || !GameSongs.ById.TryGetValue(id, out var song)) return true;
        GameSongs.EnsureAlbumArt(song);
        __result = song.Node;
        return false;
    }
}

// Chart, lip sync and audio loading, and every online report, are gated natively in SongHooks.

// ---- Leaderboards: custom songs have none, so the request is never sent. ----

/// <summary>Leaderboards are fetched by song id; custom songs have none, so the request is never sent.</summary>
internal static class LeaderboardSongs
{
    public static readonly HashSet<IntPtr> ShowingCustom = new();
}

[HarmonyPatch(typeof(Leaderboard), nameof(Leaderboard.Initialize))]
internal static class LeaderboardInitPatch
{
    private static void Prefix(Leaderboard __instance, SongEntry songEntry)
    {
        lock (LeaderboardSongs.ShowingCustom)
        {
            if (CustomSong.IsCustomId(songEntry?.Id)) LeaderboardSongs.ShowingCustom.Add(__instance.Pointer);
            else LeaderboardSongs.ShowingCustom.Remove(__instance.Pointer);
        }
    }
}

[HarmonyPatch(typeof(Leaderboard), nameof(Leaderboard.PopulateLeaderboard))]
internal static class LeaderboardPopulatePatch
{
    private static bool Prefix(Leaderboard __instance)
    {
        lock (LeaderboardSongs.ShowingCustom) return !LeaderboardSongs.ShowingCustom.Contains(__instance.Pointer);
    }
}

[HarmonyPatch(typeof(TopTenLeaderboard), nameof(TopTenLeaderboard.Initialize))]
internal static class TopTenInitPatch
{
    private static void Prefix(TopTenLeaderboard __instance, SongEntry songEntry)
    {
        lock (LeaderboardSongs.ShowingCustom)
        {
            if (CustomSong.IsCustomId(songEntry?.Id)) LeaderboardSongs.ShowingCustom.Add(__instance.Pointer);
            else LeaderboardSongs.ShowingCustom.Remove(__instance.Pointer);
        }
    }
}

[HarmonyPatch(typeof(TopTenLeaderboard), nameof(TopTenLeaderboard.PopulateTopTenLeaderboard))]
internal static class TopTenPopulatePatch
{
    private static bool Prefix(TopTenLeaderboard __instance)
    {
        bool custom;
        lock (LeaderboardSongs.ShowingCustom) custom = LeaderboardSongs.ShowingCustom.Contains(__instance.Pointer);
        if (!custom) return true;
        __instance.ResetLeaderboardToEmpty();
        return false;
    }
}

// ---- The song search bar: run the search again when the game rebuilds the list. ----

[HarmonyPatch(typeof(MusicLibrary), nameof(MusicLibrary.RefreshSongList))]
internal static class SearchAfterRefresh
{
    private static void Postfix(MusicLibrary __instance)
    {
        try
        {
            SearchBar.ListRefreshed(__instance);
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Warning("Could not search the refreshed song list: " + e.Message);
        }
    }
}
