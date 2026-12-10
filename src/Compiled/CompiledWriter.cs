using System;
using System.IO;
using System.Text;

namespace StageTourCustomSongs.Compiled;

/// <summary>Writes the primitives the game's CompiledReader reads: little-endian ints, .NET 7-bit ints, UTF-8 strings.</summary>
public sealed class CompiledWriter
{
    private readonly MemoryStream _stream = new();

    public long Length => _stream.Length;

    public byte[] ToArray() => _stream.ToArray();

    public void Byte(byte value) => _stream.WriteByte(value);

    public void Int32(int value)
    {
        Span<byte> b = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b, value);
        _stream.Write(b);
    }

    public void Int64(long value)
    {
        Span<byte> b = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(b, value);
        _stream.Write(b);
    }

    /// <summary>The standard .NET 7-bit encoded int (negative values take five bytes).</summary>
    public void Var(long value)
    {
        if (value > int.MaxValue || value < int.MinValue) throw new ArgumentOutOfRangeException(nameof(value), value, "does not fit a 7-bit encoded int");
        var v = unchecked((uint)(int)value);
        while (v >= 0x80)
        {
            _stream.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }

        _stream.WriteByte((byte)v);
    }

    public void String(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Var(bytes.Length);
        _stream.Write(bytes);
    }

    public void Bytes(byte[] bytes) => _stream.Write(bytes);
}
