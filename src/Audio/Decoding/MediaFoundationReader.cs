using System;
using System.IO;
using System.Runtime.InteropServices;

namespace StageTourCustomSongs.Audio.Decoding;

/// <summary>
/// An .m4a file (usually AAC), decoded by Windows' own Media Foundation, which every Windows 10 and 11 install has.
/// Called through the COM function tables directly, so no COM interop types are involved.
/// </summary>
public sealed unsafe class MediaFoundationReader : PcmReader
{
    private const uint FirstAudioStream = 0xFFFFFFFD;
    private const uint MediaSource = 0xFFFFFFFF;
    private const uint EndOfStream = 0x2;
    private const int PreRoll = 4096;

    private static readonly Guid PresentationDuration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly object StartLock = new();
    private static bool _started;

    private IntPtr _reader;
    private readonly int _channels, _rate;
    private readonly long _frames;

    private float[] _pending = Array.Empty<float>();
    private int _pendingFrames, _pendingAt;
    private long _position;     // frame of _pending[_pendingAt]
    private long _discardUntil;
    private bool _ended;

    public MediaFoundationReader(string path)
    {
        Start();
        try
        {
            fixed (char* url = Path.GetFullPath(path))
            {
                IntPtr reader;
                Check(MFCreateSourceReaderFromURL(url, IntPtr.Zero, &reader), "open it");
                _reader = reader;
            }

            // Ask for 32-bit float at the file's own rate and channel count.
            IntPtr native;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(_reader, 5))(_reader, FirstAudioStream, 0, &native), "read its audio format");
            WaveFormat* format;
            uint size;
            try
            {
                Check(MFCreateWaveFormatExFromMFMediaType(native, &format, &size, 0), "read its audio format");
            }
            finally
            {
                Release(native);
            }

            _channels = format->Channels;
            _rate = (int)format->SamplesPerSec;
            Marshal.FreeCoTaskMem((IntPtr)format);
            if (_channels < 1 || _rate < 1) throw new InvalidDataException("it has no usable audio stream");

