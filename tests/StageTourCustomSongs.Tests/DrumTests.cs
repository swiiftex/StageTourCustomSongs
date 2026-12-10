using System;
using System.Collections.Generic;
using System.Linq;
using StageTourCustomSongs.Charts;
using Xunit;

namespace StageTourCustomSongs.Tests;

public class DrumTests
{
    private static MidiFile Midi(params (long Tick, int Note, int Velocity)[] notes) => Midi(null, notes);

    private static MidiFile Midi(string? text, params (long Tick, int Note, int Velocity)[] notes)
    {
        var midi = new MidiFile();
        var tempo = new MidiTrack();
        tempo.Events.Add(new MidiEvent(0, MidiEventKind.Tempo, Value: 500_000));
        midi.Tracks.Add(tempo);
        var drums = new MidiTrack { Name = "PART DRUMS" };
        if (text is not null) drums.Events.Add(new MidiEvent(0, MidiEventKind.Text, Text: text));
        foreach (var (tick, note, velocity) in notes.OrderBy(n => n.Tick))
        {
            drums.Events.Add(new MidiEvent(tick, MidiEventKind.NoteOn, note, velocity));
            drums.Events.Add(new MidiEvent(tick + 60, MidiEventKind.NoteOff, note));
        }

        midi.Tracks.Add(drums);
        return midi;
    }

    private static List<DrumChord> Expert(SongChart chart) => chart.Drums!.Difficulties[3];

    [Fact]
    public void ProMidiDrumsAreCymbalsUnlessATomMarkerCoversThem()
    {
        // Expert: 96 kick, 97 red, 98 yellow, 99 blue, 100 green; 110 yellow tom marker.
        var chart = MidiChartReader.Convert(Midi((0, 96, 100), (0, 98, 100), (480, 98, 100), (480, 110, 100), (960, 100, 100), (960, 99, 100)), SongIni.Parse("[song]\npro_drums = True"));
        var notes = Expert(chart);

        Assert.Equal(3, notes.Count);
        Assert.Equal(DrumPad.Kick | DrumPad.Yellow, notes[0].Pads);
        Assert.Equal(DrumPad.Yellow, notes[0].Cymbals);
        Assert.Equal(DrumPad.Yellow, notes[1].Pads);
        Assert.Equal(DrumPad.None, notes[1].Cymbals);
        Assert.Equal(DrumPad.Blue | DrumPad.Green, notes[2].Cymbals);
        Assert.False(chart.Drums!.FromFiveLane);
    }

    [Fact]
    public void FourLaneMidiWithoutProMarkingIsAllToms()
    {
        var chart = MidiChartReader.Convert(Midi((0, 98, 100), (0, 100, 100)), SongIni.Parse("[song]"));
        Assert.Equal(DrumPad.Yellow | DrumPad.Green, Expert(chart)[0].Pads);
        Assert.Equal(DrumPad.None, Expert(chart)[0].Cymbals);
    }

    [Fact]
    public void FiveLaneMidiIsConvertedToProDrums()
    {
        // Five-lane expert: 97 red, 98 yellow, 99 blue, 100 orange, 101 green.
        var chart = MidiChartReader.Convert(Midi((0, 97, 100), (0, 98, 100), (480, 100, 100), (960, 101, 100), (1440, 99, 100)), SongIni.Parse("[song]"));
        var notes = Expert(chart);

        Assert.True(chart.Drums!.FromFiveLane);
        Assert.Equal(DrumPad.Red | DrumPad.Yellow, notes[0].Pads);
        Assert.Equal(DrumPad.Yellow, notes[0].Cymbals);
        Assert.Equal(DrumPad.Green, notes[1].Pads);           // orange
        Assert.Equal(DrumPad.Green, notes[1].Cymbals);         // is a cymbal
        Assert.Equal(DrumPad.Green, notes[2].Pads);           // green
        Assert.Equal(DrumPad.None, notes[2].Cymbals);          // is a tom
        Assert.Equal(DrumPad.Blue, notes[3].Pads);
        Assert.Equal(DrumPad.None, notes[3].Cymbals);
    }

    [Theory]
    [InlineData(false, false, DrumPad.Green, DrumPad.Blue | DrumPad.Green)]           // green tom moves to blue
    [InlineData(true, false, DrumPad.Yellow, DrumPad.Yellow | DrumPad.Blue | DrumPad.Green)] // blue taken: orange to yellow cymbal
    [InlineData(true, true, DrumPad.Yellow | DrumPad.Green, DrumPad.Yellow | DrumPad.Blue | DrumPad.Green)] // both taken: green tom dropped
    public void OrangeAndGreenTogetherKeepBothWhereTheyCan(bool blue, bool yellow, DrumPad cymbals, DrumPad pads)
    {
        var hit = new RawDrumHit { Tick = 0 };
        hit.Lanes[3] = hit.Lanes[4] = true;
        hit.Lanes[2] = blue;
        hit.Lanes[1] = yellow;
        var chord = DrumConverter.FromFiveLane(hit);
        Assert.Equal(pads, chord.Pads);
        Assert.Equal(cymbals, chord.Cymbals);
    }

