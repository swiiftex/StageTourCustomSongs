using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient.Common.Song;
using Il2CppRebirthCommon.IO.Native;
using Il2CppRebirthCommon.Parsing;
using Il2CppRebirthCommon.Parsing.Drums;
using Il2CppRebirthCommon.Parsing.Guitar;
using Il2CppRebirthCommon.Song;
using Il2CppRebirthCommon.Utils;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Library;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StageTourCustomSongs.Game;

/// <summary>A custom song as the game sees it: its SongEntry, a stand-in SongNode, and its song file in native memory.</summary>
internal sealed class GameSong
{
    public GameSong(CustomSong song, SongEntry entry, SongNode node)
    {
        Song = song;
        Entry = entry;
        Node = node;
    }

    public CustomSong Song { get; }
    public SongEntry Entry { get; }
    public SongNode Node { get; }

    /// <summary>Album art state, kept by <see cref="GameSongs.EnsureAlbumArt"/> on the main thread.</summary>
    internal bool ArtTried { get; set; }
    internal LinkedListNode<GameSong>? ArtNode { get; set; }

    private IntPtr _bytes;
    private int _length;

    /// <summary>The song file as a span the game's parsers can read. The memory stays until the mod unloads.</summary>
    public unsafe NativeSpan<byte> Span()
    {
        lock (this)
        {
            if (_bytes == IntPtr.Zero)
            {
                var file = Song.SongFile;
                _bytes = Marshal.AllocHGlobal(file.Length);
                Marshal.Copy(file, 0, _bytes, file.Length);
                _length = file.Length;
            }
        }

        var span = new NativeSpan<byte>();
        span.Ptr = (byte*)_bytes;
        span.Length = _length;
        return span;
    }
}

/// <summary>Turns custom songs into the game's objects.</summary>
internal static class GameSongs
{
    public static readonly ConcurrentDictionary<string, GameSong> ById = new(StringComparer.Ordinal);
    public static readonly ConcurrentDictionary<IntPtr, GameSong> ByNode = new();

    /// <summary>
    /// The game's objects for a converted song, from its cached record (no chart is read here). Safe on a worker
    /// thread attached to IL2CPP; album art is loaded later, on the main thread, when the song list shows the song.
    /// </summary>
    public static GameSong Create(CustomSong song, SettingsInfo settings)
    {
        var node = NewNode(song.Id);
        var record = song.Record;
        var difficulties = new DifficultyInfo();
        difficulties.Band = Math.Clamp(song.Ini.GetInt("diff_band", song.Ini.GetInt("diff_guitar", song.Ini.GetInt("diff_drums", 3))), 0, 6);
        if (record.HasLead) difficulties.LeadGuitar = Radars(record.LeadRadars);
        if (record.Second is not null) difficulties.RhythmGuitar = Radars(record.SecondRadars);
        if (record.HasDrums)
        {
            // One drum track serves both: drums plays it with cymbals folded onto toms, pro drums as it is.
            difficulties.Drums = DrumRadars(record.DrumRadars);
            difficulties.ProDrums = DrumRadars(record.DrumRadars);
        }

        var entry = new SongEntry(song.Id, Info(song), ChartInfo(song), difficulties, settings, Credits());
        entry.IsEnabled = true;

        var result = new GameSong(song, entry, node);
        ById[song.Id] = result;
        ByNode[node.Pointer] = result;
        return result;
    }

