using System;
using System.Collections.Generic;

namespace StageTourCustomSongs.Charts;

/// <summary>
/// Tick ranges (a marker note held from start to end) indexed so "is this tick inside one?" is a binary search
/// rather than a scan of every note in the track.
/// </summary>
public sealed class SpanIndex
{
    private readonly long[] _starts;
    private readonly long[] _maxEnds;

    public SpanIndex(IEnumerable<(long Start, long End)> spans)
    {
        var list = new List<(long Start, long End)>(spans);
        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        _starts = new long[list.Count];
        _maxEnds = new long[list.Count];
        long maxEnd = long.MinValue;
        for (var i = 0; i < list.Count; i++)
        {
            _starts[i] = list[i].Start;
            maxEnd = Math.Max(maxEnd, list[i].End);
            _maxEnds[i] = maxEnd;
        }
    }

    public bool IsEmpty => _starts.Length == 0;

    /// <summary>True when <paramref name="tick"/> is at or after a span's start and before its end.</summary>
    public bool Contains(long tick)
    {
        // The last span starting at or before the tick; any span covering the tick starts at or before it, and
        // the running maximum of ends tells whether one of them still reaches past it.
        var i = Array.BinarySearch(_starts, tick);
        if (i < 0) i = ~i - 1;
        else
        {
            while (i + 1 < _starts.Length && _starts[i + 1] == tick) i++;
        }

        return i >= 0 && _maxEnds[i] > tick;
    }
}
