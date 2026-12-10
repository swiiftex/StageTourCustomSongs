using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Library;
using Xunit;

namespace StageTourCustomSongs.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stcs-" + Guid.NewGuid().ToString("N")[..8]);

    public LibraryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Song(string relative, string chart = "notes.chart", string chartText = MinimalChart)
    {
        var folder = Path.GetFullPath(Path.Combine(_root, relative));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "song.ini"), "[song]\nname = Test\nartist = Band\n");
        File.WriteAllText(Path.Combine(folder, chart), chartText);
        return folder;
    }

    private const string MinimalChart = """
        [Song]
        {
          Resolution = 192
        }
        [SyncTrack]
        {
          0 = TS 4
          0 = B 120000
        }
        [ExpertSingle]
        {
          0 = N 0 0
          192 = N 1 0
          384 = N 2 96
        }
        """;

    private static (byte[]?[], byte[]?[], byte[]?[]) FakeRate(byte[] songFile, bool[] lead, bool[] second, bool[] drums) =>
        (lead.Select(h => h ? Enumerable.Repeat((byte)7, CachedSong.RadarSize).ToArray() : null).ToArray(),
         second.Select(h => h ? Enumerable.Repeat((byte)9, CachedSong.RadarSize).ToArray() : null).ToArray(),
         drums.Select(h => h ? Enumerable.Repeat((byte)5, 24).ToArray() : null).ToArray());

    // ---- Settings file ----

    [Fact]
    public void SettingsFileIsCreatedWithNoFoldersAndReadsSongFolderLines()
    {
        var path = Path.Combine(_root, "UserData", ModSettings.FileName);
        var first = ModSettings.Load(path, out var created);
        Assert.True(created);
        Assert.Empty(first.SongFolders);
        Assert.False(first.OfficialSongsOnly);
        Assert.True(first.LogOnlineFlags);

        File.AppendAllText(path, "SongFolder=F:\\Games\\YARG\\Songs\r\nSongFolder = \"D:\\More Songs\" \r\n; SongFolder=C:\\Ignored\r\nSongFolder=f:\\games\\yarg\\songs\r\n");
        var again = ModSettings.Load(path, out created);
        Assert.False(created);
        Assert.Equal(new[] { "F:\\Games\\YARG\\Songs", "D:\\More Songs" }, again.SongFolders);
    }

    [Fact]
    public void OfficialSongsOnlyIsWrittenBackKeepingTheOtherLines()
    {
        var path = Path.Combine(_root, ModSettings.FileName);
        ModSettings.Load(path, out _);
        File.AppendAllText(path, "SongFolder=F:\\Songs\r\n");
        var settings = ModSettings.Load(path, out _);

        settings.SetOfficialSongsOnly(true);
        var reread = ModSettings.Load(path, out _);
        Assert.True(reread.OfficialSongsOnly);
        Assert.Equal(new[] { "F:\\Songs" }, reread.SongFolders);
        Assert.Contains(File.ReadAllLines(path), l => l.StartsWith("; Folders to search for songs"));
        Assert.Single(File.ReadAllLines(path), l => l.StartsWith("OfficialSongsOnly="));
    }

    [Fact]
    public void TheInstallerReplacesSongFoldersKeepingTheOtherSettings()
    {
        var path = Path.Combine(_root, "UserData", ModSettings.FileName);
        Assert.Empty(ModSettings.ReadSongFolders(path));
        Assert.False(File.Exists(path)); // reading has no side effects

        ModSettings.SetSongFolders(path, new[] { "D:\\Songs", " E:\\More " });
        var lines = File.ReadAllLines(path);
        Assert.Contains(lines, l => l.StartsWith("; Folders to search for songs"));
        var first = Array.FindIndex(lines, l => l.StartsWith("SongFolder="));
        Assert.True(first > Array.FindIndex(lines, l => l.StartsWith("; The first search")), "folders follow their explanation");
        Assert.Equal(new[] { "D:\\Songs", "E:\\More" }, ModSettings.Load(path, out _).SongFolders);

        ModSettings.Load(path, out _).SetOfficialSongsOnly(true);
        ModSettings.SetSongFolders(path, new[] { "F:\\Only" });
        var reread = ModSettings.Load(path, out _);
        Assert.Equal(new[] { "F:\\Only" }, reread.SongFolders);
        Assert.True(reread.OfficialSongsOnly);
        Assert.Equal(first, Array.FindIndex(File.ReadAllLines(path), l => l.StartsWith("SongFolder=")));
    }

    // ---- Finding song folders ----

    [Fact]
    public void SongFoldersAreFoundAtAnyDepthButNotInsideAnotherSong()
    {
        var a = Song("Pack A/Band - One");
        var b = Song("Pack B/Sub/Deeper/Band - Two", "notes.mid", "MThd");
        var outer = Song("Band - Three");
        Song("Band - Three/extras"); // inside a song folder: not searched
        Directory.CreateDirectory(Path.Combine(_root, "Empty"));
        var noChart = Path.Combine(_root, "No Chart");
        Directory.CreateDirectory(noChart);
        File.WriteAllText(Path.Combine(noChart, "song.ini"), "[song]");

        var found = LibraryScanner.FindSongFolders(new[] { _root, Path.Combine(_root, "Pack A"), Path.Combine(_root, "missing") }).ToList();
        Assert.Equal(new[] { a, b, outer }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    // ---- Converting and caching ----

    [Fact]
    public void ConvertingASongRecordsItsPartsLengthAndRadars()
    {
        var folder = Song("Band - One");
        var record = LibraryScanner.Convert(folder, FakeRate, out var chart);

        Assert.Null(record.Skip);
        Assert.NotNull(chart);
        Assert.Equal("notes.chart", record.ChartFile);
        Assert.True(record.HasLead);
        Assert.Null(record.Second);
        Assert.Equal(120f, record.Bpm, 3);
        Assert.True(record.LengthMs > 3000);
        Assert.Equal(32, record.ChartHash.Length);
        Assert.Null(record.LeadRadars[0]);
        Assert.Equal(7, record.LeadRadars[3]![0]);
        Assert.All(record.SecondRadars, Assert.Null);
        Assert.True(record.Matches(FileStamp.Of(Path.Combine(folder, "notes.chart")), FileStamp.Of(Path.Combine(folder, "song.ini"))));
    }

    [Fact]
    public void ASongWithNoPlayablePartIsSkippedWithAReason()
    {
        var folder = Song("Keys Only", chartText: MinimalChart.Replace("[ExpertSingle]", "[ExpertKeyboard]"));
        var record = LibraryScanner.Convert(folder, FakeRate, out _);
        Assert.Equal("no guitar, bass, rhythm or drum part", record.Skip);
    }

    [Fact]
    public void ADrumOnlySongIsKeptWithItsDrumRadars()
    {
        var folder = Song("Drums Only", chartText: MinimalChart.Replace("[ExpertSingle]", "[ExpertDrums]"));
        var record = LibraryScanner.Convert(folder, FakeRate, out _);
        Assert.Null(record.Skip);
        Assert.False(record.HasGuitar);
        Assert.True(record.HasDrums);
        Assert.Equal(5, record.DrumRadars[3]![0]);
        Assert.Null(record.DrumRadars[0]);
    }

    [Fact]
    public void ARatingFailureSkipsTheSongInsteadOfThrowing()
    {
        var folder = Song("Band - Bad");
        var record = LibraryScanner.Convert(folder, (_, _, _, _) => throw new InvalidDataException("the game could not read it"), out _);
        Assert.StartsWith("could not convert (InvalidDataException", record.Skip);
    }

    [Fact]
    public void TheCacheRoundTripsAndReadsADamagedFileAsEmpty()
    {
        var good = LibraryScanner.Convert(Song("Band - One"), FakeRate, out _);
        var skipped = LibraryScanner.Convert(Song("Keys", chartText: MinimalChart.Replace("[ExpertSingle]", "[ExpertKeyboard]")), FakeRate, out _);
        var drums = LibraryScanner.Convert(Song("Drums", chartText: MinimalChart.Replace("[ExpertSingle]", "[ExpertDrums]")), FakeRate, out _);
        good.Second = GuitarPart.Bass;
        var path = Path.Combine(_root, SongCache.FileName);
        SongCache.Save(path, new[] { good, skipped, drums });

        var loaded = SongCache.Load(path);
        Assert.Equal(3, loaded.Count);
        Assert.True(loaded[drums.Folder].HasDrums);
        Assert.Equal(drums.DrumRadars[3], loaded[drums.Folder].DrumRadars[3]);
        var back = loaded[good.Folder.ToUpperInvariant()];
        Assert.Equal(good.Chart, back.Chart);
        Assert.Equal(good.Ini, back.Ini);
        Assert.Equal(good.LengthMs, back.LengthMs);
        Assert.Equal(GuitarPart.Bass, back.Second);
        Assert.Equal(good.ChartHash, back.ChartHash);
        Assert.Equal(good.LeadRadars[3], back.LeadRadars[3]);
        Assert.Null(back.LeadRadars[0]);
        Assert.Equal(skipped.Skip, loaded[skipped.Folder].Skip);

        File.WriteAllBytes(path, File.ReadAllBytes(path)[..40]);
        Assert.Empty(SongCache.Load(path));
    }

    [Fact]
    public void ChangingTheChartMakesTheCachedRecordStale()
    {
        var folder = Song("Band - One");
        var record = LibraryScanner.Convert(folder, FakeRate, out _);
        var chartPath = Path.Combine(folder, "notes.chart");
        File.AppendAllText(chartPath, "\n");
        Assert.False(record.Matches(FileStamp.Of(chartPath), FileStamp.Of(Path.Combine(folder, "song.ini"))));
    }

    [Fact]
    public void ACachedSongReadsItsChartOnlyWhenAsked()
    {
        var folder = Song("Band - One");
        var record = LibraryScanner.Convert(folder, FakeRate, out _);
        var song = new CustomSong(record, SongIni.Read(Path.Combine(folder, "song.ini")), new());
        File.Delete(Path.Combine(folder, "notes.chart"));
        Assert.Equal(record.LengthMs, song.LengthMs);
        Assert.StartsWith(CustomSong.IdPrefix, song.Id);
        Assert.ThrowsAny<IOException>(() => song.Chart);
    }
}
