using System;
using System.Collections.Generic;

namespace StageTourCustomSongs.Game;

/// <summary>Which register holds the SongEntry a gate looks at (Windows x64: first argument rcx, second rdx).</summary>
internal enum GateRegister { Rcx, Rdx }

/// <summary>What a gate returns when it skips the original method.</summary>
internal enum GateSkip
{
    /// <summary>A void method: return at once.</summary>
    Void,
    /// <summary>A method returning bool, or an empty struct, in al: return 0.</summary>
    Zero,
    /// <summary>A method returning a 16-byte struct (UniTask) through the hidden pointer in rcx: zero it and return the pointer.</summary>
    Struct16,
}

/// <summary>
/// x64 machine code for the native gates. A gate is position independent: it ends with two 8-byte slots,
/// the custom target and the game target, that it jumps through. It touches only rax, r10 and flags,
/// and leaves the stack alone, so whichever target it jumps to sees the original call exactly.
/// </summary>
internal static class GateCode
{
    public const string CustomPrefix = "custom_";

    /// <param name="Code">The gate, slots included.</param>
    /// <param name="CustomSlot">Offset of the 8-byte slot holding the custom target, or -1 when the gate has none.</param>
    /// <param name="GameSlot">Offset of the 8-byte slot holding the game target.</param>
    public sealed record Gate(byte[] Code, int CustomSlot, int GameSlot);

    /// <summary>
    /// Jumps to the custom slot when the SongEntry in <paramref name="song"/> has an id starting with "custom_",
    /// otherwise to the game slot. With <paramref name="flagAddress"/> set, the game path first writes 0 there.
    /// </summary>
    /// <param name="idOffset">Byte offset of the id string field in a SongEntry.</param>
    public static Gate SongFork(GateRegister song, int idOffset, long flagAddress = 0)
    {
        var code = new List<byte>();
        var game = new List<int>();
        var songIsRcx = song == GateRegister.Rcx;

        // test song, song ; jz game
        code.AddRange(songIsRcx ? new byte[] { 0x48, 0x85, 0xC9 } : new byte[] { 0x48, 0x85, 0xD2 });
        game.Add(Jump(code, 0x74));
        // mov rax, [song + idOffset] ; test rax, rax ; jz game
        code.AddRange(new byte[] { 0x48, 0x8B, (byte)(songIsRcx ? 0x81 : 0x82) });
        code.AddRange(BitConverter.GetBytes(idOffset));
        code.AddRange(new byte[] { 0x48, 0x85, 0xC0 });
        game.Add(Jump(code, 0x74));
        // cmp dword [rax+10h], 7 ; jl game        (an IL2CPP string: length at 10h, UTF-16 at 14h)
        code.AddRange(new byte[] { 0x83, 0x78, 0x10, (byte)CustomPrefix.Length });
        game.Add(Jump(code, 0x7C));
        // mov r10, "cust" ; cmp [rax+14h], r10 ; jne game
        code.AddRange(new byte[] { 0x49, 0xBA });
        code.AddRange(Utf16(CustomPrefix, 0, 4));
        code.AddRange(new byte[] { 0x4C, 0x39, 0x50, 0x14 });
        game.Add(Jump(code, 0x75));
        // cmp dword [rax+1Ch], "om" ; jne game
        code.AddRange(new byte[] { 0x81, 0x78, 0x1C });
        code.AddRange(Utf16(CustomPrefix, 4, 2));
        game.Add(Jump(code, 0x75));
        // cmp word [rax+20h], "_" ; jne game
        code.AddRange(new byte[] { 0x66, 0x81, 0x78, 0x20 });
        code.AddRange(Utf16(CustomPrefix, 6, 1));
        game.Add(Jump(code, 0x75));
        var custom = JumpIndirect(code);

        Land(code, game);
        if (flagAddress != 0)
        {
            // mov r10, flag ; mov byte [r10], 0
            code.AddRange(new byte[] { 0x49, 0xBA });
            code.AddRange(BitConverter.GetBytes(flagAddress));
            code.AddRange(new byte[] { 0x41, 0xC6, 0x02, 0x00 });
        }

        var gameJump = JumpIndirect(code);
        return Finish(code, custom, gameJump);
    }

    /// <summary>Returns as <paramref name="skip"/> says while the byte at <paramref name="flagAddress"/> is set, otherwise jumps to the game slot.</summary>
    public static Gate SkipWhileFlag(long flagAddress, GateSkip skip)
    {
        var code = new List<byte>();
        // mov r10, flag ; cmp byte [r10], 0 ; je game
        code.AddRange(new byte[] { 0x49, 0xBA });
        code.AddRange(BitConverter.GetBytes(flagAddress));
        code.AddRange(new byte[] { 0x41, 0x80, 0x3A, 0x00 });
        var game = new List<int> { Jump(code, 0x74) };
        code.AddRange(SkipBody(skip));
        Land(code, game);
        var gameJump = JumpIndirect(code);
        return Finish(code, -1, gameJump);
    }

    /// <summary>Code that returns as <paramref name="skip"/> says, to be a custom target.</summary>
    public static byte[] SkipBody(GateSkip skip) => skip switch
    {
        GateSkip.Void => new byte[] { 0xC3 },                      // ret
        GateSkip.Zero => new byte[] { 0x31, 0xC0, 0xC3 },          // xor eax, eax ; ret
        GateSkip.Struct16 => new byte[]
        {
            0x0F, 0x57, 0xC0,       // xorps xmm0, xmm0
            0x0F, 0x11, 0x01,       // movups [rcx], xmm0
            0x48, 0x89, 0xC8,       // mov rax, rcx
            0xC3,                   // ret
        },
        _ => throw new ArgumentOutOfRangeException(nameof(skip)),
    };

    /// <summary>Appends the slots and points the indirect jumps at them.</summary>
    private static Gate Finish(List<byte> code, int customJump, int gameJump)
    {
        while (code.Count % 8 != 0) code.Add(0xCC); // int3 padding, never executed
        var customSlot = -1;
        if (customJump >= 0)
        {
            customSlot = code.Count;
            code.AddRange(new byte[8]);
            Patch32(code, customJump, customSlot - (customJump + 4));
        }

        var gameSlot = code.Count;
        code.AddRange(new byte[8]);
        Patch32(code, gameJump, gameSlot - (gameJump + 4));
        return new Gate(code.ToArray(), customSlot, gameSlot);
    }

    /// <summary>A short conditional jump whose target <see cref="Land"/> fills in; returns where its offset byte is.</summary>
    private static int Jump(List<byte> code, byte opcode)
    {
        code.Add(opcode);
        code.Add(0);
        return code.Count - 1;
    }

    private static void Land(List<byte> code, List<int> jumps)
    {
        foreach (var at in jumps)
        {
            var distance = code.Count - (at + 1);
            if (distance > 127) throw new InvalidOperationException("a gate jump is too far");
            code[at] = (byte)distance;
        }
    }

    /// <summary>jmp qword [rip + slot]; returns where the 32-bit offset goes.</summary>
    private static int JumpIndirect(List<byte> code)
    {
        code.AddRange(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 });
        return code.Count - 4;
    }

    private static void Patch32(List<byte> code, int at, int value)
    {
        var bytes = BitConverter.GetBytes(value);
        for (var i = 0; i < 4; i++) code[at + i] = bytes[i];
    }

    private static byte[] Utf16(string text, int start, int count)
    {
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            bytes[i * 2] = (byte)text[start + i];
            bytes[i * 2 + 1] = (byte)(text[start + i] >> 8);
        }

        return bytes;
    }
}
