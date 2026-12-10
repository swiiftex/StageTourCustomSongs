using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StageTourCustomSongs.Charts;

public enum MidiEventKind
{
    NoteOn,
    NoteOff,
    Text,
    TrackName,
    Lyric,
    Tempo,
    TimeSignature,
    SysEx,
}

public readonly record struct MidiEvent(long Tick, MidiEventKind Kind, int Note = 0, int Velocity = 0, string Text = "", long Value = 0, byte[]? Data = null);

public sealed class MidiTrack
{
    public string Name { get; set; } = string.Empty;
    public List<MidiEvent> Events { get; } = new();
}

/// <summary>A small Standard MIDI File reader: the events chart files use, with absolute tick times.</summary>
public sealed class MidiFile
{
    public int Resolution { get; private set; } = 480;
    public List<MidiTrack> Tracks { get; } = new();

    public static MidiFile Read(string path) => Parse(File.ReadAllBytes(path));

    public static MidiFile Parse(byte[] data)
    {
        var file = new MidiFile();
        var pos = 0;
        if (ReadAscii(data, ref pos, 4) != "MThd") throw new InvalidDataException("not a MIDI file");
        var headerLength = (int)ReadBE(data, ref pos, 4);
        var headerEnd = pos + headerLength;
        ReadBE(data, ref pos, 2); // format
        var trackCount = (int)ReadBE(data, ref pos, 2);
        var division = (int)ReadBE(data, ref pos, 2);
        if ((division & 0x8000) != 0) throw new InvalidDataException("SMPTE time division is not supported");
        file.Resolution = division;
        pos = headerEnd;

        for (var t = 0; t < trackCount && pos + 8 <= data.Length; t++)
        {
            var id = ReadAscii(data, ref pos, 4);
            var length = (int)ReadBE(data, ref pos, 4);
            var end = Math.Min(data.Length, pos + length);
            if (id == "MTrk") file.Tracks.Add(ReadTrack(data, pos, end));
            pos = end;
        }

        return file;
    }

    private static MidiTrack ReadTrack(byte[] data, int pos, int end)
    {
        var track = new MidiTrack();
        long tick = 0;
        byte running = 0; // last channel status; some files keep using it across meta events, so those leave it alone
        while (pos < end)
        {
            tick += ReadVarLen(data, ref pos);
            if (pos >= end) break;
            byte status;
            if (data[pos] >= 0x80)
            {
                status = data[pos++];
                if (status < 0xF0) running = status;
            }
            else if (running != 0) status = running;
            else throw new InvalidDataException("running status without a status byte");

            switch (status)
            {
                case 0xFF:
                {
                    var type = data[pos++];
                    var len = (int)ReadVarLen(data, ref pos);
                    var body = new ReadOnlySpan<byte>(data, pos, Math.Min(len, end - pos));
                    pos += len;
                    switch (type)
                    {
                        case 0x01: track.Events.Add(new MidiEvent(tick, MidiEventKind.Text, Text: Decode(body))); break;
                        case 0x03:
                            var name = Decode(body);
                            if (track.Name.Length == 0) track.Name = name;
                            track.Events.Add(new MidiEvent(tick, MidiEventKind.TrackName, Text: name));
                            break;
                        case 0x05: track.Events.Add(new MidiEvent(tick, MidiEventKind.Lyric, Text: Decode(body))); break;
                        case 0x51 when body.Length >= 3:
                            track.Events.Add(new MidiEvent(tick, MidiEventKind.Tempo, Value: (body[0] << 16) | (body[1] << 8) | body[2]));
                            break;
                        case 0x58 when body.Length >= 2:
                            track.Events.Add(new MidiEvent(tick, MidiEventKind.TimeSignature, Note: body[0], Value: body[1]));
                            break;
                        case 0x2F: return track;
                    }

                    break;
                }
                case 0xF0:
                case 0xF7:
                {
                    var len = (int)ReadVarLen(data, ref pos);
                    var body = new byte[Math.Min(len, end - pos)];
                    Array.Copy(data, pos, body, 0, body.Length);
                    pos += len;
                    track.Events.Add(new MidiEvent(tick, MidiEventKind.SysEx, Data: body));
                    break;
                }
                default:
                {
                    var kind = status & 0xF0;
                    var dataBytes = kind is 0xC0 or 0xD0 ? 1 : 2;
                    var d1 = data[pos];
                    var d2 = dataBytes == 2 && pos + 1 < end ? data[pos + 1] : 0;
                    pos += dataBytes;
                    if (kind == 0x90 && d2 > 0) track.Events.Add(new MidiEvent(tick, MidiEventKind.NoteOn, d1, d2));
                    else if (kind == 0x80 || (kind == 0x90 && d2 == 0)) track.Events.Add(new MidiEvent(tick, MidiEventKind.NoteOff, d1));
                    break;
                }
            }
        }

        return track;
    }

    private static string Decode(ReadOnlySpan<byte> body)
    {
        try { return new UTF8Encoding(false, true).GetString(body); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(body); }
    }

    private static long ReadVarLen(byte[] data, ref int pos)
    {
        long value = 0;
        for (var i = 0; i < 4 && pos < data.Length; i++)
        {
            var b = data[pos++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }

        return value;
    }

    private static long ReadBE(byte[] data, ref int pos, int count)
    {
        long value = 0;
        for (var i = 0; i < count; i++) value = (value << 8) | data[pos++];
        return value;
    }

    private static string ReadAscii(byte[] data, ref int pos, int count)
    {
        var s = Encoding.ASCII.GetString(data, pos, count);
        pos += count;
        return s;
    }
}
