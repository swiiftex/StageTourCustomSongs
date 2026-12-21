using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using StageTourCustomSongs.Audio.Decoding;

namespace StageTourCustomSongs.Audio;

/// <summary>
/// FMOD streams fed by the mod's own decoders: FMOD asks for float samples on its stream thread and the
/// <see cref="PcmReader"/> behind the stream decodes them. A stream owns its reader; <see cref="Release"/> frees both.
/// </summary>
internal static unsafe class ReaderStreams
{
    private const uint FramesPerRead = 4096;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PcmRead(IntPtr sound, IntPtr data, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PcmSetPosition(IntPtr sound, int subsound, uint position, uint unit);

    // Delegates kept alive for the whole session, so their native entry points stay valid for FMOD.
    private static readonly PcmRead ReadCallback = OnRead;
    private static readonly PcmSetPosition SetPositionCallback = OnSetPosition;
    private static readonly IntPtr ReadPointer = Marshal.GetFunctionPointerForDelegate(ReadCallback);
    private static readonly IntPtr SetPositionPointer = Marshal.GetFunctionPointerForDelegate(SetPositionCallback);

    private static readonly ConcurrentDictionary<IntPtr, GCHandle> Streams = new();
    private static bool _reported;

    /// <summary>A stream playing <paramref name="reader"/>, which it now owns (also when opening fails).</summary>
    public static IntPtr Open(IntPtr core, PcmReader reader, string name)
    {
        var handle = GCHandle.Alloc(reader);
        try
        {
            var info = new Fmod.CreateSoundExInfo
            {
                cbsize = sizeof(Fmod.CreateSoundExInfo),
                length = (uint)Math.Min(uint.MaxValue, reader.Frames * PcmReader.Channels * sizeof(float)),
                numchannels = PcmReader.Channels,
                defaultfrequency = reader.SampleRate,
                format = Fmod.FormatPcmFloat,
                decodebuffersize = FramesPerRead,
                pcmreadcallback = ReadPointer,
                pcmsetposcallback = SetPositionPointer,
                userdata = GCHandle.ToIntPtr(handle),
            };
            Fmod.Check(Fmod.FMOD_System_CreateSound(core, null, Fmod.OpenUser | Fmod.CreateStream | Fmod.LoopOff | Fmod.TwoD, &info, out var sound),
                $"open {name}");
            Streams[sound] = handle;
            return sound;
        }
        catch
        {
            handle.Free();
            reader.Dispose();
            throw;
        }
    }

    /// <summary>Releases a sound, and its reader when it is one of these streams.</summary>
    public static void Release(IntPtr sound)
    {
        Fmod.FMOD_Sound_Release(sound);
        if (!Streams.TryRemove(sound, out var handle)) return;
        (handle.Target as PcmReader)?.Dispose();
        handle.Free();
    }

    private static PcmReader? ReaderOf(IntPtr sound) =>
        Fmod.FMOD_Sound_GetUserData(sound, out var data) == Fmod.OK && data != IntPtr.Zero
            ? GCHandle.FromIntPtr(data).Target as PcmReader
            : null;

    private static int OnRead(IntPtr sound, IntPtr data, uint length)
    {
        var buffer = new Span<float>((void*)data, (int)(length / sizeof(float)));
        var filled = 0;
        try
        {
            var reader = ReaderOf(sound);
            while (reader is not null && filled < buffer.Length)
            {
                var frames = reader.Read(buffer[filled..]);
                if (frames == 0) break;
                filled += frames * PcmReader.Channels;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }

        buffer[filled..].Clear();
        return Fmod.OK;
    }

    private static int OnSetPosition(IntPtr sound, int subsound, uint position, uint unit)
    {
        try
        {
            var reader = ReaderOf(sound);
            if (reader is null) return Fmod.OK;
            long frame = unit switch
            {
                Fmod.TimeMs => position * (long)reader.SampleRate / 1000,
                Fmod.TimePcmBytes => position / (PcmReader.Channels * sizeof(float)),
                _ => position,
            };
            reader.Seek(frame);
        }
        catch (Exception e)
        {
            Report(e);
        }

        return Fmod.OK;
    }

    private static void Report(Exception e)
    {
        if (_reported) return;
        _reported = true;
        CustomSongAudio.Log.Enqueue("decoding failed during playback: " + e.Message);
    }
}

/// <summary>
/// A file the game's FMOD decodes, read as float frames, so it can be mixed with files the mod decodes.
/// It reads the decoded FMOD sample it is given, which stays owned by the caller.
/// </summary>
internal sealed unsafe class FmodSampleReader : PcmReader
{
    private readonly byte* _data;
    private readonly int _format, _channels, _bytesPerFrame, _rate;
    private readonly long _frames;
    private long _position;

    /// <param name="data">The sample's data, locked for as long as this reader is used.</param>
    public FmodSampleReader(byte* data, uint bytes, int format, int channels, int rate)
    {
        var size = Fmod.BytesPerSample(format);
        if (size == 0 || channels < 1) throw new InvalidOperationException($"unsupported decoded format {format} with {channels} channels");
        _data = data;
        _format = format;
        _channels = channels;
        _bytesPerFrame = size * channels;
        _rate = rate;
        _frames = bytes / _bytesPerFrame;
    }

    public override int SampleRate => _rate;

    public override long Frames => _frames;

    public override void Seek(long frame) => _position = Math.Clamp(frame, 0, _frames);

    public override int Read(Span<float> stereo)
    {
        var count = (int)Math.Min(stereo.Length / Channels, _frames - _position);
        Span<float> frame = stackalloc float[_channels];
        for (var i = 0; i < count; i++)
        {
            var first = (_position + i) * _channels;
            for (var c = 0; c < _channels; c++) frame[c] = Fmod.SampleAt(_data, _format, first + c);
            ToStereo(frame, stereo.Slice(i * Channels, Channels));
        }

        _position += count;
        return count;
    }
}
