using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StageTourCustomSongs.Library;

/// <summary>
/// The mod's settings file, UserData\StageTourCustomSongs.ini: plain key=value lines, ; or # for comments.
/// SongFolder may appear any number of times. Created with comments on first run.
/// </summary>
public sealed class ModSettings
{
    public const string FileName = "StageTourCustomSongs.ini";

    private const string Template = """
        ; Stage Tour Custom Songs: offline play only. Custom songs are hidden in online rooms and never submitted online.
        ;
        ; Folders to search for songs. Every song folder inside them is added, however deep (a song folder has a
        ; song.ini and a notes.mid or notes.chart). Add one SongFolder line per folder, for example:
        ; SongFolder=D:\Clone Hero\Songs
        ;
        ; The first search converts every song and can take a few minutes; later starts reuse the results.

        ; Show only the game's own songs. Also set from the music library's sort menu.
        OfficialSongsOnly=false

        ; Show only songs every player can play on the instrument they picked. Also set from the sort menu.
        PlayableByEveryoneOnly=false

        ; Log the game's room and matchmaking state when it changes.
        LogOnlineFlags=true
        """;

    private readonly string _path;

    private ModSettings(string path, List<string> folders, bool officialOnly, bool everyoneOnly, bool logOnlineFlags)
    {
        _path = path;
        SongFolders = folders;
        OfficialSongsOnly = officialOnly;
        PlayableByEveryoneOnly = everyoneOnly;
        LogOnlineFlags = logOnlineFlags;
    }

    public IReadOnlyList<string> SongFolders { get; }
    public bool OfficialSongsOnly { get; private set; }
    public bool PlayableByEveryoneOnly { get; private set; }
    public bool LogOnlineFlags { get; }

    /// <summary>Reads the file, writing the commented template first when there is none.</summary>
    public static ModSettings Load(string path, out bool created)
    {
        created = !File.Exists(path);
        if (created)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteTemplate(path);
        }

        var folders = new List<string>();
        bool official = false, everyone = false, logFlags = true;
        foreach (var (key, value) in Entries(File.ReadAllLines(path)))
        {
            if (key.Equals("SongFolder", StringComparison.OrdinalIgnoreCase))
            {
                var folder = value.Trim().Trim('"');
                if (folder.Length > 0 && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
            }
            else if (key.Equals("OfficialSongsOnly", StringComparison.OrdinalIgnoreCase)) official = IsTrue(value, official);
            else if (key.Equals("PlayableByEveryoneOnly", StringComparison.OrdinalIgnoreCase)) everyone = IsTrue(value, everyone);
            else if (key.Equals("LogOnlineFlags", StringComparison.OrdinalIgnoreCase)) logFlags = IsTrue(value, logFlags);
        }

        return new ModSettings(path, folders, official, everyone, logFlags);
    }

    /// <summary>The song folders in the file, or none when there is no file. Used by the installer, so it has no side effects.</summary>
    public static List<string> ReadSongFolders(string path)
    {
        var folders = new List<string>();
        if (!File.Exists(path)) return folders;
        foreach (var (key, value) in Entries(File.ReadAllLines(path)))
        {
            if (!key.Equals("SongFolder", StringComparison.OrdinalIgnoreCase)) continue;
            var folder = value.Trim().Trim('"');
            if (folder.Length > 0 && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
        }

        return folders;
    }

    /// <summary>
    /// Replaces the file's SongFolder lines with <paramref name="folders"/>, keeping every other line, and writes the
    /// commented template first when there is no file. The new lines go where the first old one was, or after the
    /// template's explanation of song folders.
    /// </summary>
    public static void SetSongFolders(string path, IEnumerable<string> folders)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteTemplate(path);
        }

        var lines = File.ReadAllLines(path).ToList();
        var at = -1;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (!Entries(new[] { lines[i] }).Any(e => e.Key.Equals("SongFolder", StringComparison.OrdinalIgnoreCase))) continue;
            lines.RemoveAt(i);
            at = i;
        }

        if (at < 0)
        {
            at = lines.FindIndex(l => l.TrimStart().StartsWith("; The first search", StringComparison.Ordinal)) + 1;
        }

        lines.InsertRange(at, folders.Select(f => "SongFolder=" + f.Trim()).Where(l => l.Length > "SongFolder=".Length));
        File.WriteAllLines(path, lines);
    }

    private static void WriteTemplate(string path) =>
        File.WriteAllText(path, Template.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n");

    /// <summary>Changes OfficialSongsOnly and writes it back, keeping every other line as it was.</summary>
    public void SetOfficialSongsOnly(bool value)
    {
        OfficialSongsOnly = value;
        Write("OfficialSongsOnly", value);
    }

    /// <summary>Changes PlayableByEveryoneOnly and writes it back, keeping every other line as it was.</summary>
    public void SetPlayableByEveryoneOnly(bool value)
    {
        PlayableByEveryoneOnly = value;
        Write("PlayableByEveryoneOnly", value);
    }

    private void Write(string key, bool value)
    {
        var lines = File.Exists(_path) ? File.ReadAllLines(_path).ToList() : new List<string>();
        var text = key + "=" + (value ? "true" : "false");
        var at = lines.FindIndex(l => Entries(new[] { l }).Any(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)));
        if (at >= 0) lines[at] = text;
        else lines.Add(text);
        File.WriteAllLines(_path, lines);
    }

    private static IEnumerable<(string Key, string Value)> Entries(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#' or '[') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            yield return (line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
        }
    }

    private static bool IsTrue(string value, bool fallback) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" or "on" => true,
        "false" or "0" or "no" or "off" => false,
        _ => fallback,
    };
}
