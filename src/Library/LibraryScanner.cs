using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using StageTourCustomSongs.Charts;

namespace StageTourCustomSongs.Library;

/// <summary>Rates a converted song with the game's radars: the song file, then which difficulties have notes in the lead, second and drum parts.</summary>
public delegate (byte[]?[] Lead, byte[]?[] Second, byte[]?[] Drums) RateSong(byte[] songFile, bool[] lead, bool[] second, bool[] drums);

/// <summary>Finds song folders and converts them, without touching the game except through <see cref="RateSong"/>.</summary>
public static class LibraryScanner
{
    /// <summary>
    /// Every folder under the roots (the roots included) with a song.ini and a notes.mid or notes.chart.
    /// A song folder's own subfolders are not searched. Folders that cannot be read are passed over.
    /// </summary>
    public static IEnumerable<string> FindSongFolders(IEnumerable<string> roots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            var pending = new Stack<string>();
            pending.Push(Path.GetFullPath(root));
            while (pending.Count > 0)
            {
                var folder = pending.Pop();
                if (!seen.Add(folder)) continue;
                if (File.Exists(Path.Combine(folder, "song.ini")) && CustomSong.FindChart(folder) is not null)
                {
                    yield return folder;
                    continue;
                }

                string[] children;
                try
                {
                    children = Directory.GetDirectories(folder);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(children, StringComparer.OrdinalIgnoreCase);
                for (var i = children.Length - 1; i >= 0; i--) pending.Push(children[i]);
            }
        }
    }

    /// <summary>Converts a song folder and rates it. Never throws: a song that cannot be used comes back with <see cref="CachedSong.Skip"/> set.</summary>
    public static CachedSong Convert(string folder, RateSong rate, out SongChart? chart)
    {
        var prepared = Prepare(folder);
        chart = prepared.Chart;
        Rate(prepared, rate);
        if (prepared.Record.Skip is not null) chart = null;
        return prepared.Record;
    }

    /// <summary>
    /// Everything but the rating: reads and converts the chart without touching the game, so it can run on any thread.
    /// Never throws: a song that cannot be used comes back with <see cref="CachedSong.Skip"/> set and no song file.
    /// </summary>
    public static PreparedSong Prepare(string folder)
    {
        var ini = SongIni.Read(Path.Combine(folder, "song.ini"));
        var chartFile = CustomSong.FindChart(folder);
        var record = new CachedSong
        {
            Folder = folder,
            Ini = FileStamp.Of(Path.Combine(folder, "song.ini")),
            ChartFile = chartFile is null ? "" : Path.GetFileName(chartFile),
            Chart = chartFile is null ? default : FileStamp.Of(chartFile),
        };
        var prepared = new PreparedSong(record, ini);

        if (chartFile is null)
        {
            record.Skip = "no notes.mid or notes.chart";
            return prepared;
        }

        try
        {
            var read = CustomSong.ReadChart(chartFile, ini);
            record.HasLead = read.Guitar.ContainsKey(GuitarPart.Lead);
            record.Second = read.Guitar.ContainsKey(GuitarPart.Bass) ? GuitarPart.Bass
                : read.Guitar.ContainsKey(GuitarPart.Rhythm) ? GuitarPart.Rhythm : null;
            record.HasDrums = read.Drums is not null;
            record.DrumsFromFiveLane = read.Drums?.FromFiveLane ?? false;
            if (!record.HasGuitar && !record.HasDrums)
            {
                record.Skip = "no guitar, bass, rhythm or drum part";
                return prepared;
            }

            record.LengthMs = CustomSong.MeasureLengthMs(read, ini);
            record.Bpm = read.Tempos.Count > 0 ? 60_000_000f / read.Tempos[0].MicrosPerQuarter : 120f;
            record.LightingEvents = read.Lighting.Count;
            record.ChartHash = SHA256.HashData(File.ReadAllBytes(chartFile));
            prepared.SongFile = CustomSong.Compile(read, ini, record.LengthMs);
            prepared.Lead = Difficulties(read, record.HasLead ? GuitarPart.Lead : null);
            prepared.Second = Difficulties(read, record.Second);
            prepared.Drums = read.Drums is { } drums ? drums.Difficulties.Select(d => d.Count > 0).ToArray() : new bool[4];
            prepared.Chart = read;
        }
        catch (Exception e)
        {
            record.Skip = $"could not convert ({e.GetType().Name}: {e.Message})";
        }

        return prepared;
    }

    /// <summary>Fills in the radars of a prepared song and lets go of its song file. A rating failure skips the song instead of throwing.</summary>
    public static void Rate(PreparedSong prepared, RateSong rate)
    {
        var record = prepared.Record;
        if (record.Skip is not null || prepared.SongFile is null) return;
        try
        {
            var (lead, second, drums) = rate(prepared.SongFile, prepared.Lead, prepared.Second, prepared.Drums);
            record.LeadRadars = lead;
            record.SecondRadars = second;
            record.DrumRadars = drums;
        }
        catch (Exception e)
        {
            record.Skip = $"could not convert ({e.GetType().Name}: {e.Message})";
        }
        finally
        {
            prepared.SongFile = null;
            prepared.Chart = null;
        }
    }

    private static bool[] Difficulties(SongChart chart, GuitarPart? part)
    {
        var has = new bool[4];
        if (part is { } p && chart.Guitar.TryGetValue(p, out var track))
        {
            for (var i = 0; i < 4; i++) has[i] = track.Difficulties[i].Count > 0;
        }

        return has;
    }
}

/// <summary>A converted song waiting to be rated.</summary>
public sealed class PreparedSong
{
    public PreparedSong(CachedSong record, SongIni ini)
    {
        Record = record;
        Ini = ini;
    }

    public CachedSong Record { get; }
    public SongIni Ini { get; }
    public byte[]? SongFile { get; set; }
    public SongChart? Chart { get; set; }
    public bool[] Lead { get; set; } = new bool[4];
    public bool[] Second { get; set; } = new bool[4];
    public bool[] Drums { get; set; } = new bool[4];
}