            var wanted = new WaveFormat
            {
                FormatTag = 3, // IEEE float
                Channels = (ushort)_channels,
                SamplesPerSec = (uint)_rate,
                BitsPerSample = 32,
                BlockAlign = (ushort)(_channels * 4),
                AvgBytesPerSec = (uint)(_rate * _channels * 4),
            };
            IntPtr type;
            Check(MFCreateMediaType(&type), "set up decoding");
            try
            {
                Check(MFInitMediaTypeFromWaveFormatEx(type, &wanted, (uint)sizeof(WaveFormat)), "set up decoding");
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(_reader, 7))(_reader, FirstAudioStream, IntPtr.Zero, type), "decode it to float");
            }
            finally
            {
                Release(type);
            }

            PropVariant duration;
            var attribute = PresentationDuration;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, PropVariant*, int>)Slot(_reader, 12))(_reader, MediaSource, &attribute, &duration), "read its length");
            _frames = (long)Math.Round((ulong)duration.Value * (double)_rate / 10_000_000);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override int SampleRate => _rate;

    public override long Frames => _frames;

    public override void Seek(long frame)
    {
        frame = Math.Clamp(frame, 0, _frames);
        // AAC blocks overlap: start a few blocks early so the target's block is decoded with the ones before it.
        var from = Math.Max(0, frame - PreRoll);
        var position = new PropVariant { Type = 20, Value = (long)(from * 10_000_000.0 / _rate) }; // VT_I8, 100 ns units
        var timeFormat = Guid.Empty;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariant*, int>)Slot(_reader, 8))(_reader, &timeFormat, &position), "seek");
        _pendingFrames = _pendingAt = 0;
        _discardUntil = frame;
        _position = -1;
        _ended = false;
    }

    public override int Read(Span<float> stereo)
    {
        var wanted = stereo.Length / Channels;
        var written = 0;
        while (written < wanted)
        {
            if (_pendingAt >= _pendingFrames && !ReadSample()) break;

            if (_position < _discardUntil)
            {
                var skip = (int)Math.Min(_pendingFrames - _pendingAt, _discardUntil - _position);
                _pendingAt += skip;
                _position += skip;
                continue;
            }

            var count = Math.Min(_pendingFrames - _pendingAt, wanted - written);
            for (var i = 0; i < count; i++)
            {
                ToStereo(_pending.AsSpan((_pendingAt + i) * _channels, _channels), stereo.Slice((written + i) * Channels, Channels));
            }

            written += count;
            _pendingAt += count;
            _position += count;
        }

        return written;
    }

    /// <summary>Decodes the next block into <see cref="_pending"/>; false at the end.</summary>
    private bool ReadSample()
    {
        while (!_ended)
        {
            uint stream, flags;
            long time;
            IntPtr sample;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(_reader, 9))(_reader, FirstAudioStream, 0, &stream, &flags, &time, &sample), "decode it");
            if ((flags & EndOfStream) != 0) _ended = true;
            if (sample == IntPtr.Zero) continue;

            try
            {
                IntPtr buffer;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer), "decode it");
                try
                {
                    byte* data;
                    uint max, length;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &max, &length), "decode it");
                    try
                    {
                        var frames = (int)(length / (uint)(_channels * 4));
                        if (_pending.Length < frames * _channels) _pending = new float[frames * _channels];
                        new ReadOnlySpan<float>(data, frames * _channels).CopyTo(_pending);
                        _pendingFrames = frames;
                        _pendingAt = 0;
                    }
                    finally
                    {
                        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer);
                    }
                }
                finally
                {
                    Release(buffer);
                }
            }
            finally
            {
                Release(sample);
            }

            // Timestamps place each block exactly, after a seek too (which lands on the block holding the target).
            var at = (long)Math.Round(time * (double)_rate / 10_000_000);
            if (_position < 0 || Math.Abs(at - _position) > 1) _position = at;
            if (_pendingFrames > 0) return true;
        }

        return false;
    }

    public override void Dispose()
    {
        if (_reader != IntPtr.Zero) Release(_reader);
        _reader = IntPtr.Zero;
    }

    private static void Start()
    {
        // COM for this thread (Media Foundation objects work from any apartment), then Media Foundation once.
        CoInitializeEx(IntPtr.Zero, 0);
        lock (StartLock)
        {
            if (_started) return;
            Check(MFStartup(0x00020070, 0), "start Windows Media Foundation");
            _started = true;
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidDataException($"Windows could not {what} (0x{hr:X8})");
    }

    /// <summary>A method of a COM object, by its slot in the object's function table.</summary>
    private static void* Slot(IntPtr obj, int slot) => ((void**)*(IntPtr*)obj)[slot];

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero) Marshal.Release(obj);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Value;
    }

    // Slots used. IMFSourceReader: 5 GetNativeMediaType, 7 SetCurrentMediaType, 8 SetCurrentPosition, 9 ReadSample,
    // 12 GetPresentationAttribute. IMFSample: 41 ConvertToContiguousBuffer. IMFMediaBuffer: 3 Lock, 4 Unlock.

    [DllImport("ole32")] private static extern int CoInitializeEx(IntPtr reserved, uint init);
    [DllImport("mfplat")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat")] private static extern int MFCreateMediaType(IntPtr* type);
    [DllImport("mfplat")] private static extern int MFInitMediaTypeFromWaveFormatEx(IntPtr type, WaveFormat* format, uint size);
    [DllImport("mfplat")] private static extern int MFCreateWaveFormatExFromMFMediaType(IntPtr type, WaveFormat** format, uint* size, uint flags);
    [DllImport("mfreadwrite")] private static extern int MFCreateSourceReaderFromURL(char* url, IntPtr attributes, IntPtr* reader);
}
