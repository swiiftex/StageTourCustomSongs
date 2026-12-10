using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StageTourCustomSongs.Charts;
using StageTourCustomSongs.Compiled;
using Xunit;
using Xunit.Abstractions;

namespace StageTourCustomSongs.Tests;

/// <summary>Converts every song in the library. Slow, so it only runs with STAGETOUR_SWEEP set to the library folder.</summary>
public class LibrarySweep
{
    private readonly ITestOutputHelper _out;

    public LibrarySweep(ITestOutputHelper output) => _out = output;

    [Fact]
    public void EverySongConverts()
    {
        var root = Environment.GetEnvironmentVariable("STAGETOUR_SWEEP");
        if (string.IsNullOrEmpty(root)) return;

        var failures = new List<string>();
        var lit = new List<(string Dir, int Cues, int Strobes, int Keyframes)>();
        int songs = 0, withGuitar = 0, withDrums = 0, fiveLane = 0, proMarked = 0;
        foreach (var ini in Directory.EnumerateFiles(root, "song.ini", SearchOption.AllDirectories))
        {
            var dir = Path.GetDirectoryName(ini)!;
            var mid = Path.Combine(dir, "notes.mid");
            var chartFile = Path.Combine(dir, "notes.chart");
            if (!File.Exists(mid) && !File.Exists(chartFile)) continue;
            songs++;
            try
            {
                var meta = SongIni.Read(ini);
                var chart = File.Exists(mid) ? MidiChartReader.Read(mid, meta) : ChartFileReader.Read(chartFile, meta);
                var decoded = SpecDecoder.ReadChart(ChartCompiler.Compile(chart, meta.DelayMs * 1000));
                if (chart.Guitar.ContainsKey(GuitarPart.Lead)) withGuitar++;
                if (decoded.Lead is not null && decoded.Lead.Difficulties[3].Count != chart.Guitar[GuitarPart.Lead].Difficulties[3].Count)
                    throw new Exception("expert note count changed in the compiled chart");
                if (chart.Drums is { } drums)
                {
                    withDrums++;
                    if (drums.FromFiveLane) fiveLane++;
                    if (drums.Difficulties.Any(d => d.Any(c => c.Cymbals != DrumPad.None))) proMarked++;
                    if (decoded.Drums is null) throw new Exception("the drum part is missing from the compiled chart");
                    var expert = decoded.Drums.Difficulties[3];
                    if (expert.Count != drums.Difficulties[3].Count) throw new Exception($"expert drum notes {drums.Difficulties[3].Count} became {expert.Count}");
                    if (expert.Any(n => (n.Lanes & 0x1C & (n.Lanes >> 3)) != 0)) throw new Exception("a tom and cymbal of one colour in one note");
                }
                var cues = chart.Lighting.Count(l => LightingEvents.Cues.Contains(l.Text));
                if (cues > 0)
                    lit.Add((dir, cues, chart.Lighting.Count(l => l.Text.StartsWith("strobe")), chart.Lighting.Count(l => l.Text.StartsWith("keyframe"))));
            }
            catch (Exception e)
            {
                failures.Add($"{dir}: {e.GetType().Name}: {e.Message}");
            }
        }

        _out.WriteLine($"{songs} songs, {withGuitar} with lead guitar, {withDrums} with drums ({fiveLane} five-lane, {proMarked} with cymbals), {lit.Count} with lighting cues, {failures.Count} failed");
        foreach (var f in failures.Take(40)) _out.WriteLine("FAIL " + f);
        foreach (var l in lit.OrderByDescending(l => l.Strobes + l.Keyframes).Take(8)) _out.WriteLine($"LIT {l.Cues} cues, {l.Strobes} strobes, {l.Keyframes} keyframes: {l.Dir}");
        Assert.True(failures.Count <= songs / 200, $"{failures.Count} of {songs} songs failed");
    }
}
