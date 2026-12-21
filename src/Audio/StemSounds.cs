using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using StageTourCustomSongs.Audio.Decoding;

namespace StageTourCustomSongs.Audio;

/// <summary>
/// The FMOD sounds for one playthrough of a custom song, one per stem. A stem with one file streams it; a stem
/// with several (drums_1 to drums_4, vocals_1 and vocals_2) is mixed: into one sample first when FMOD decodes all
/// its files, or as it plays when some are .opus or .m4a, which the mod decodes itself (<see cref="ReaderStreams"/>).
/// The song event asks for a stem again each time it restarts its instruments (seeking, the count-in), and hands
/// the old sound back: every request gets a sound, a fresh stream or the shared sample, as the game's own songs do.
/// </summary>
internal sealed unsafe class StemSounds : IDisposable
{
    private readonly object _gate = new();
    private readonly IntPtr _core;
    private readonly Dictionary<Stem, string> _files = new();
    private readonly Dictionary<Stem, IntPtr> _spare = new();
    private readonly Dictionary<Stem, IntPtr> _samples = new();
    private readonly Dictionary<Stem, Func<PcmReader>> _readers = new();
    private readonly List<(IntPtr Sound, IntPtr Data, uint Bytes)> _mixSources = new();
    private readonly HashSet<IntPtr> _streams = new();
    private readonly Dictionary<Stem, int> _requests = new();
    private bool _disposed;

    private StemSounds(IntPtr core) => _core = core;

    /// <summary>Opens or mixes every stem not excluded. Throws OperationCanceledException as soon as <paramref name="cancelled"/> says so.</summary>
    public static StemSounds Prepare(IntPtr core, Dictionary<Stem, List<string>> files, uint excludedMask, Action<string> log, Func<bool> cancelled)
    {
        var set = new StemSounds(core);
        foreach (var (stem, paths) in files)
        {
            if (cancelled())
            {
                set.Dispose();
                throw new OperationCanceledException();
            }

            if ((excludedMask & (1u << (int)stem)) != 0) continue;
            try
            {
                if (paths.Any(PcmReader.Decodes))
                {
                    set._readers[stem] = set.ReaderFactory(paths, log);
                    set._spare[stem] = set.OpenReader(stem);
                }
                else if (paths.Count == 1)
                {
                    // Opened now so a bad file shows up here; later requests open their own stream.
                    set._spare[stem] = Fmod.OpenStream(core, paths[0]);
                    set._files[stem] = paths[0];
                }
                else
                {
                    set._samples[stem] = Mix(core, paths, log);
                }
            }
            catch (Exception e)
            {
                log($"{stem}: {e.Message}");
            }
        }

        return set;
    }

    /// <summary>A sound for the stem, or zero when the song has none. How many times the stem was asked for is returned too.</summary>
    public IntPtr Take(Stem stem, out int requests)
    {
        lock (_gate)
        {
            _requests[stem] = requests = _requests.GetValueOrDefault(stem) + 1;
            if (_disposed) return IntPtr.Zero;
            if (_samples.TryGetValue(stem, out var sample)) return sample;
            if (!_spare.Remove(stem, out var stream))
            {
                if (_readers.ContainsKey(stem)) stream = OpenReader(stem);
                else if (_files.TryGetValue(stem, out var path)) stream = Fmod.OpenStream(_core, path);
                else return IntPtr.Zero;
            }

            _streams.Add(stream);
            return stream;
        }
    }

