using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient.Common.Song;
using Il2CppRebirthCommon.Parsing;
using Il2CppRebirthCommon.Song;
using Il2CppRebirthCommon.Utils;
using StageTourCustomSongs.Audio;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Library;

namespace StageTourCustomSongs.Game;

/// <summary>
/// Searches the song folders and builds the song list with custom songs. Background threads only read and
/// convert files and never call the game (a thread inside the game's code can lock the game up when it frees
/// memory). Everything that touches the game, rating new songs and making their song entries, runs on the main
/// thread a few milliseconds per frame through <see cref="Pump"/>. Unchanged songs come from the scan cache.
/// </summary>
internal sealed class LibraryLoader
{
    public sealed class Result
    {
        public SongContainer? Container;
        public int Found, Added, FromCache, Converted;
        public readonly Dictionary<string, int> Skipped = new();
        public readonly List<string> Failures = new();
        public TimeSpan Took;
        public Exception? Error;
    }

    /// <summary>A folder the workers are done with: its record, and for a new song its song file waiting to be rated.</summary>
    private sealed record Ready(PreparedSong Song, bool FromCache, Dictionary<Stem, List<string>>? Stems, string? Why);

    private const int MaxWaiting = 48;
    private const int SaveEvery = 250;
    private const int ReportEvery = 500;

    private readonly IReadOnlyList<string> _roots;
    private readonly string _cachePath;
    private readonly SongContainer _original;
    private readonly SettingsInfo _settings;
    private readonly Result _result = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentQueue<Ready> _ready = new();
    private readonly SemaphoreSlim _room = new(MaxWaiting);
    private readonly Dictionary<string, CachedSong> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SongEntry> _entries = new();
    private readonly object _saveLock = new();
    private volatile bool _workersDone;
    private volatile bool _stopping;
    private bool _finished;
    private int _processed, _savedAt, _reportedAt;
    private readonly Stopwatch _mainThread = new();

    private LibraryLoader(IReadOnlyList<string> roots, string cachePath, SongContainer original, SettingsInfo settings)
    {
        _roots = roots;
        _cachePath = cachePath;
        _original = original;
        _settings = settings;
    }

    public bool Done => _finished;
    public int Processed => _processed;
    /// <summary>Song folders found; 0 while they are still being looked for.</summary>
    public int Found => Volatile.Read(ref _result.Found);
    public Result Outcome => _result;

    public static LibraryLoader Start(IReadOnlyList<string> roots, string cachePath, SongContainer original, SettingsInfo settings)
    {
        var loader = new LibraryLoader(roots, cachePath, original, settings);
        new Thread(loader.Run) { IsBackground = true, Name = "Custom song scan", Priority = ThreadPriority.BelowNormal }.Start();
        return loader;
    }

    // ---- Background: files only ----

