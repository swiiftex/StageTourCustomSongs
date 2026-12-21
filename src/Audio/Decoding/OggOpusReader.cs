using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace StageTourCustomSongs.Audio.Decoding;

/// <summary>
/// An .opus file (Opus in an Ogg container), decoded with the libopus the game ships (opus.dll).
/// Opening reads the file once to index where packets begin, so seeking is a binary search plus a short pre-roll.
/// </summary>
public sealed unsafe class OggOpusReader : PcmReader
{
    private const int Rate = 48000;
    private const int MaxPacketFrames = 5760; // 120 ms, the longest an Opus packet can be
    private const int PreRoll = 9600;         // 200 ms decoded and dropped before a seek target (the spec's minimum is 80 ms)

    private readonly FileStream _file;
    private readonly int _channels, _streams, _coupled, _preSkip;
    private readonly byte[] _mapping;
    private readonly float _gain;
    private readonly List<PacketStart> _starts = new();
    private readonly long _endGranule;

    private IntPtr _decoder;
    private readonly PacketReader _packets;
    private readonly float[] _decoded;
    private int _decodedFrames, _decodedAt;
    private long _granule;      // granule position of _decoded[_decodedAt]
    private long _discardUntil; // frames before this granule are pre-roll or pre-skip

    /// <summary>Where an audio packet begins: the page's file offset, the packet's first segment, and its granule position.</summary>
    private readonly record struct PacketStart(long PageOffset, int Segment, long Granule);

    public OggOpusReader(string path)
    {
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            (_channels, _preSkip, _gain, _streams, _coupled, _mapping, _endGranule) = Index(_file, _starts);
            if (_starts.Count == 0) throw new InvalidDataException("it has no audio packets");
            _decoded = new float[MaxPacketFrames * _channels];
            _packets = new PacketReader(_file);
            Seek(0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override int SampleRate => Rate;

    public override long Frames => Math.Max(0, _endGranule - _preSkip);

    public override void Seek(long frame)
    {
        var target = Math.Clamp(frame, 0, Frames) + _preSkip;
        var from = Math.Max(0, target - PreRoll);

        // The last packet starting at or before the pre-roll point.
        int lo = 0, hi = _starts.Count - 1, at = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_starts[mid].Granule <= from) { at = mid; lo = mid + 1; }
            else hi = mid - 1;
        }

        var start = _starts[at];
        ResetDecoder();
        _packets.Start(start.PageOffset, start.Segment);
        _granule = start.Granule;
        _discardUntil = target;
        _decodedFrames = _decodedAt = 0;
    }

    public override int Read(Span<float> stereo)
    {
        var wanted = stereo.Length / Channels;
        var written = 0;
        Span<float> frame = stackalloc float[_channels];
        while (written < wanted && _granule < _endGranule)
        {
            if (_decodedAt >= _decodedFrames && !DecodeNext()) break;

            var available = _decodedFrames - _decodedAt;
            if (_granule < _discardUntil)
            {
                var skip = (int)Math.Min(available, _discardUntil - _granule);
                _decodedAt += skip;
                _granule += skip;
                continue;
            }

            var count = (int)Math.Min(Math.Min(available, wanted - written), _endGranule - _granule);
            for (var i = 0; i < count; i++)
            {
                var src = _decoded.AsSpan((_decodedAt + i) * _channels, _channels);
                for (var c = 0; c < _channels; c++) frame[c] = src[c] * _gain;
                ToStereo(frame, stereo.Slice((written + i) * Channels, Channels));
            }

            written += count;
            _decodedAt += count;
            _granule += count;
        }

        return written;
    }

    private bool DecodeNext()
    {
        while (_packets.Next(out var packet, out var length))
        {
            int frames;
            fixed (byte* p = packet)
            fixed (float* pcm = _decoded)
            {
                frames = Opus.opus_multistream_decode_float(_decoder, p, length, pcm, MaxPacketFrames, 0);
            }

            // A damaged packet is skipped; the position moves on by its nominal length so later audio stays in time.
            if (frames < 0)
            {
                fixed (byte* p = packet) frames = Math.Max(0, Opus.opus_packet_get_nb_samples(p, length, Rate));
                Array.Clear(_decoded, 0, Math.Min(_decoded.Length, frames * _channels));
            }

            if (frames == 0) continue;
            _decodedFrames = frames;
            _decodedAt = 0;
            return true;
        }

        return false;
    }

