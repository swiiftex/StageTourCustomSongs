using System;
using System.IO;
using StageTourCustomSongs.Installer;
using StageTourCustomSongs.Library;
using Xunit;

namespace StageTourCustomSongs.Tests;

public sealed class InstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stcs-game-" + Guid.NewGuid().ToString("N").Substring(0, 8));

    public InstallerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void AFolderIsTheGameOnlyWithTheGameExeAndMelonLoaderNeedsItsLoaderFiles()
    {
        var game = new GameFolder(_root);
        Assert.False(game.HasGame);
        File.WriteAllText(game.Combine(GameFolder.GameExe), "");
        Assert.True(game.HasGame);

        Assert.False(game.HasMelonLoader);
        File.WriteAllText(game.Combine("version.dll"), "");
        Assert.False(game.HasMelonLoader);
        Directory.CreateDirectory(game.Combine("MelonLoader", "net6"));
        File.WriteAllText(game.Combine("MelonLoader", "net6", "MelonLoader.dll"), "");
        Assert.True(game.HasMelonLoader);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UninstallRemovesTheModAndOnlyWhenAskedItsSettingsAndCache(bool settingsToo)
    {
        var game = new GameFolder(_root);
        Directory.CreateDirectory(game.Combine("Mods"));
        File.WriteAllText(game.ModPath, "");
        File.WriteAllText(game.Combine("Mods", "SomeoneElsesMod.dll"), "");
        ModSettings.SetSongFolders(game.SettingsPath, new[] { "D:\\Songs" });
        File.WriteAllText(game.CachePath, "");

        game.Uninstall(settingsToo);

        Assert.False(game.HasMod);
        Assert.True(File.Exists(game.Combine("Mods", "SomeoneElsesMod.dll")));
        Assert.Equal(!settingsToo, File.Exists(game.SettingsPath));
        Assert.Equal(!settingsToo, File.Exists(game.CachePath));
    }

    [Fact]
    public void TheGameIsFoundInSteamWhenItIsInstalledHere()
    {
        var found = GameFolder.FindInSteam();
        if (found is null) return; // Stage Tour is not installed on this machine
        Assert.True(new GameFolder(found).HasGame);
    }
}