    [Fact]
    public void ExpertPlusKickDynamicsAndFlamsAreRead()
    {
        var chart = MidiChartReader.Convert(Midi("[ENABLE_CHART_DYNAMICS]", (0, 95, 100), (480, 97, 127), (960, 97, 1), (1440, 97, 100), (1440, 109, 100)), SongIni.Parse("[song]"));
        var notes = Expert(chart);
        Assert.Equal(DrumPad.DoubleKick, notes[0].Pads);
        Assert.Equal(DrumPad.Red, notes[1].Accents);
        Assert.Equal(DrumPad.Red, notes[2].Ghosts);
        Assert.True(notes[3].Flam);
        Assert.Equal(DrumPad.None, notes[3].Accents | notes[3].Ghosts);
    }

    [Fact]
    public void VelocityMeansNothingWithoutChartDynamics()
    {
        var chart = MidiChartReader.Convert(Midi((0, 97, 127), (480, 97, 1)), SongIni.Parse("[song]"));
        Assert.All(Expert(chart), n => Assert.Equal(DrumPad.None, n.Accents | n.Ghosts));
    }

    [Fact]
    public void LowerDifficultiesAndPhrasesAreRead()
    {
        // Easy kick 60 and red 61; star power 116, fill 120, roll 126, trill 127, solo 103.
        var chart = MidiChartReader.Convert(Midi((0, 60, 100), (0, 61, 100), (0, 116, 100), (480, 120, 100), (960, 126, 100), (1440, 127, 100), (1920, 103, 100), (0, 96, 100)), SongIni.Parse("[song]"));
        var drums = chart.Drums!;
        Assert.Equal(DrumPad.Kick | DrumPad.Red, drums.Difficulties[0][0].Pads);
        Assert.Single(drums.StarPower);
        Assert.Single(drums.Fills);
        Assert.Single(drums.Rolls);
        Assert.Single(drums.Trills);
        Assert.Single(drums.Solos);
    }

    private const string ChartHead = """
        [Song]
        {
          Resolution = 192
        }
        [SyncTrack]
        {
          0 = B 120000
        }
        """;

    [Fact]
    public void ChartFileProDrumsUseCymbalMarkers()
    {
        var chart = ChartFileReader.Parse(ChartHead + Environment.NewLine + """
            [ExpertDrums]
            {
              0 = N 0 0
              0 = N 2 0
              0 = N 66 0
              192 = N 3 0
              384 = N 32 0
              384 = N 1 0
              384 = N 34 0
              576 = S 2 192
              576 = S 64 96
            }
            """, SongIni.Parse("[song]"));
        var notes = Expert(chart);

        Assert.Equal(DrumPad.Kick | DrumPad.Yellow, notes[0].Pads);
        Assert.Equal(DrumPad.Yellow, notes[0].Cymbals);
        Assert.Equal(DrumPad.None, notes[1].Cymbals);
        Assert.Equal(DrumPad.DoubleKick | DrumPad.Red, notes[2].Pads);
        Assert.Equal(DrumPad.Red, notes[2].Accents);
        Assert.Single(chart.Drums!.StarPower);
        Assert.Single(chart.Drums.Fills);
    }

    [Fact]
    public void ChartFileFiveLaneIsConvertedToProDrums()
    {
        var chart = ChartFileReader.Parse(ChartHead + Environment.NewLine + """
            [ExpertDrums]
            {
              0 = N 4 0
              192 = N 5 0
              384 = N 2 0
            }
            """, SongIni.Parse("[song]"));
        var notes = Expert(chart);

        Assert.True(chart.Drums!.FromFiveLane);
        Assert.Equal((DrumPad.Green, DrumPad.Green), (notes[0].Pads, notes[0].Cymbals)); // orange: green cymbal
        Assert.Equal((DrumPad.Green, DrumPad.None), (notes[1].Pads, notes[1].Cymbals));  // green: green tom
        Assert.Equal((DrumPad.Yellow, DrumPad.Yellow), (notes[2].Pads, notes[2].Cymbals)); // yellow: cymbal
    }

    [Fact]
    public void ADrumOnlyChartHasNoGuitarButHasDrums()
    {
        var chart = ChartFileReader.Parse(ChartHead + "\n[ExpertDrums]\n{\n  0 = N 1 0\n}\n", SongIni.Parse("[song]"));
        Assert.Empty(chart.Guitar);
        Assert.NotNull(chart.Drums);
    }