    private void ResetDecoder()
    {
        if (_decoder != IntPtr.Zero) Opus.opus_multistream_decoder_destroy(_decoder);
        int error;
        fixed (byte* map = _mapping) _decoder = Opus.opus_multistream_decoder_create(Rate, _channels, _streams, _coupled, map, out error);
        if (_decoder == IntPtr.Zero || error != 0) throw new InvalidDataException($"libopus refused its stream layout (error {error})");
    }

    public override void Dispose()
    {
        if (_decoder != IntPtr.Zero) Opus.opus_multistream_decoder_destroy(_decoder);
        _decoder = IntPtr.Zero;
        _file.Dispose();
    }

    /// <summary>Reads the headers and finds where every audio packet begins.</summary>
    private static (int Channels, int PreSkip, float Gain, int Streams, int Coupled, byte[] Mapping, long EndGranule) Index(Stream file, List<PacketStart> starts)
    {
        var page = new Page();
        int serial = 0, packetIndex = 0, channels = 0, preSkip = 0, streams = 0, coupled = 0;
        float gain = 1f;
        byte[] mapping = Array.Empty<byte>();
        var packet = new List<byte>();
        long completed = 0, endGranule = -1;
        long? origin = null;
        var serialKnown = false;

        // Positions here count from the first audio sample. Granule positions in the file count from the stream's
        // own origin, usually but not always the same; the first page that ends a packet gives the difference.
        while (page.Read(file))
        {
            if (!serialKnown)
            {
                if ((page.HeaderType & 0x02) == 0) continue;
                serial = page.Serial;
                serialKnown = true;
            }
            else if (page.Serial != serial) continue;

            if ((page.HeaderType & 0x01) == 0) packet.Clear();
            var offset = 0;
            for (var s = 0; s < page.SegmentCount; s++)
            {
                var lace = page.Lacing[s];
                if (packet.Count == 0 && packetIndex >= 2) starts.Add(new PacketStart(page.Offset, s, completed));
                for (var i = 0; i < lace; i++) packet.Add(page.Body[offset + i]);
                offset += lace;
                if (lace == 255) continue;

                var data = packet.ToArray();
                packet.Clear();
                if (packetIndex == 0) (channels, preSkip, gain, streams, coupled, mapping) = ReadHead(data);
                else if (packetIndex >= 2)
                {
                    fixed (byte* p = data) completed += Math.Max(0, Opus.opus_packet_get_nb_samples(p, data.Length, Rate));
                }

                packetIndex++;
            }

            if (packetIndex > 2 && page.Granule >= 0)
            {
                origin ??= page.Granule - completed;
                endGranule = page.Granule - origin.Value;
            }

            if ((page.HeaderType & 0x04) != 0) break;
        }

        if (packetIndex == 0) throw new InvalidDataException("it is not an Ogg Opus file");
        if (endGranule < 0) endGranule = completed;
        return (channels, preSkip, gain, streams, coupled, mapping, endGranule);
    }

    private static (int Channels, int PreSkip, float Gain, int Streams, int Coupled, byte[] Mapping) ReadHead(byte[] head)
    {
        if (head.Length < 19 || head[0] != 'O' || head[1] != 'p' || head[2] != 'u' || head[3] != 's' || head[4] != 'H')
            throw new InvalidDataException("it has no Opus header");
        var channels = head[9];
        var preSkip = head[10] | head[11] << 8;
        var gainQ8 = (short)(head[16] | head[17] << 8);
        var family = head[18];
        if (channels == 0) throw new InvalidDataException("its header has no channels");

        int streams, coupled;
        byte[] mapping;
        if (family == 0)
        {
            if (channels > 2) throw new InvalidDataException("its header is invalid");
            streams = 1;
            coupled = channels - 1;
            mapping = channels == 1 ? new byte[] { 0 } : new byte[] { 0, 1 };
        }
        else
        {
            if (head.Length < 21 + channels) throw new InvalidDataException("its header is cut short");
            streams = head[19];
            coupled = head[20];
            mapping = head.AsSpan(21, channels).ToArray();
        }

        var gain = gainQ8 == 0 ? 1f : MathF.Pow(10f, gainQ8 / (20f * 256f));
        return (channels, preSkip, gain, streams, coupled, mapping);
    }

