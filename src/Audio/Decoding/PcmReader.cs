using System;
using System.IO;

namespace StageTourCustomSongs.Audio.Decoding;

/// <summary>
/// Decoded audio as interleaved stereo float frames, for files the game's FMOD cannot open itself.
/// Not thread safe: one reader is used by one stream at a time.
/// </summary>
public abstract class PcmReader : IDisposable
{
    public const int Channels = 2;

    public abstract int SampleRate { get; }

    /// <summary>The length in frames (one frame is a left and a right sample).</summary>
    public abstract long Frames { get; }

    /// <summary>Fills <paramref name="stereo"/> with the next frames; returns how many frames were written, 0 at the end.</summary>
    public abstract int Read(Span<float> stereo);

    /// <summary>Moves to <paramref name="frame"/>; the next Read starts there.</summary>
    public abstract void Seek(long frame);

    public virtual void Dispose()
    {
    }

    /// <summary>Formats the mod decodes itself, rather than FMOD.</summary>
    public static bool Decodes(string path) => Path.GetExtension(path).ToLowerInvariant() is ".opus" or ".m4a";

    /// <summary>Opens a reader for an .opus or .m4a file.</summary>
    public static PcmReader Open(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".opus" => new OggOpusReader(path),
        ".m4a" => new MediaFoundationReader(path),
        _ => throw new NotSupportedException($"{Path.GetFileName(path)} is not a format the mod decodes"),
    };

    /// <summary>Writes one decoded frame of any channel count as stereo.</summary>
    protected static void ToStereo(ReadOnlySpan<float> frame, Span<float> stereo)
    {
        switch (frame.Length)
        {
            case 1:
                stereo[0] = stereo[1] = frame[0];
                break;
            case 2:
                stereo[0] = frame[0];
                stereo[1] = frame[1];
                break;
            default:
                // Surround: an even downmix, so no channel is lost.
                var sum = 0f;
                foreach (var s in frame) sum += s;
                stereo[0] = stereo[1] = sum / frame.Length * 1.4142135f;
                break;
        }
    }
}

/// <summary>Several readers at the same sample rate played together (drums_1 to drums_4, vocals_1 and vocals_2).</summary>
public sealed class MixReader : PcmReader
{
    private readonly PcmReader[] _sources;
    private float[] _buffer = Array.Empty<float>();

    public MixReader(PcmReader[] sources)
    {
        if (sources.Length == 0) throw new ArgumentException("nothing to mix", nameof(sources));
        _sources = sources;
    }

    public override int SampleRate => _sources[0].SampleRate;

    public override long Frames
    {
        get
        {
            long frames = 0;
            foreach (var s in _sources) frames = Math.Max(frames, s.Frames);
            return frames;
        }
    }

    public override int Read(Span<float> stereo)
    {
        if (_buffer.Length < stereo.Length) _buffer = new float[stereo.Length];
        stereo.Clear();
        var most = 0;
        foreach (var source in _sources)
        {
            var part = _buffer.AsSpan(0, stereo.Length);
            var got = 0;
            while (got < stereo.Length / Channels)
            {
                var n = source.Read(part[(got * Channels)..]);
                if (n == 0) break;
                got += n;
            }

            for (var i = 0; i < got * Channels; i++) stereo[i] += part[i];
            most = Math.Max(most, got);
        }

        return most;
    }

    public override void Seek(long frame)
    {
        foreach (var s in _sources) s.Seek(frame);
    }

    public override void Dispose()
    {
        foreach (var s in _sources) s.Dispose();
    }
}