    private void Run()
    {
        try
        {
            var cache = SongCache.Load(_cachePath);
            var folders = LibraryScanner.FindSongFolders(_roots).ToList();
            Volatile.Write(ref _result.Found, folders.Count);
            CustomSongsMod.Log.Msg($"Found {folders.Count} song folders; {cache.Count} are in the scan cache.");

            var queue = new ConcurrentQueue<string>(folders);
            var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount - 2, 1, 6))
                .Select(i => new Thread(() => Work(queue, cache)) { IsBackground = true, Name = $"Custom song scan {i + 1}", Priority = ThreadPriority.BelowNormal })
                .ToList();
            workers.ForEach(w => w.Start());
            workers.ForEach(w => w.Join());
        }
        catch (Exception e)
        {
            _result.Error = e;
        }
        finally
        {
            _workersDone = true;
        }
    }

    private void Work(ConcurrentQueue<string> queue, Dictionary<string, CachedSong> cache)
    {
        while (!_stopping && queue.TryDequeue(out var folder))
        {
            _room.Wait();
            Ready ready;
            try
            {
                var wasCached = TryCached(folder, cache, out var cached);
                var prepared = wasCached ? new PreparedSong(cached!, SongIni.Read(Path.Combine(folder, "song.ini"))) : LibraryScanner.Prepare(folder);
                var why = prepared.Record.Skip;
                Dictionary<Stem, List<string>>? stems = null;
                if (why is null)
                {
                    stems = StemFiles.Find(folder, out var unplayable);
                    if (stems.Count == 0) why = unplayable.Count > 0 ? "audio the mod cannot play yet (opus, flac or m4a)" : "no audio files";
                }

                ready = new Ready(prepared, wasCached, stems, why);
            }
            catch (Exception e)
            {
                var record = new CachedSong { Folder = folder, Skip = $"could not convert ({e.GetType().Name}: {e.Message})" };
                ready = new Ready(new PreparedSong(record, new SongIni()), false, null, record.Skip);
            }

            _ready.Enqueue(ready);
        }
    }

    /// <summary>The cached record when the chart and song.ini are unchanged and it converted (or was skipped for a lasting reason).</summary>
    private static bool TryCached(string folder, Dictionary<string, CachedSong> cache, out CachedSong? cached)
    {
        var chartFile = CustomSong.FindChart(folder);
        // A song that failed to convert is tried again every start, so a fixed converter reaches it.
        return cache.TryGetValue(folder, out cached) && chartFile is not null
            && cached.Skip?.StartsWith("could not", StringComparison.Ordinal) != true
            && cached.ChartFile.Equals(Path.GetFileName(chartFile), StringComparison.OrdinalIgnoreCase)
            && cached.Matches(FileStamp.Of(chartFile), FileStamp.Of(Path.Combine(folder, "song.ini")));
    }

    // ---- Main thread: everything that touches the game ----

    /// <summary>Rates and adds waiting songs for up to <paramref name="budgetMs"/>; builds the song list once every folder is done.</summary>
    public void Pump(double budgetMs)
    {
        if (_finished) return;
        var timer = Stopwatch.StartNew();
        _mainThread.Start();
        while (timer.Elapsed.TotalMilliseconds < budgetMs && _ready.TryDequeue(out var ready))
        {
            _room.Release();
            Add(ready);
        }

        _mainThread.Stop();

        if (_processed - _savedAt >= SaveEvery) SaveCacheInBackground();
        if (_processed - _reportedAt >= ReportEvery)
        {
            _reportedAt = _processed;
            var waiting = _ready.Count;
            CustomSongsMod.Log.Msg($"Scanning songs: {_processed} of {Found} ({_mainThread.Elapsed.TotalMilliseconds / Math.Max(1, _processed):0.0} ms of game time a song, " +
                                   $"{waiting} waiting for the game: {(waiting >= MaxWaiting - 2 ? "the game side is the slow part" : "reading files is the slow part")}).");
        }

        if (_workersDone && _ready.IsEmpty) Finish();
    }

    private void Add(Ready ready)
    {
        var record = ready.Song.Record;
        var why = ready.Why;
        try
        {
            if (!ready.FromCache && why is null)
            {
                LibraryScanner.Rate(ready.Song, GameSongs.Rate);
                why = record.Skip;
            }

            if (why is null)
            {
                var song = new CustomSong(record, ready.Song.Ini, ready.Stems!);
                _entries.Add(GameSongs.Create(song, _settings).Entry);
            }
        }
        catch (Exception e)
        {
            why = $"could not add ({e.GetType().Name}: {e.Message})";
        }

        if (ready.FromCache) _result.FromCache++;
        else _result.Converted++;
        _processed++;
        lock (_saveLock) _records[record.Folder] = record;

        if (why is null) return;
        var cut = why.IndexOf(" (", StringComparison.Ordinal);
        var bucket = why.StartsWith("could not", StringComparison.Ordinal) && cut > 0 ? why[..cut] : why;
        _result.Skipped[bucket] = _result.Skipped.GetValueOrDefault(bucket) + 1;
        if (bucket != why) _result.Failures.Add($"{record.Folder}: {why}");
    }

    private void Finish()
    {
        _finished = true;
        _result.Added = _entries.Count;
        if (_stopping) return;
        SaveCache();
        try
        {
            if (_entries.Count > 0) _result.Container = BuildWithoutBadSongs();
        }
        catch (Exception e)
        {
            _result.Error ??= e;
        }

        _result.Took = _clock.Elapsed;
    }

    /// <summary>
    /// Builds the song list. If the game's sorting fails on some custom songs, finds them by halving the list,
    /// leaves them out and says which, so one odd song.ini cannot keep the rest out of the list.
    /// </summary>
    private SongContainer BuildWithoutBadSongs()
    {
        try
        {
            return BuildContainer(_original, _entries);
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Warning("The game could not sort every custom song; looking for the ones it cannot: " + e.Message.Split((char)10)[0]);
        }

        var bad = new List<SongEntry>();
        FindBad(_entries, bad);
        foreach (var entry in bad)
        {
            var folder = GameSongs.ById.TryGetValue(entry.Id, out var song) ? song.Song.Folder : entry.Id;
            _result.Failures.Add($"{folder}: the game could not sort it");
        }

        _result.Skipped["the game could not sort it"] = bad.Count;
        var bads = new HashSet<IntPtr>(bad.Select(b => b.Pointer));
        _entries.RemoveAll(e => bads.Contains(e.Pointer));
        _result.Added = _entries.Count;
        return BuildContainer(_original, _entries);
    }

    private void FindBad(List<SongEntry> songs, List<SongEntry> bad)
    {
        if (songs.Count == 0) return;
        try
        {
            BuildContainer(_original, songs);
            return;
        }
        catch (Exception)
        {
            if (songs.Count == 1)
            {
                bad.Add(songs[0]);
                return;
            }
        }

        var half = songs.Count / 2;
        FindBad(songs.GetRange(0, half), bad);
        FindBad(songs.GetRange(half, songs.Count - half), bad);
    }

    /// <summary>Stops the search and saves what it has done so far, so the next start carries on from there.</summary>
    public void StopAndSave()
    {
        if (_finished) return;
        _stopping = true;
        SaveCache();
        CustomSongsMod.Log.Msg($"Song search stopped at {_processed} songs; the next start carries on from there.");
    }

    private void SaveCacheInBackground()
    {
        _savedAt = _processed;
        List<CachedSong> snapshot;
        lock (_saveLock) snapshot = _records.Values.ToList();
        Task.Run(() => Write(snapshot));
    }

    private void SaveCache()
    {
        _savedAt = _processed;
        List<CachedSong> snapshot;
        lock (_saveLock) snapshot = _records.Values.ToList();
        Write(snapshot);
    }

    private readonly object _writeLock = new();

    private void Write(List<CachedSong> snapshot)
    {
        lock (_writeLock)
        {
            try
            {
                SongCache.Save(_cachePath, snapshot);
            }
            catch (Exception e)
            {
                CustomSongsMod.Log.Warning("Could not save the scan cache: " + e.Message);
            }
        }
    }

    private static SongContainer BuildContainer(SongContainer original, List<SongEntry> custom)
    {
        var songs = new List<SongEntry>();
        foreach (var entry in original._songList) songs.Add(entry);
        songs.AddRange(custom);
        return SongLists.Build(original, songs);
    }
}