    /// <summary>A sound the event has finished with: streams are released, the shared samples are kept.</summary>
    public void Return(IntPtr sound)
    {
        lock (_gate)
        {
            if (_streams.Remove(sound)) ReaderStreams.Release(sound);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var sound in _spare.Values) ReaderStreams.Release(sound);
            foreach (var sound in _streams) ReaderStreams.Release(sound);
            foreach (var sound in _samples.Values) Fmod.FMOD_Sound_Release(sound);
            // After the streams: their mix readers read these samples.
            foreach (var (sound, data, bytes) in _mixSources)
            {
                Fmod.FMOD_Sound_Unlock(sound, data, IntPtr.Zero, bytes, 0);
                Fmod.FMOD_Sound_Release(sound);
            }

            _spare.Clear();
            _streams.Clear();
            _samples.Clear();
            _mixSources.Clear();
        }
    }

    private IntPtr OpenReader(Stem stem) => ReaderStreams.Open(_core, _readers[stem](), stem.ToString());

    /// <summary>
    /// Makes a new reader for the stem on each call. Files FMOD can decode are decoded once, here, and shared;
    /// files at another sample rate than the first are left out of a mix, as in <see cref="Mix"/>.
    /// </summary>
    private Func<PcmReader> ReaderFactory(List<string> paths, Action<string> log)
    {
        if (paths.Count == 1) return () => PcmReader.Open(paths[0]);

        var sources = new List<Func<PcmReader>>();
        int? rate = null;
        foreach (var path in paths)
        {
            Func<PcmReader> open;
            int fileRate;
            if (PcmReader.Decodes(path))
            {
                using var probe = PcmReader.Open(path);
                fileRate = probe.SampleRate;
                open = () => PcmReader.Open(path);
            }
            else
            {
                var sound = Fmod.Decode(_core, path);
                Fmod.FMOD_Sound_GetFormat(sound, out _, out var format, out var channels, out _);
                Fmod.FMOD_Sound_GetDefaults(sound, out var frequency, out _);
                Fmod.FMOD_Sound_GetLength(sound, out var bytes, Fmod.TimePcmBytes);
                if (Fmod.FMOD_Sound_Lock(sound, 0, bytes, out var data, out _, out var locked, out _) != Fmod.OK)
                {
                    Fmod.FMOD_Sound_Release(sound);
                    log($"skipped {Path.GetFileName(path)}: its decoded audio could not be read");
                    continue;
                }

                _mixSources.Add((sound, data, locked));
                fileRate = (int)frequency;
                open = () => new FmodSampleReader((byte*)data, locked, format, channels, fileRate);
                open().Dispose(); // checks the format now rather than during playback
            }

            rate ??= fileRate;
            if (fileRate != rate)
            {
                log($"skipped {Path.GetFileName(path)} at {fileRate} Hz in a {rate} Hz mix");
                continue;
            }

            sources.Add(open);
        }

        if (sources.Count == 0) throw new InvalidOperationException("none of its files could be decoded");
        return () => new MixReader(sources.Select(open => open()).ToArray());
    }

    private static IntPtr Mix(IntPtr core, List<string> paths, Action<string> log)
    {
        var sources = new List<(IntPtr Sound, int Format, int Channels, int Rate, uint Bytes)>();
        try
        {
            foreach (var path in paths)
            {
                var sound = Fmod.Decode(core, path);
                Fmod.FMOD_Sound_GetFormat(sound, out _, out var format, out var channels, out _);
                Fmod.FMOD_Sound_GetDefaults(sound, out var rate, out _);
                Fmod.FMOD_Sound_GetLength(sound, out var bytes, Fmod.TimePcmBytes);
                if (Fmod.BytesPerSample(format) == 0 || channels < 1 || channels > 2)
                {
                    log($"skipped {Path.GetFileName(path)}: unsupported decoded format {format} with {channels} channels");
                    Fmod.FMOD_Sound_Release(sound);
                    continue;
                }

                sources.Add((sound, format, channels, (int)rate, bytes));
            }

            if (sources.Count == 0) throw new InvalidOperationException("none of its files could be decoded");
            var outRate = sources[0].Rate;
            long frames = 0;
            foreach (var s in sources)
            {
                if (s.Rate == outRate) frames = Math.Max(frames, s.Bytes / (s.Channels * Fmod.BytesPerSample(s.Format)));
            }

            var mix = new int[frames * 2];
            foreach (var s in sources)
            {
                if (s.Rate != outRate)
                {
                    log($"skipped a file at {s.Rate} Hz in a {outRate} Hz mix");
                    continue;
                }

                Fmod.Check(Fmod.FMOD_Sound_Lock(s.Sound, 0, s.Bytes, out var p1, out var p2, out var l1, out var l2), "read decoded audio");
                try
                {
                    var count = (long)l1 / Fmod.BytesPerSample(s.Format);
                    for (long i = 0; i < count; i++)
                    {
                        var v = (int)(Math.Clamp(Fmod.SampleAt((byte*)p1, s.Format, i), -1f, 1f) * 32767f);
                        if (s.Channels == 2) mix[i] += v;
                        else { mix[2 * i] += v; mix[2 * i + 1] += v; }
                    }
                }
                finally
                {
                    Fmod.FMOD_Sound_Unlock(s.Sound, p1, p2, l1, l2);
                }
            }

            var outBytes = (uint)(mix.Length * 2);
            var result = Fmod.CreatePcm16(core, 2, outRate, outBytes);
            Fmod.Check(Fmod.FMOD_Sound_Lock(result, 0, outBytes, out var o1, out var o2, out var ol1, out var ol2), "write the mix");
            var dst = (short*)o1;
            var n = Math.Min(mix.Length, (long)ol1 / 2);
            for (long i = 0; i < n; i++) dst[i] = (short)Math.Clamp(mix[i], short.MinValue, short.MaxValue);
            Fmod.FMOD_Sound_Unlock(result, o1, o2, ol1, ol2);
            return result;
        }
        finally
        {
            foreach (var s in sources) Fmod.FMOD_Sound_Release(s.Sound);
        }
    }
}