    /// <summary>
    /// Rates a converted song with the game's own parser and radar maths. Each radar comes back as its raw bytes,
    /// for the scan cache. Throws when the game cannot read the song file.
    /// </summary>
    public static unsafe (byte[]?[] Lead, byte[]?[] Second, byte[]?[] Drums) Rate(byte[] songFile, bool[] lead, bool[] second, bool[] drums)
    {
        var memory = Marshal.AllocHGlobal(songFile.Length);
        try
        {
            Marshal.Copy(songFile, 0, memory, songFile.Length);
            var span = new NativeSpan<byte> { Ptr = (byte*)memory, Length = songFile.Length };
            var chart = SongNode.LoadChart("custom_rating", span, Il2CppSystem.Threading.CancellationToken.None)
                        ?? throw new InvalidDataException("the game could not read the converted chart");
            return (Rate(chart.FiveFretGuitar, lead), Rate(chart.FiveFretRhythm, second), RateDrums(chart, drums));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    public const int DrumRadarSize = 40;

    private static byte[]?[] RateDrums(Chart chart, bool[] has)
    {
        var radars = new byte[]?[4];
        var track = chart.FourLaneDrums;
        if (track is null || Array.IndexOf(has, true) < 0) return radars;
        if (Unsafe.SizeOf<DrumsIntensityRadar>() != DrumRadarSize) throw new InvalidOperationException("the game's drum radar layout changed");
        var measures = chart.BeatMap.Measure;
        for (var i = 0; i < 4; i++)
        {
            if (!has[i]) continue;
            var notes = i switch { 0 => track.Easy, 1 => track.Medium, 2 => track.Hard, _ => track.Expert };
            if (notes is null) continue;
            var radar = DrumsIntensityRadar.Process(notes, measures);
            radars[i] = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref radar, 1)).ToArray();
        }

        return radars;
    }

    private static RadarGroup<DrumsIntensityRadar> DrumRadars(byte[]?[] cached)
    {
        var group = new RadarGroup<DrumsIntensityRadar>();
        for (var i = 0; i < 4; i++)
        {
            if (cached[i] is not { Length: DrumRadarSize } bytes) continue;
            var value = new Il2CppSystem.Nullable<DrumsIntensityRadar>(MemoryMarshal.Read<DrumsIntensityRadar>(bytes));
            switch (i)
            {
                case 0: group.Easy = value; break;
                case 1: group.Medium = value; break;
                case 2: group.Hard = value; break;
                default: group.Expert = value; break;
            }
        }

        return group;
    }

