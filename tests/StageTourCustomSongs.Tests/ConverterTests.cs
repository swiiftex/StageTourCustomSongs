using System;
using System.IO;
using System.Linq;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Compiled;
using Xunit;

namespace StageTourCustomSongs.Tests;

public class ConverterTests
{
    private static readonly string SadButTrue = Path.Combine(SkippableTestSongAttribute.Library ?? "", @"Guitar Hero - Metallica\Guitar Hero - Metallica\Metallica - Sad But True");

    private static string Hex(byte[] b) => Convert.ToHexString(b);

    [Theory]
    [InlineData(0, "00")]
    [InlineData(127, "7F")]
    [InlineData(500000, "A0C21E")]
    [InlineData(1000000, "C0843D")]
    [InlineData(-1, "FFFFFFFF0F")]
    public void SevenBitIntsMatchDotNet(long value, string hex)
    {
        var w = new CompiledWriter();
        w.Var(value);
        Assert.Equal(hex, Hex(w.ToArray()));
    }

    /// <summary>The layout spec's worked example: 120 BPM 4/4 at 192, five beatlines, an "intro" section.</summary>
    [Fact]
    public void ReproducesTheLayoutSpecExample()
    {
        var chart = new SongChart { Resolution = 192 };
        chart.Tempos.Add(new TempoChange(0, 500000));
        chart.TimeSigs.Add(new TimeSigChange(0, 4, 2));
        for (var i = 0; i <= 4; i++) chart.Beats.Add(new BeatLine(i * 192, i % 4 == 0 ? BeatKind.Measure : BeatKind.Strong));
        chart.Sections.Add(new TextEvent(0, "intro"));
        chart.Finish();

        var bytes = ChartCompiler.Compile(chart, endMicros: 4_000_000);

        // Up to the end of the sections track the bytes must be the spec's, byte for byte.
        const string expectedStart =
            "53546374ED6A8E01C0000000" + "00093D0000000000" +
            "5354746B" + "10000000" + "01000000" + "00" + "20A10700" + "01000000" + "00" + "0402" +
            "5354746B" + "16000000" + "05000000" + "0000" + "A0C21E01A0C21E01A0C21E01" + "A0C21E00" +
            "5354746B" + "0B000000" + "01000000" + "00" + "05696E74726F";
        Assert.StartsWith(expectedStart, Hex(bytes));

        var decoded = SpecDecoder.ReadChart(bytes);
        Assert.Equal(new[] { (0L, "intro") }, decoded.Sections);
        Assert.Equal(0, decoded.TrackLengths[4]);
        Assert.Contains(decoded.Lighting, l => l.Names.SequenceEqual(new[] { "neutral" }));
    }

    /// <summary>The guitar spec's example track: star power, a green strum, a red+yellow hopo, an open sustain.</summary>
    [Fact]
    public void ReproducesTheGuitarSpecExample()
    {
        var chart = new SongChart { Resolution = 480 };
        chart.Tempos.Add(new TempoChange(0, 500000));
        var track = new GuitarTrack();
        track.StarPower.Add(new Phrase(960, 2400));
        var expert = track.Difficulties[3];
        expert.Add(new GuitarChord { Tick = 960, LaneMask = 0x02, Style = NoteStyle.Strum });
        expert.Add(new GuitarChord { Tick = 1440, LaneMask = 0x0C, Style = NoteStyle.Hopo });
        var open = new GuitarChord { Tick = 1920, LaneMask = 0x01, Style = NoteStyle.Strum };
        open.Sustains[0] = 480;
        expert.Add(open);
        chart.Guitar[GuitarPart.Lead] = track;
        chart.Finish();

        var bytes = ChartCompiler.Compile(chart);
        // The spec's example has no active instrument events; the compiler always names the part's stem (Guitar).
        const string expectedTrack = "5354746B41000000" +
            "01000000C0843DE0C65B" + "00000000" + "00000000" + "00000000" + "00000000" + "010000000001" +
            "00000000" + "00000000" + "00000000" + "03000000C0843D0200A0C21E4C00A0C21E01A0C21E";
        Assert.Contains(expectedTrack, Hex(bytes));
    }

