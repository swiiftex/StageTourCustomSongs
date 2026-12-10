using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using StageTourCustomSongs.Audio;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Compiled;

namespace StageTourCustomSongs.Library;

/// <summary>
/// One song folder from a Clone Hero / YARG library. What the song list needs comes from <see cref="Record"/>;
/// the chart itself is read and converted only when the song is played.
/// </summary>
public sealed class CustomSong
{
    public const string IdPrefix = "custom_";

    private readonly Lazy<SongChart> _chart;
    private readonly Lazy<byte[]> _songFile;

    public CustomSong(CachedSong record, SongIni ini, Dictionary<Stem, List<string>> stems, SongChart? chart = null)
    {
        Record = record;
        Folder = record.Folder;
        Ini = ini;
        Stems = stems;
        ChartFile = Path.Combine(Folder, record.ChartFile);
        Id = IdFor(Folder);
        _chart = chart is not null ? new Lazy<SongChart>(chart) : new Lazy<SongChart>(() => ReadChart(ChartFile, Ini));
        _songFile = new Lazy<byte[]>(() => Compile(Chart, Ini, LengthMs));
    }

    public string Id { get; }
    public string Folder { get; }
    public string ChartFile { get; }
    public CachedSong Record { get; }
    public SongIni Ini { get; }
    public Dictionary<Stem, List<string>> Stems { get; }
    public long LengthMs => Record.LengthMs;

    /// <summary>The chart, read on first use.</summary>
    public SongChart Chart => _chart.Value;

    /// <summary>The song as the game's song file: header, then the compiled chart. Built on first use.</summary>
    public byte[] SongFile => _songFile.Value;

    public string? AlbumArt =>
        new[] { "album.png", "album.jpg", "album.jpeg" }.Select(n => Path.Combine(Folder, n)).FirstOrDefault(File.Exists);

    public static bool IsCustomId(string? id) => id is not null && id.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>A stable id from the folder path, so the same song keeps its id between runs.</summary>
    public static string IdFor(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        return IdPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16].ToLowerInvariant();
    }

    /// <summary>notes.mid when there is one, else notes.chart; null when the folder has neither.</summary>
    public static string? FindChart(string folder)
    {
        var mid = Path.Combine(folder, "notes.mid");
        if (File.Exists(mid)) return mid;
        var chart = Path.Combine(folder, "notes.chart");
        return File.Exists(chart) ? chart : null;
    }

    public static SongChart ReadChart(string chartFile, SongIni ini) =>
        chartFile.EndsWith(".mid", StringComparison.OrdinalIgnoreCase) ? MidiChartReader.Read(chartFile, ini) : ChartFileReader.Read(chartFile, ini);

    public static long MeasureLengthMs(SongChart chart, SongIni ini)
    {
        if (ini.SongLengthMs > 0) return ini.SongLengthMs;
        var tempo = new TempoMap(chart.Resolution, chart.Tempos);
        return tempo.ToMicros(chart.LastTick) / 1000 + 3000;
    }

    public static byte[] Compile(SongChart chart, SongIni ini, long lengthMs) =>
        ChartCompiler.SongFile(ChartCompiler.Compile(chart, ini.DelayMs * 1000, lengthMs * 1000));
}