    // ---- The game's drum track bytes (the decoded format's worked example: 384 ticks a second) ----

    private static long Us(long tick) => tick * 1_000_000 / 384;

    private static Charts.DrumTrack ExampleTrack()
    {
        var track = new Charts.DrumTrack();
        track.Difficulties[3].Add(new DrumChord { Tick = 384, Pads = DrumPad.Kick | DrumPad.Red });
        track.Difficulties[3].Add(new DrumChord { Tick = 576, Pads = DrumPad.Yellow, Cymbals = DrumPad.Yellow });
        track.StarPower.Add(new Phrase(384, 768));
        return track;
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    [Fact]
    public void TheDrumTrackMatchesTheWorkedExample()
    {
        var bytes = Compiled.ChartCompiler.DrumTrack(ExampleTrack(), Us).ToArray();
        var expected = "01000000C0843DC0843D" + string.Concat(Enumerable.Repeat("00000000", 13)) + "02000000C0843D0300A0C21E2000" + "00000000";
        Assert.Equal(80, bytes.Length);
        Assert.Equal(expected, Hex(bytes));
    }

    [Fact]
    public void ExpertPlusKicksAndFlamsGoInTheExpertFlags()
    {
        var track = ExampleTrack();
        track.Difficulties[3][0].Flam = true;
        track.Difficulties[3].Add(new DrumChord { Tick = 768, Pads = DrumPad.DoubleKick });
        var hex = Hex(Compiled.ChartCompiler.DrumTrack(track, Us).ToArray());

        Assert.EndsWith("03000000C0843D0300A0C21E2000A0C21E0100" + "02000000" + "C0843D04" + "C0843D01", hex);

        // Read back the way the game does: the flam lands on the 1.0 s chord, the Expert+ kick on the 2.0 s one.
        var chart = new SongChart { Resolution = 384 };
        chart.Tempos.Add(new TempoChange(0, 1_000_000));
        chart.Drums = track;
        chart.Finish();
        var expert = SpecDecoder.ReadChart(Compiled.ChartCompiler.Compile(chart)).Drums!.Difficulties[3];
        Assert.Equal(new byte[] { 0x04, 0x00, 0x01 }, expert.Select(n => n.Flags).ToArray());
    }

    [Fact]
    public void DynamicsAreAccentsLowAndGhostsHigh()
    {
        var chord = new DrumChord { Pads = DrumPad.Red | DrumPad.Yellow | DrumPad.Green, Cymbals = DrumPad.Green, Accents = DrumPad.Red, Ghosts = DrumPad.Yellow | DrumPad.Green };
        var (lanes, dynamics) = Compiled.ChartCompiler.Encode(chord);
        Assert.Equal(0x02 | 0x04 | 0x80, lanes);
        Assert.Equal(0x01 | 0x20 | 0x80, dynamics);
    }

    [Fact]
    public void ADrumChartCompilesIntoTheDrumSlot()
    {
        var chart = MidiChartReader.Convert(Midi((0, 96, 100), (480, 97, 100)), SongIni.Parse("[song]"));
        var compiled = Compiled.ChartCompiler.Compile(chart);
        var decoded = SpecDecoder.ReadChart(compiled);
        var expert = decoded.Drums!.Difficulties[3];
        Assert.Equal(2, expert.Count);
        Assert.Equal(0x01, expert[0].Lanes);
        Assert.Equal(0x02, expert[1].Lanes);
        Assert.Equal(500_000, expert[1].Time - expert[0].Time);
    }

    [Fact]
    public void BeatLinesThatStopEarlyAreContinuedPastTheLastNote()
    {
        var midi = Midi((0, 96, 100), (480 * 4 * 10, 97, 100)); // last note in measure 11
        var beat = new MidiTrack { Name = "BEAT" };
        for (var i = 0; i < 8; i++) // two measures of 4/4 only
        {
            beat.Events.Add(new MidiEvent(i * 480, MidiEventKind.NoteOn, i % 4 == 0 ? 12 : 13, 100));
            beat.Events.Add(new MidiEvent(i * 480 + 60, MidiEventKind.NoteOff, i % 4 == 0 ? 12 : 13));
        }

        midi.Tracks.Add(beat);
        var chart = MidiChartReader.Convert(midi, SongIni.Parse("[song]"));
        var measures = chart.Beats.Where(b => b.Kind == BeatKind.Measure).Select(b => b.Tick).ToList();

        Assert.True(measures[^1] > 480 * 4 * 10, "a measure line after the last note");
        Assert.Equal(Enumerable.Range(0, measures.Count).Select(i => (long)i * 1920), measures); // evenly continued, no doubles
    }
}
