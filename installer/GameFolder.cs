using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using StageTourCustomSongs.Library;

namespace StageTourCustomSongs.Installer;

/// <summary>A Stage Tour install folder and the mod's files inside it.</summary>
public sealed class GameFolder
{
    public const string GameExe = "StageTour.exe";
    public const string ModFile = "StageTourCustomSongs.dll";
    public const string CacheFile = "StageTourCustomSongs.cache";
    private const string SteamFolderName = "STAGE TOUR";

    public GameFolder(string path) => Path = System.IO.Path.GetFullPath(path);

    public string Path { get; }
    public bool HasGame => File.Exists(Combine(GameExe));
    public bool HasMelonLoader => File.Exists(Combine("version.dll")) && File.Exists(Combine("MelonLoader", "net6", "MelonLoader.dll"));
    public string ModPath => Combine("Mods", ModFile);
    public bool HasMod => File.Exists(ModPath);
    public string SettingsPath => Combine("UserData", ModSettings.FileName);
    public string CachePath => Combine("UserData", CacheFile);

    public static bool GameIsRunning => Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(GameExe)).Length > 0;

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    /// <summary>Writes the mod carried inside this setup program into the Mods folder.</summary>
    public void InstallMod()
    {
        Directory.CreateDirectory(Combine("Mods"));
        using var mod = Assembly.GetExecutingAssembly().GetManifestResourceStream(ModFile)
                        ?? throw new InvalidOperationException("This setup program is missing the mod. Rebuild it with build-release.ps1.");
        using var file = File.Create(ModPath);
        mod.CopyTo(file);
    }

    /// <summary>Removes the mod, and its settings and song cache too when asked. MelonLoader stays: other mods may use it.</summary>
    public void Uninstall(bool settingsToo)
    {
        if (HasMod) File.Delete(ModPath);
        if (!settingsToo) return;
        if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
        if (File.Exists(CachePath)) File.Delete(CachePath);
    }

    /// <summary>The Stage Tour folder in any Steam library on this PC, if there is one.</summary>
    public static string? FindInSteam()
    {
        foreach (var library in SteamLibraries())
        {
            var folder = System.IO.Path.Combine(library, "steamapps", "common", SteamFolderName);
            if (File.Exists(System.IO.Path.Combine(folder, GameExe))) return folder;
        }

        return null;
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (steam is not null && seen.Add(System.IO.Path.GetFullPath(steam))) yield return steam;

        // Every other library Steam knows about is a "path" line in libraryfolders.vdf, with backslashes escaped.
        var vdf = steam is null ? null : System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (vdf is not null && File.Exists(vdf))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            {
                var library = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(library) && seen.Add(System.IO.Path.GetFullPath(library))) yield return library;
            }
        }

        var standard = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        if (seen.Add(standard)) yield return standard;
    }
}
