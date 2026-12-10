using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient.Common;
using Il2CppRebirthClient.Common.Audio;
using Il2CppRebirthCommon.Parsing;
using Il2CppRebirthCommon.Song;
using MelonLoader;
using MelonLoader.Utils;
using StageTourCustomSongs.Audio;
using StageTourCustomSongs.Library;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: MelonInfo(typeof(StageTourCustomSongs.Game.CustomSongsMod), "Stage Tour Custom Songs", "0.1.0", "swiift")]
[assembly: MelonGame("RedOctane Games", "Stage Tour")]

namespace StageTourCustomSongs.Game;

/// <summary>
/// Adds songs from a Clone Hero / YARG library to Stage Tour's song list, for offline play only.
/// Custom songs are hidden whenever the game is in an online room or matchmaking, and nothing about them
/// is ever submitted online (scores, stats, achievements, leaderboards, performance data).
/// </summary>
public sealed class CustomSongsMod : MelonMod
{
    internal static MelonLogger.Instance Log = null!;
    private static CustomSongsMod? _instance;

    private ModSettings _settings = null!;
    private string _cachePath = "";
    private SongContainer? _original;
    private SongContainer? _withCustom;
    private LibraryLoader? _loader;
    private bool _installed;
    private bool _failed;
    private float _nextGateCheck;
    private static bool _filterBroken;
    private string _lastFlags = string.Empty;

    public override void OnInitializeMelon()
    {
        Log = LoggerInstance;
        _instance = this;
        GameSongs.MainThreadId = Environment.CurrentManagedThreadId;

        var settingsPath = Path.Combine(MelonEnvironment.UserDataDirectory, ModSettings.FileName);
        _cachePath = Path.Combine(MelonEnvironment.UserDataDirectory, SongCache.FileName);
        _settings = ModSettings.Load(settingsPath, out var created);
        if (created) Log.Msg($"Created {settingsPath}. Add SongFolder lines to it to choose where songs are searched for.");

        Fmod.Bind(Path.Combine(MelonEnvironment.GameRootDirectory, "StageTour_Data"));
        try
        {
            SongHooks.Install();
        }
        catch (Exception e)
        {
            _failed = true;
            Log.Error("Custom songs are off for this session: the game's song loading could not be gated. " + e);
            return;
        }

        try
        {
            LibraryNavigation.Install();
        }
        catch (Exception e)
        {
            Log.Error("Holding orange to skip song list sections is off: " + e);
        }

        Log.Msg("Custom songs are for offline play only. They are hidden in online rooms and never submitted online.");
        if (_settings.SongFolders.Count == 0) Log.Warning($"No song folders are set: add SongFolder lines to {settingsPath}.");
        else Log.Msg("Song folders: " + string.Join("; ", _settings.SongFolders));
    }

    public override void OnUpdate()
    {
        while (CustomSongAudio.Log.TryDequeue(out var line)) Log.Msg("Song event: " + line);
        SearchBar.Tick();
        if (_failed) return;

        try
        {
            ScanIndicator.Tick();
            if (!_installed) TryInstall();
            else if (_loader is { Done: true }) FinishLoading();
            else if (_loader is not null)
            {
                _loader.Pump(PumpBudgetMs());
                ScanIndicator.Progress(_loader.Processed, _loader.Found);
            }
            else if (Time.unscaledTime >= _nextGateCheck)
            {
                _nextGateCheck = Time.unscaledTime + 0.25f;
                // Also follows players joining, leaving or changing instrument while the everyone filter is on.
                if (GateOnline()) RefreshOpenLibrary();
            }
        }
        catch (Exception e)
        {
            _failed = true;
            Log.Error("Custom songs are off for this session: " + e);
            if (_original is not null && GlobalVariables.Songs is { } songs) songs.Cache = _original;
        }
    }

    /// <summary>
    /// Main-thread time per frame for adding scanned songs: generous in menus, where a slower frame is not felt,
    /// and small while a song is being played so gameplay stays smooth.
    /// </summary>
    private const double MenuBudgetMs = 20, GameplayBudgetMs = 2;

    private float _nextGameplayCheck;
    private bool _inGameplay;

    private double PumpBudgetMs()
    {
        if (Time.unscaledTime >= _nextGameplayCheck)
        {
            _nextGameplayCheck = Time.unscaledTime + 1f;
            _inGameplay = Object.FindAnyObjectByType<Il2CppRebirthClient.Gameplay.GameplayManager>() is not null;
        }

        return _inGameplay ? GameplayBudgetMs : MenuBudgetMs;
    }

    public override void OnApplicationQuit() => _loader?.StopAndSave();

    /// <summary>Once the game has its song list and FMOD, starts searching the song folders in the background.</summary>
    private void TryInstall()
    {
        var manager = GlobalVariables.Songs;
        var cache = manager?.Cache;
        if (cache is null || cache.Count == 0) return;

        var studio = Il2CppFMODUnity.RuntimeManager.StudioSystem;
        if (!studio.isValid()) return;
        var eventId = SongAudio._songEvent.Guid;
        CustomSongAudio.Init(studio.handle, new Fmod.Guid { A = eventId.Data1, B = eventId.Data2, C = eventId.Data3, D = eventId.Data4 });

        _installed = true;
        _original = cache;
        if (_settings.SongFolders.Count == 0) return;
        GameSongs.LearnGameGenres(cache);

        var settings = cache._songList.Count > 0 ? cache._songList[0].Settings : new SettingsInfo();
        _loader = LibraryLoader.Start(_settings.SongFolders, _cachePath, cache, settings);
        Log.Msg("Searching the song folders in the background; custom songs appear in the song list when it finishes.");
    }

