using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace StageTourCustomSongs.Installer;

/// <summary>
/// Installs MelonLoader, the mod loader the mod runs in, from its official GitHub release. The version is the one
/// the mod is built and tested against, and the download is checked against that release's published checksum.
/// </summary>
public static class MelonLoaderDownload
{
    public const string Version = "0.7.3";
    public const string Url = "https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip";
    public const string Sha256 = "5b2b2f3d1cd42b59ec886c5bdc2663edae87a0097a4f4a8f58c0965a99dda416";
    public const string SizeText = "20 MB";

    public static async Task InstallAsync(GameFolder game, IProgress<string> progress)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var zip = Path.Combine(Path.GetTempPath(), "MelonLoader-" + Version + "-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var client = new WebClient())
            {
                client.DownloadProgressChanged += (_, e) => progress.Report($"Downloading MelonLoader {Version}: {e.ProgressPercentage}%");
                await client.DownloadFileTaskAsync(new Uri(Url), zip);
            }

            progress.Report("Checking the MelonLoader download");
            if (!string.Equals(HashOf(zip), Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The MelonLoader download did not match its published checksum, so it was not installed.");

            progress.Report($"Installing MelonLoader {Version}");
            await Task.Run(() => Extract(zip, game.Path));
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    private static string HashOf(string file)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(file);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static void Extract(string zip, string gameFolder)
    {
        var root = Path.GetFullPath(gameFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // nothing outside the game folder
            if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }
}