    [Fact]
    public void ChordsWithMixedSustainsBecomeOneNote()
    {
        var chart = new SongChart { Resolution = 480 };
        chart.Tempos.Add(new TempoChange(0, 500000));
        var track = new GuitarTrack();
        var chord = new GuitarChord { Tick = 0, LaneMask = 0x06 };
        chord.Sustains[1] = 480;
        chord.Sustains[2] = 960;
        track.Difficulties[3].Add(chord);
        chart.Guitar[GuitarPart.Lead] = track;
        chart.Finish();

        var note = Assert.Single(SpecDecoder.ReadChart(ChartCompiler.Compile(chart)).Lead!.Difficulties[3]);
        Assert.Equal(0x06, note.Lanes);
        Assert.Equal(2, note.LaneCount);
        Assert.Equal(new[] { 500000L, 1000000L }, note.SustainEnds);
    }

    [Fact]
    public void NaturalHopos()
    {
        var chords = new[] { (0L, 2), (60L, 4), (120L, 4), (180L, 2 | 4), (240L, 8), (480L, 16) }
            .Select(c => new GuitarChord { Tick = c.Item1, LaneMask = (byte)c.Item2 }).ToList();
        chords[5].Force = ForceKind.Flip;
        GuitarStyles.Apply(chords, 65);
        Assert.Equal(new[] { NoteStyle.Strum, NoteStyle.Hopo, NoteStyle.Strum, NoteStyle.Strum, NoteStyle.Hopo, NoteStyle.Hopo },
            chords.Select(c => c.Style));
    }

    [Theory]
    [InlineData("[lighting (chorus)]", "chorus")]
    [InlineData("lighting ()", "default")]
    [InlineData("[lighting (blackout_spotlight)]", "blackout_spot")]
    [InlineData("[lighting (strobe_fast)]", "strobe_fast")]
    [InlineData("[next]", "keyframe_next")]
    [InlineData("[FogOn]", "fog_on")]
    [InlineData("[bonusfx]", "bonusfx")]
    [InlineData("[verse]", "verse")]
    public void LightingNames(string text, string expected)
    {
        Assert.True(LightingEvents.TryNormalise(text, out var cue));
        Assert.Equal(expected, cue);
    }

    [Theory]
    [InlineData("[section chorus 1]")]
    [InlineData("[crowd_realtime]")]
    [InlineData("[lighting (made_up)]")]
    public void NotLighting(string text) => Assert.False(LightingEvents.TryNormalise(text, out _));

    [Fact]
    public void LightingGoesToTheVenueAndToYalcy()
    {
        var chart = new SongChart { Resolution = 480 };
        chart.Lighting.Add(new TextEvent(0, "verse"));
        chart.Lighting.Add(new TextEvent(480, "strobe_fast"));
        chart.Lighting.Add(new TextEvent(960, "blackout_fast"));
        chart.Lighting.Add(new TextEvent(1440, "keyframe_next"));
        chart.Finish();

        var decoded = SpecDecoder.ReadChart(ChartCompiler.Compile(chart));
        Assert.Equal(new[] { "pop_verse", "off" }, decoded.Lighting.Select(l => l.Names.Single()));
        Assert.Equal(new[] { "yalcy:verse", "yalcy:strobe_fast", "yalcy:blackout_fast", "yalcy:keyframe_next" },
            decoded.Triggers.Select(l => l.Names.Single()));
        Assert.Equal(1_500_000, decoded.Triggers[3].Time);
    }

    [Fact]
    public void SongFileWrapsTheChart()
    {
        var chart = new SongChart();
        chart.Finish();
        var compiled = ChartCompiler.Compile(chart);
        var file = ChartCompiler.SongFile(compiled, new byte[] { 1, 2, 3 });
        var sections = SpecDecoder.SongFileSections(file);
        Assert.Equal((56L, 3L), sections[0]);
        Assert.Equal((59L, (long)compiled.Length), sections[1]);
        Assert.True(sections[2].Pos < 0 || sections[2].Len < 1);
        SpecDecoder.ReadChart(file, (int)sections[1].Pos, (int)sections[1].Len);
    }

