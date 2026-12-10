using System;
using System.Collections.Generic;
using System.IO;
using StageTourCustomSongs.Charts;

namespace StageTourCustomSongs.Library;

/// <summary>A file's size and last write time, to tell whether it changed since it was cached.</summary>
public readonly record struct FileStamp(long Size, long WriteTicks)
{
    public static FileStamp Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks) : default;
    }
}

/// <summary>What converting one song folder found, kept so later starts need not convert it again.</summary>
public sealed class CachedSong
{
    public const int RadarSize = 56;

    public string Folder { get; set; } = "";
    public FileStamp Chart { get; set; }
    public FileStamp Ini { get; set; }

    /// <summary>Why the chart cannot be used, or null when it can.</summary>
    public string? Skip { get; set; }

    /// <summary>The chart's file name in the folder: notes.mid or notes.chart.</summary>
    public string ChartFile { get; set; } = "";

    public bool HasLead { get; set; }
    /// <summary>The part in the game's second guitar slot: Bass, else Rhythm; null for none.</summary>
    public GuitarPart? Second { get; set; }
    public long LengthMs { get; set; }
    public float Bpm { get; set; }
    public int LightingEvents { get; set; }
    public byte[] ChartHash { get; set; } = Array.Empty<byte>();

    /// <summary>The game's intensity radar per difficulty, Easy to Expert, as raw bytes; null where the difficulty has no notes.</summary>
    public byte[]?[] LeadRadars { get; set; } = new byte[]?[4];
    public byte[]?[] SecondRadars { get; set; } = new byte[]?[4];

    /// <summary>True when the song has a drum part (made pro drums when it was five-lane).</summary>
    public bool HasDrums { get; set; }
    public bool DrumsFromFiveLane { get; set; }
    /// <summary>The game's drum intensity radar per difficulty, as raw bytes; null where the difficulty has no notes.</summary>
    public byte[]?[] DrumRadars { get; set; } = new byte[]?[4];

    public bool HasGuitar => HasLead || Second is not null;

    public bool Matches(FileStamp chart, FileStamp ini) => Chart == chart && Ini == ini;
}

/// <summary>The scan cache, UserData\StageTourCustomSongs.cache. A file of another version, or a damaged one, reads as empty.</summary>
public static class SongCache
{
    public const string FileName = "StageTourCustomSongs.cache";
    private const int Magic = 0x43535453; // "STSC"
    private const int Version = 2;

    public static Dictionary<string, CachedSong> Load(string path)
    {
        var songs = new Dictionary<string, CachedSong>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return songs;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version) return songs;
            var count = reader.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var song = new CachedSong
                {
                    Folder = reader.ReadString(),
                    Chart = new FileStamp(reader.ReadInt64(), reader.ReadInt64()),
                    Ini = new FileStamp(reader.ReadInt64(), reader.ReadInt64()),
                };
                song.Skip = reader.ReadBoolean() ? reader.ReadString() : null;
                song.ChartFile = reader.ReadString();
                song.HasLead = reader.ReadBoolean();
                var second = reader.ReadSByte();
                song.Second = second < 0 ? null : (GuitarPart)second;
                song.LengthMs = reader.ReadInt64();
                song.Bpm = reader.ReadSingle();
                song.LightingEvents = reader.ReadInt32();
                song.ChartHash = reader.ReadBytes(reader.ReadInt32());
                ReadRadars(reader, song.LeadRadars);
                ReadRadars(reader, song.SecondRadars);
                song.HasDrums = reader.ReadBoolean();
                song.DrumsFromFiveLane = reader.ReadBoolean();
                ReadRadars(reader, song.DrumRadars);
                songs[song.Folder] = song;
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or FormatException or ArgumentException)
        {
            songs.Clear();
        }

        return songs;
    }

    public static void Save(string path, IEnumerable<CachedSong> songs)
    {
        var list = new List<CachedSong>(songs);
        var temp = path + ".tmp";
        using (var writer = new BinaryWriter(File.Create(temp)))
        {
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(list.Count);
            foreach (var song in list)
            {
                writer.Write(song.Folder);
                writer.Write(song.Chart.Size);
                writer.Write(song.Chart.WriteTicks);
                writer.Write(song.Ini.Size);
                writer.Write(song.Ini.WriteTicks);
                writer.Write(song.Skip is not null);
                if (song.Skip is not null) writer.Write(song.Skip);
                writer.Write(song.ChartFile);
                writer.Write(song.HasLead);
                writer.Write((sbyte)(song.Second is { } s ? (int)s : -1));
                writer.Write(song.LengthMs);
                writer.Write(song.Bpm);
                writer.Write(song.LightingEvents);
                writer.Write(song.ChartHash.Length);
                writer.Write(song.ChartHash);
                WriteRadars(writer, song.LeadRadars);
                WriteRadars(writer, song.SecondRadars);
                writer.Write(song.HasDrums);
                writer.Write(song.DrumsFromFiveLane);
                WriteRadars(writer, song.DrumRadars);
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    private static void ReadRadars(BinaryReader reader, byte[]?[] radars)
    {
        for (var i = 0; i < 4; i++)
        {
            var length = reader.ReadInt32();
            radars[i] = length < 0 ? null : reader.ReadBytes(length);
            if (radars[i] is { } r && r.Length != length) throw new EndOfStreamException();
        }
    }

    private static void WriteRadars(BinaryWriter writer, byte[]?[] radars)
    {
        for (var i = 0; i < 4; i++)
        {
            var radar = radars[i];
            writer.Write(radar?.Length ?? -1);
            if (radar is not null) writer.Write(radar);
        }
    }
}