    /// <summary>One Ogg page.</summary>
    private sealed class Page
    {
        public long Offset;
        public int HeaderType, Serial, SegmentCount;
        public long Granule;
        public readonly byte[] Lacing = new byte[255];
        public readonly byte[] Body = new byte[255 * 255];
        private readonly byte[] _header = new byte[27];

        /// <summary>Reads the page at the stream's position; false at the end of the file.</summary>
        public bool Read(Stream s)
        {
            Offset = s.Position;
            if (!Fill(s, _header, 27)) return false;
            if (_header[0] != 'O' || _header[1] != 'g' || _header[2] != 'g' || _header[3] != 'S')
                throw new InvalidDataException($"its Ogg pages are damaged at byte {Offset}");
            HeaderType = _header[5];
            Granule = BitConverter.ToInt64(_header, 6);
            Serial = BitConverter.ToInt32(_header, 14);
            SegmentCount = _header[26];
            if (!Fill(s, Lacing, SegmentCount)) return false;
            var size = 0;
            for (var i = 0; i < SegmentCount; i++) size += Lacing[i];
            return Fill(s, Body, size);
        }

        private static bool Fill(Stream s, byte[] buffer, int count)
        {
            var got = 0;
            while (got < count)
            {
                var n = s.Read(buffer, got, count - got);
                if (n == 0) return false;
                got += n;
            }

            return true;
        }
    }

    /// <summary>Audio packets in order, from a given page and segment on.</summary>
    private sealed class PacketReader
    {
        private readonly Stream _file;
        private readonly Page _page = new();
        private int _serial = int.MinValue;
        private int _segment, _bodyOffset;
        private bool _havePage, _ended;
        private byte[] _packet = new byte[4096];

        public PacketReader(Stream file) => _file = file;

        public void Start(long pageOffset, int segment)
        {
            _file.Position = pageOffset;
            _ended = false;
            _havePage = _page.Read(_file);
            if (!_havePage) return;
            _serial = _page.Serial;
            _segment = 0;
            _bodyOffset = 0;
            for (; _segment < segment; _segment++) _bodyOffset += _page.Lacing[_segment];
        }

        public bool Next(out byte[] packet, out int length)
        {
            packet = _packet;
            length = 0;
            while (!_ended)
            {
                if (!_havePage || _segment >= _page.SegmentCount)
                {
                    if (_havePage && (_page.HeaderType & 0x04) != 0) { _ended = true; break; }
                    if (!NextPage()) { _ended = true; break; }
                    // A packet left unfinished by a page that does not continue it was cut short: drop it.
                    if (length > 0 && (_page.HeaderType & 0x01) == 0) length = 0;
                    // A continuation flag on a page that does not continue our packet means data was lost: drop the fragment.
                    if (length == 0 && (_page.HeaderType & 0x01) != 0) SkipContinuation();
                    continue;
                }

                var lace = _page.Lacing[_segment++];
                if (length + lace > _packet.Length) Array.Resize(ref _packet, Math.Max(_packet.Length * 2, length + lace));
                Buffer.BlockCopy(_page.Body, _bodyOffset, _packet, length, lace);
                _bodyOffset += lace;
                length += lace;
                packet = _packet;
                if (lace < 255) return true;
            }

            return false;
        }

        private bool NextPage()
        {
            while (_page.Read(_file))
            {
                if (_page.Serial != _serial) continue;
                _segment = 0;
                _bodyOffset = 0;
                _havePage = true;
                return true;
            }

            return false;
        }

        private void SkipContinuation()
        {
            while (_segment < _page.SegmentCount)
            {
                var lace = _page.Lacing[_segment++];
                _bodyOffset += lace;
                if (lace < 255) return;
            }
        }
    }
}

/// <summary>The libopus decoder functions, from the opus.dll the game ships.</summary>
internal static unsafe class Opus
{
    public const string Dll = "opus";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr opus_multistream_decoder_create(int fs, int channels, int streams, int coupledStreams, byte* mapping, out int error);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_multistream_decode_float(IntPtr decoder, byte* data, int length, float* pcm, int frameSize, int decodeFec);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void opus_multistream_decoder_destroy(IntPtr decoder);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int opus_packet_get_nb_samples(byte* packet, int length, int fs);
}