    private static byte[]?[] Rate(FiveFretTrack track, bool[] has)
    {
        if (Unsafe.SizeOf<GuitarIntensityRadar>() != CachedSong.RadarSize) throw new InvalidOperationException("the game's radar layout changed");
        var radars = new byte[]?[4];
        for (var i = 0; i < 4; i++)
        {
            if (!has[i]) continue;
            var radar = GuitarIntensityRadar.Process(i switch { 0 => track.Easy, 1 => track.Medium, 2 => track.Hard, _ => track.Expert });
            radars[i] = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref radar, 1)).ToArray();
        }

        return radars;
    }

    private static RadarGroup<GuitarIntensityRadar> Radars(byte[]?[] cached)
    {
        var group = new RadarGroup<GuitarIntensityRadar>();
        for (var i = 0; i < 4; i++)
        {
            if (cached[i] is not { } bytes) continue;
            var radar = MemoryMarshal.Read<GuitarIntensityRadar>(bytes);
            var value = new Il2CppSystem.Nullable<GuitarIntensityRadar>(radar);
            switch (i)
            {
                case 0: group.Easy = value; break;
                case 1: group.Medium = value; break;
                case 2: group.Hard = value; break;
                default: group.Expert = value; break;
            }
        }

        return group;
    }

    /// <summary>
    /// A SongNode for a custom song. It is never constructed (that would open the game's encrypted package):
    /// only its id and album art are set, and the mod answers every load the game asks of it.
    /// </summary>
    private static SongNode NewNode(string id)
    {
        var ptr = IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<SongNode>.NativeClassPtr);
        var node = new SongNode(ptr);
        node._Id_k__BackingField = id;
        // Its finalizer would close a package file the stand-in never opened.
        Il2CppSystem.GC.SuppressFinalize(node);
        return node;
    }

    // ---- Genres: one spelling per genre, the game's own when it has one, chosen as each song is made. ----
    // The game's genre list fails on two spellings of one genre ("Pop-Rock", "Pop Rock"). They are settled here, before
    // the song exists, because changing a genre afterwards means writing into the game's arrays, which its garbage
    // collector does not see (see GcSafe).

    private static readonly Dictionary<string, string> Genres = new(StringComparer.Ordinal);

    public static void LearnGameGenres(SongContainer original)
    {
        foreach (var pair in original.SongsByID)
        {
            var info = pair.Value.Song;
            foreach (var list in new[] { info.Genre, info.SubGenre })
            {
                if (list is null) continue;
                foreach (var genre in list)
                {
                    if (!string.IsNullOrWhiteSpace(genre)) Genres.TryAdd(GenreKey(genre), genre);
                }
            }
        }
    }

    /// <summary>The way the game groups genres: accents, spacing and case ignored.</summary>
    private static string GenreKey(string genre) =>
        StringTransformations.RemoveUnwantedWhitespace(StringTransformations.RemoveDiacritics(genre)).ToLowerInvariant();

    private static string GenreSpelling(string genre)
    {
        var key = GenreKey(genre);
        if (!Genres.TryGetValue(key, out var spelling)) Genres[key] = spelling = genre;
        return spelling;
    }

    private static string OrElse(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();

    private static SongInfo Info(CustomSong song)
    {
        var ini = song.Ini;
        var info = new SongInfo();
        // Never blank: the game's sorting groups songs by the first letter of these.
        info.Name = new StringGroup(OrElse(ini.Name, Path.GetFileName(song.Folder)));
        info.Artist = GcSafe.Touch(new Il2CppReferenceArray<StringGroup>(new[] { new StringGroup(OrElse(ini.Artist, "Unknown Artist")) }));
        info.Album = new StringGroup(OrElse(ini.Album, "Unknown Album"));
        // As in the game's SongInfo.DEFAULT: one genre always, and lists a song lacks are null, not empty
        // (the song details show Genre[0], and SubGenre[0] whenever SubGenre is set).
        info.Genre = !string.IsNullOrWhiteSpace(ini.Genre) ? GcSafe.Strings(GenreSpelling(ini.Genre.Trim())) : SongInfo.DEFAULT.Genre;
        info.SubGenre = null;
        info.Year = ini.Year;
        // Null, not empty, when there is no year: the year sort cuts the last digit off this text to make a decade.
        info._yearAsString = ini.Year > 0 ? ini.Year.ToString() : null;
        info.AlbumTrack = ini.GetInt("album_track", 0);
        info.SongLength = song.LengthMs;
        info.BPM = new Il2CppStructArray<float>(new[] { song.Record.Bpm });
        info.CoverArtist = null;
        info.OriginalArtist = null;
        info.AlbumOrganizer = null;
        info.Source = SourceManifest.Base;
        return GcSafe.Touch(info);
    }

    private static ChartInfo ChartInfo(CustomSong song)
    {
        var ini = song.Ini;
        var info = new ChartInfo();
        info.Author = GcSafe.Strings(ini.Charter.Length > 0 ? new[] { ini.Charter } : Array.Empty<string>());
        var preview = ini.PreviewStartMs;
        info.PreviewStart = (uint)(preview >= 0 ? preview : song.LengthMs / 3);
        var phrase = SongIni.StripTags(ini.Get("loading_phrase"));
        info.LoadingPhrase = GcSafe.Strings(phrase.Length > 0 ? new[] { phrase } : Array.Empty<string>());
        info.FileSize = song.Record.Chart.Size;
        info.ChartHash = new Il2CppStructArray<byte>(song.Record.ChartHash);
        info.AudioHash = new Il2CppStructArray<byte>(song.Record.ChartHash);
        return GcSafe.Touch(info);
    }

    private static CreditsInfo Credits()
    {
        var empty = Array.Empty<string>();
        var credits = new CreditsInfo();
        credits.AlbumCoverArtist = GcSafe.Strings(empty);
        credits.Arranger = GcSafe.Strings(empty);
        credits.Composer = GcSafe.Strings(empty);
        credits.CourtesyOf = GcSafe.Strings(empty);
        credits.Engineer = GcSafe.Strings(empty);
        credits.Masterer = GcSafe.Strings(empty);
        credits.Mixer = GcSafe.Strings(empty);
        credits.Performer = GcSafe.Strings(empty);
        credits.Producer = GcSafe.Strings(empty);
        credits.Publisher = GcSafe.Strings(empty);
        credits.Writer = GcSafe.Strings(empty);
        credits.Licenses = GcSafe.Strings(empty);
        credits.Links = GcSafe.Strings(empty);
        return GcSafe.Touch(credits);
    }

    // ---- Album art: decoded when the song list first shows a song, and only the most recent kept. ----

    private const int AlbumArtKept = 200;
    private static readonly LinkedList<GameSong> ArtLoaded = new();

    /// <summary>The managed thread the game's main loop runs on; album art is only decoded there.</summary>
    public static int MainThreadId { get; set; } = -1;

    /// <summary>Gives the song's stand-in node its album art if it has none yet. Does nothing off the main thread.</summary>
    public static void EnsureAlbumArt(GameSong song)
    {
        if (Environment.CurrentManagedThreadId != MainThreadId) return;
        if (song.ArtNode is not null)
        {
            ArtLoaded.Remove(song.ArtNode);
            ArtLoaded.AddLast(song.ArtNode);
            return;
        }

        if (song.ArtTried) return;
        song.ArtTried = true;
        try
        {
            var texture = LoadAlbumArt(song.Song);
            if (texture is null) return;
            song.Node.AlbumArt = texture;
            song.ArtNode = ArtLoaded.AddLast(song);
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Warning($"{song.Song.Ini.Name}: no album art ({e.GetType().Name}: {e.Message})");
            return;
        }

        while (ArtLoaded.Count > AlbumArtKept && ArtLoaded.First is { } oldest)
        {
            var old = oldest.Value;
            ArtLoaded.RemoveFirst();
            var texture = old.Node.AlbumArt;
            old.Node.AlbumArt = null;
            old.ArtNode = null;
            old.ArtTried = false;
            if (texture is not null) Object.Destroy(texture);
        }
    }

    private static Texture2D? LoadAlbumArt(CustomSong song)
    {
        var path = song.AlbumArt;
        if (path is null) return null;
        var bytes = File.ReadAllBytes(path);
        var texture = new Texture2D(2, 2);
        if (!ImageDecoder.Load(texture, bytes))
        {
            Object.Destroy(texture);
            return null;
        }

        texture.name = song.Id;
        texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return texture;
    }
}

/// <summary>
/// Decodes PNG and JPG files into a texture with Unity's own decoder. The generated ImageConversion.LoadImage
/// wrappers fail in this game (they go through ReadOnlySpan, which Il2CppInterop cannot call), so this calls the
/// engine function underneath them directly, with the image's bytes pinned for the call.
/// </summary>
internal static unsafe class ImageDecoder
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ManagedSpanWrapper
    {
        public byte* Begin;
        public int Length;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte LoadImageInjected(IntPtr texture, ManagedSpanWrapper* data, byte markNonReadable);

    private static LoadImageInjected? _load;

    /// <summary>Main thread only. The texture stays readable, as the game may read album art pixels.</summary>
    public static bool Load(Texture2D texture, byte[] image)
    {
        _load ??= IL2CPP.ResolveICall<LoadImageInjected>("UnityEngine.ImageConversion::LoadImage_Injected");
        var native = texture.m_CachedPtr;
        if (native == IntPtr.Zero) return false;
        fixed (byte* bytes = image)
        {
            var span = new ManagedSpanWrapper { Begin = bytes, Length = image.Length };
            return _load(native, &span, 0) != 0;
        }
    }
}