    private void FinishLoading()
    {
        var result = _loader!.Outcome;
        _loader = null;
        if (result.Error is not null)
        {
            Log.Error("The song search failed: " + result.Error);
            ScanIndicator.Finished("Custom songs could not be loaded (see the MelonLoader log)");
            return;
        }

        var skipped = result.Skipped.Count == 0 ? "none" : string.Join("; ", result.Skipped.OrderByDescending(p => p.Value).Select(p => $"{p.Value} {p.Key}"));
        Log.Msg($"Song search done in {result.Took.TotalSeconds:0.0}s: {result.Found} song folders, {result.Added} added " +
                $"({result.FromCache} from the cache, {result.Converted} converted). Skipped: {skipped}.");
        foreach (var failure in result.Failures.Take(20)) Log.Warning("Not added: " + failure);
        if (result.Failures.Count > 20) Log.Warning($"...and {result.Failures.Count - 20} more not added.");

        ScanIndicator.Finished(result.Added == 0
            ? "No custom songs found"
            : $"{result.Added:N0} custom songs added" + (result.Found > result.Added ? $"  ({result.Found - result.Added:N0} skipped)" : ""));
        if (result.Container is null)
        {
            Log.Warning("No custom songs were added.");
            return;
        }

        _withCustom = result.Container;
        SongLists.Forget();
        Log.Msg($"The song list now has {_withCustom.Count} songs (the game's own: {_original!.Count}).");
        if (GateOnline()) RefreshOpenLibrary();
    }

    /// <summary>Redraws the music library if it is open, so a swapped song list shows at once.</summary>
    internal static void RefreshOpenLibrary()
    {
        try
        {
            var library = Object.FindAnyObjectByType<Il2CppRebirthClient.Menu.MusicLibrary.MusicLibrary>();
            if (library is not null && library.isActiveAndEnabled) library.RefreshSongList();
        }
        catch (Exception e)
        {
            Log.Warning("Could not refresh the music library: " + e.Message);
        }
    }

    /// <summary>The sort menu's "Official songs only" setting.</summary>
    internal static bool OfficialOnly => _instance?._settings.OfficialSongsOnly ?? false;

    /// <summary>Changes the setting, saves it, and swaps the song list at once. Returns true when the list changed.</summary>
    internal static bool SetOfficialOnly(bool value)
    {
        var mod = _instance;
        if (mod is null || mod._settings.OfficialSongsOnly == value) return false;
        try
        {
            mod._settings.SetOfficialSongsOnly(value);
        }
        catch (Exception e)
        {
            Log.Warning("Could not save the setting: " + e.Message);
        }

        Log.Msg(value ? "Showing official songs only." : "Showing custom songs too.");
        return !mod._failed && mod.GateOnline();
    }

    /// <summary>The sort menu's "Playable by everyone" setting.</summary>
    internal static bool PlayableByEveryoneOnly => _instance?._settings.PlayableByEveryoneOnly ?? false;

    /// <summary>Changes the setting, saves it, and swaps the song list at once. Returns true when the list changed.</summary>
    internal static bool SetPlayableByEveryoneOnly(bool value)
    {
        var mod = _instance;
        if (mod is null || mod._settings.PlayableByEveryoneOnly == value) return false;
        try
        {
            mod._settings.SetPlayableByEveryoneOnly(value);
        }
        catch (Exception e)
        {
            Log.Warning("Could not save the setting: " + e.Message);
        }

        Log.Msg(value ? $"Showing songs every player can play ({string.Join(", ", SongLists.ActiveInstruments())})." : "Showing songs for any instrument.");
        return !mod._failed && mod.GateOnline();
    }

    /// <summary>
    /// Shows custom songs only while the game is not in an online room or matchmaking, and the player has not
    /// chosen official songs only. Returns true when it swapped the song list.
    /// </summary>
    private bool GateOnline()
    {
        var manager = GlobalVariables.Songs;
        if (manager is null || _original is null) return false;

        var social = GlobalVariables.Social;
        var inRoom = social is not null && social.IsInRoom;
        var matchmaking = social is not null && social.IsMatchmaking;
        var online = inRoom || matchmaking;

        if (_settings.LogOnlineFlags)
        {
            var flags = social is null ? "no social manager" : $"in room {inRoom}, host {social.IsHost}, members {social.RoomMemberCount}, matchmaking {matchmaking}";
            if (flags != _lastFlags)
            {
                _lastFlags = flags;
                Log.Msg($"Online state: {flags}. Custom songs {(online ? "hidden" : "shown")}.");
            }
        }

        // Online the game's own list is left exactly as it is; the filters below are offline only.
        SongContainer wanted;
        if (online) wanted = _original;
        else
        {
            wanted = _settings.OfficialSongsOnly || _withCustom is null ? _original : _withCustom;
            if (_settings.PlayableByEveryoneOnly && !_filterBroken)
            {
                try
                {
                    wanted = SongLists.PlayableBy(wanted, _original, SongLists.ActiveInstruments());
                }
                catch (Exception e)
                {
                    // A broken filter shows every song rather than taking custom songs away.
                    _filterBroken = true;
                    Log.Error("The 'playable by all players' filter failed and is off for this session: " + e);
                }
            }
        }

        if (manager.Cache.Pointer == wanted.Pointer) return false;
        manager.Cache = wanted;
        return true;
    }
}