    [SkippableTestSong]
    public void ChartAndMidiOfTheSameSongAgree()
    {
        var ini = SongIni.Read(Path.Combine(SadButTrue, "song.ini"));
        var fromChart = ChartFileReader.Read(Path.Combine(SadButTrue, "notes.chart"), ini);
        var fromMidi = MidiChartReader.Read(Path.Combine(SadButTrue, "notes.mid"), ini);

        foreach (var part in new[] { GuitarPart.Lead, GuitarPart.Bass })
        {
            for (var diff = 0; diff < 4; diff++)
            {
                var a = fromChart.Guitar[part].Difficulties[diff];
                var b = fromMidi.Guitar[part].Difficulties[diff];
                if (part == GuitarPart.Bass && diff == 3)
                {
                    // The two files were charted differently here: the .chart adds 151 gallop notes the .mid lacks.
                    Assert.Equal((1023, 872), (a.Count, b.Count));
                    continue;
                }

                Assert.Equal(a.Count, b.Count);
                // Compare in seconds, since the two files use different resolutions.
                var ta = new TempoMap(fromChart.Resolution, fromChart.Tempos);
                var tb = new TempoMap(fromMidi.Resolution, fromMidi.Tempos);
                var diffs = new long[a.Count];
                var opens = 0;
                for (var i = 0; i < a.Count; i++)
                {
                    // The .mid marks bass open notes (Phase Shift sysex) that this .chart writes as green.
                    if (a[i].LaneMask == 0x02 && b[i].LaneMask == 0x01) opens++;
                    else Assert.Equal(a[i].LaneMask, b[i].LaneMask);
                    diffs[i] = ta.ToMicros(a[i].Tick) - tb.ToMicros(b[i].Tick);
                }

                // The two files round tempos differently, so allow a few milliseconds but no drift.
                Console.WriteLine($"{part} {diff}: {a.Count} notes, {opens} opens only in the .mid, gap first {diffs.FirstOrDefault()} us, last {diffs.LastOrDefault()} us, worst {diffs.Select(Math.Abs).DefaultIfEmpty().Max()} us");
                Assert.All(diffs, d => Assert.InRange(d, -5000, 5000));
                if (part == GuitarPart.Bass && diff >= 2) Assert.True(opens > 0);
            }
        }

        foreach (var chart in new[] { fromChart, fromMidi })
        {
            var decoded = SpecDecoder.ReadChart(ChartCompiler.Compile(chart));
            Assert.Equal(chart.Guitar[GuitarPart.Lead].Difficulties[3].Count, decoded.Lead!.Difficulties[3].Count);
            Assert.NotEmpty(decoded.Beats);
        }

        // This .chart is a bare conversion with no star power or sections; the .mid has both.
        var midi = SpecDecoder.ReadChart(ChartCompiler.Compile(fromMidi));
        Assert.NotEmpty(midi.Lead!.Phrases[0]);
        Assert.Equal(new[] { (0L, ChartCompiler.StemGuitar) }, midi.Lead.Stems);
        Assert.Equal(new[] { (0L, ChartCompiler.StemBass) }, midi.Rhythm!.Stems);
        Assert.NotEmpty(midi.Sections);
        Console.WriteLine($"mid: {midi.Lead.Phrases[0].Count} star power, {midi.Lead.Phrases[1].Count} solos, {midi.Sections.Count} sections, {midi.Beats.Count} beats, {midi.Lighting.Count} palettes");
    }
}

/// <summary>A test that needs a local song library, named by STAGETOUR_TEST_SONGS; skipped where it is not set.</summary>
public sealed class SkippableTestSongAttribute : FactAttribute
{
    public static readonly string? Library = Environment.GetEnvironmentVariable("STAGETOUR_TEST_SONGS");

    public SkippableTestSongAttribute()
    {
        if (Library is null || !Directory.Exists(Library)) Skip = "set STAGETOUR_TEST_SONGS to a song library to run this test";
    }
}
