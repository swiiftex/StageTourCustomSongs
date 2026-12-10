using System.Collections.Generic;

namespace StageTourCustomSongs.Charts;

/// <summary>Turns chart ticks into microseconds from the song's tempo changes.</summary>
public sealed class TempoMap
{
    private readonly int _resolution;
    private readonly List<TempoChange> _tempos;
    private readonly long[] _startMicros;

    public TempoMap(int resolution, List<TempoChange> tempos)
    {
        _resolution = resolution;
        _tempos = tempos;
        _startMicros = new long[tempos.Count];
        for (var i = 1; i < tempos.Count; i++)
        {
            var prev = tempos[i - 1];
            _startMicros[i] = _startMicros[i - 1] + Span(tempos[i].Tick - prev.Tick, prev.MicrosPerQuarter);
        }
    }

    public long ToMicros(long tick)
    {
        var i = IndexAt(tick);
        var t = _tempos[i];
        return _startMicros[i] + Span(tick - t.Tick, t.MicrosPerQuarter);
    }

    public long StartMicros(int tempoIndex) => _startMicros[tempoIndex];

    private long Span(long ticks, long microsPerQuarter) => (long)((decimal)ticks * microsPerQuarter / _resolution);

    private int IndexAt(long tick)
    {
        int lo = 0, hi = _tempos.Count - 1, found = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_tempos[mid].Tick <= tick) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }

        return found;
    }
}
