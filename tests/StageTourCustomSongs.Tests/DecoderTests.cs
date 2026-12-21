using System;
using System.IO;
using System.Runtime.InteropServices;
using StageTourCustomSongs.Audio;
using StageTourCustomSongs.Audio.Decoding;
using Xunit;

namespace StageTourCustomSongs.Tests;

/// <summary>
/// The .opus and .m4a decoders, on 6-second test tones: 440 Hz on the left and 660 Hz on the right
/// (tone-mono.opus: 440 Hz), each at FFmpeg's default sine level of 1/8.
/// </summary>
public class DecoderTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [GameOpusFact]
    public void OpusDecodesToTheRightLengthPitchAndLevel()
    {
        using var reader = PcmReader.Open(Fixture("tone.opus"));
        Assert.Equal(48000, reader.SampleRate);
        Assert.Equal(6 * 48000, reader.Frames);

        var all = ReadAll(reader);
        Assert.Equal(reader.Frames, all.Length / 2);
        AssertTone(all, 48000, 440, 660);
    }

    [GameOpusFact]
    public void MonoOpusPlaysOnBothSides()
    {
        using var reader = PcmReader.Open(Fixture("tone-mono.opus"));
        var all = ReadAll(reader);
        AssertTone(all, 48000, 440, 440);
    }

    [GameOpusFact]
    public void OpusSeekingMatchesPlayingThrough() => AssertSeeksMatch(Fixture("tone.opus"));

    [Fact]
    public void M4aDecodesToTheRightLengthPitchAndLevel()
    {
        using var reader = PcmReader.Open(Fixture("tone.m4a"));
        Assert.Equal(44100, reader.SampleRate);
        Assert.InRange(reader.Frames, 6 * 44100 - 2048, 6 * 44100 + 2048);

        var all = ReadAll(reader);
        Assert.InRange(all.Length / 2, reader.Frames - 2048, reader.Frames + 2048);
        AssertTone(all, 44100, 440, 660);
    }

    [Fact]
    public void M4aSeekingMatchesPlayingThrough() => AssertSeeksMatch(Fixture("tone.m4a"));

    [GameOpusFact]
    public void MixingAddsTheFilesTogether()
    {
        using var one = PcmReader.Open(Fixture("tone.opus"));
        var single = ReadAll(one);
        using var mix = new MixReader(new[] { PcmReader.Open(Fixture("tone.opus")), PcmReader.Open(Fixture("tone.opus")) });
        var both = ReadAll(mix);

        Assert.Equal(single.Length, both.Length);
        for (var i = 0; i < single.Length; i += 97) Assert.Equal(single[i] * 2, both[i], 4);
    }

    [Fact]
    public void FlacOpusAndM4aStemsAreFound()
    {
        var folder = Directory.CreateTempSubdirectory("stems").FullName;
        try
        {
            foreach (var name in new[] { "song.opus", "guitar.flac", "bass.m4a", "drums_1.opus", "drums_2.ogg", "notes.mid" })
                File.WriteAllBytes(Path.Combine(folder, name), Array.Empty<byte>());

            var stems = StemFiles.Find(folder, out var unplayable);
            Assert.Empty(unplayable);
            Assert.Equal("song.opus", Path.GetFileName(Assert.Single(stems[Stem.BackingTrack])));
            Assert.Equal("guitar.flac", Path.GetFileName(Assert.Single(stems[Stem.Guitar])));
            Assert.Equal("bass.m4a", Path.GetFileName(Assert.Single(stems[Stem.Bass])));
            Assert.Equal(2, stems[Stem.Drums].Count);

            Assert.True(PcmReader.Decodes("song.opus"));
            Assert.True(PcmReader.Decodes("SONG.M4A"));
            Assert.False(PcmReader.Decodes("guitar.flac"));
            Assert.False(PcmReader.Decodes("drums_2.ogg"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void AssertSeeksMatch(string path)
    {
        using var straight = PcmReader.Open(path);
        var all = ReadAll(straight);

        using var reader = PcmReader.Open(path);
        foreach (var at in new long[] { 100_000, 5_000, 200_123, 0 })
        {
            reader.Seek(at);
            var part = new float[4800 * 2];
            var got = reader.Read(part);
            Assert.Equal(4800, got);
            var worst = 0f;
            for (var i = 0; i < part.Length; i++) worst = Math.Max(worst, Math.Abs(part[i] - all[at * 2 + i]));
            Assert.True(worst < 0.01f, $"after seeking to {at} the audio differs by {worst}");
        }
    }

    private static float[] ReadAll(PcmReader reader)
    {
        var result = new System.Collections.Generic.List<float>();
        var buffer = new float[1000 * 2];
        int n;
        while ((n = reader.Read(buffer)) > 0) result.AddRange(buffer.AsSpan(0, n * 2).ToArray());
        return result.ToArray();
    }

    /// <summary>Checks pitch by zero crossings and level by RMS over the second second, away from the edges.</summary>
    private static void AssertTone(float[] stereo, int rate, double left, double right)
    {
        for (var channel = 0; channel < 2; channel++)
        {
            var expected = channel == 0 ? left : right;
            int crossings = 0;
            double sum = 0;
            for (var i = rate; i < 2 * rate; i++)
            {
                float a = stereo[2 * i + channel], b = stereo[2 * (i + 1) + channel];
                if (a < 0 != b < 0) crossings++;
                sum += a * a;
            }

            Assert.InRange(crossings / 2.0, expected - 3, expected + 3);
            Assert.InRange(Math.Sqrt(sum / rate), 0.125 / Math.Sqrt(2) * 0.85, 0.125 / Math.Sqrt(2) * 1.15);
        }
    }
}

/// <summary>Runs only where Stage Tour is installed, since the .opus decoder uses the game's opus.dll.</summary>
public sealed class GameOpusFactAttribute : FactAttribute
{
    public GameOpusFactAttribute()
    {
        if (GameOpus.Path is null) Skip = "Stage Tour's opus.dll was not found (set STAGETOUR_GAME to the game folder)";
    }
}

internal static class GameOpus
{
    public static readonly string? Path = Find();

    static GameOpus()
    {
        if (Path is null) return;
        NativeLibrary.SetDllImportResolver(typeof(OggOpusReader).Assembly, (name, _, _) =>
            name == Opus.Dll && NativeLibrary.TryLoad(Path, out var handle) ? handle : IntPtr.Zero);
    }

    private static string? Find()
    {
        var game = Environment.GetEnvironmentVariable("STAGETOUR_GAME") ?? Installer.GameFolder.FindInSteam();
        if (game is null) return null;
        var dll = System.IO.Path.Combine(game, "StageTour_Data", "Plugins", "x86_64", "opus.dll");
        return File.Exists(dll) ? dll : null;
    }
}
