using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StageTourCustomSongs.Game;
using Xunit;

namespace StageTourCustomSongs.Tests;

/// <summary>
/// Runs the native gates for real on x64, against fake IL2CPP objects laid out as the game's are:
/// a string has its length at 10h and UTF-16 text at 14h; a SongEntry holds its id string at IdOffset.
/// </summary>
public sealed unsafe class GateCodeTests : IDisposable
{
    private const int IdOffset = 0x38;
    private const long CustomTag = 1_000_000;
    private const long GameTag = 2_000_000;

    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

    [DllImport("kernel32")]
    private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);

    private readonly List<IntPtr> _memory = new();
    private readonly List<IntPtr> _code = new();
    private static int _gameCalls;

    public void Dispose()
    {
        foreach (var block in _memory) Marshal.FreeHGlobal(block);
        foreach (var block in _code) VirtualFree(block, UIntPtr.Zero, 0x8000);
    }

    // ---- Targets the gates jump to. ----

    [UnmanagedCallersOnly]
    private static IntPtr CustomTarget(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => (IntPtr)(CustomTag + Mix(a, b, c, d));

    [UnmanagedCallersOnly]
    private static IntPtr GameTarget(IntPtr a, IntPtr b, IntPtr c, IntPtr d)
    {
        _gameCalls++;
        return (IntPtr)(GameTag + Mix(a, b, c, d));
    }

    [UnmanagedCallersOnly]
    private static IntPtr GameTarget5(IntPtr song, float speed, IntPtr c, IntPtr d, IntPtr e)
        => (IntPtr)(GameTag + Mix(song, (IntPtr)(long)(speed * 1000), c, d) + (long)e * 11);

    [UnmanagedCallersOnly]
    private static IntPtr CustomTarget5(IntPtr song, float speed, IntPtr c, IntPtr d, IntPtr e)
        => (IntPtr)(CustomTag + Mix(song, (IntPtr)(long)(speed * 1000), c, d) + (long)e * 11);

    private static long Mix(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => ((long)a & 0xFFF) + ((long)b & 0xFFF) * 3 + (long)c * 5 + (long)d * 7;

    // ---- Fake game objects and gates in executable memory. ----

    private IntPtr Il2CppString(string text)
    {
        var block = Marshal.AllocHGlobal(0x14 + text.Length * 2 + 2);
        _memory.Add(block);
        var bytes = (byte*)block;
        for (var i = 0; i < 0x10; i++) bytes[i] = 0xAB;
        *(int*)(bytes + 0x10) = text.Length;
        for (var i = 0; i < text.Length; i++) ((char*)(bytes + 0x14))[i] = text[i];
        return block;
    }

    private IntPtr SongEntry(string? id)
    {
        var block = Marshal.AllocHGlobal(0x60);
        _memory.Add(block);
        new Span<byte>((void*)block, 0x60).Fill(0xCD);
        *(IntPtr*)((byte*)block + IdOffset) = id is null ? IntPtr.Zero : Il2CppString(id);
        return block;
    }

    private IntPtr Place(GateCode.Gate gate, IntPtr custom, IntPtr game)
    {
        var block = VirtualAlloc(IntPtr.Zero, (UIntPtr)4096, 0x3000, 0x40);
        Assert.NotEqual(IntPtr.Zero, block);
        _code.Add(block);
        Marshal.Copy(gate.Code, 0, block, gate.Code.Length);
        if (gate.CustomSlot >= 0) *(IntPtr*)((byte*)block + gate.CustomSlot) = custom;
        *(IntPtr*)((byte*)block + gate.GameSlot) = game;
        return block;
    }

    private IntPtr PlaceBytes(byte[] code) => Place(new GateCode.Gate(code, -1, code.Length), IntPtr.Zero, IntPtr.Zero);

    private static IntPtr Call(IntPtr gate, IntPtr a, IntPtr b, IntPtr c, IntPtr d)
        => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)gate)(a, b, c, d);

    private static IntPtr Custom => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)&CustomTarget;
    private static IntPtr Game => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)&GameTarget;

    // ---- Tests. ----

    [Theory]
    [InlineData("custom_baa0409c0005bea6", true)]
    [InlineData("custom_", true)]
    [InlineData("custom", false)]
    [InlineData("Custom_baa0409c0005bea6", false)]
    [InlineData("customXbaa0409c0005bea6", false)]
    [InlineData("custom-baa0409c0005bea6", false)]
    [InlineData("custoo_baa0409c0005bea6", false)]
    [InlineData("sadbuttrue_metallica", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void SongForkInRcxSendsOnlyCustomIdsToTheCustomTarget(string? id, bool custom)
    {
        var gate = Place(GateCode.SongFork(GateRegister.Rcx, IdOffset), Custom, Game);
        var song = SongEntry(id);
        var result = (long)Call(gate, song, (IntPtr)0x222, (IntPtr)0x333, (IntPtr)0x444);
        var expected = (custom ? CustomTag : GameTag) + Mix(song, (IntPtr)0x222, (IntPtr)0x333, (IntPtr)0x444);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void SongForkTreatsANullSongAsTheGames()
    {
        var gate = Place(GateCode.SongFork(GateRegister.Rcx, IdOffset), Custom, Game);
        Assert.Equal(GameTag + Mix(IntPtr.Zero, (IntPtr)2, (IntPtr)3, (IntPtr)4), (long)Call(gate, IntPtr.Zero, (IntPtr)2, (IntPtr)3, (IntPtr)4));
    }

    [Theory]
    [InlineData("custom_2167c88d5ab46b9b", true)]
    [InlineData("jesusbuiltmyhotrod", false)]
    public void SongForkInRdxReadsTheSecondArgument(string id, bool custom)
    {
        var gate = Place(GateCode.SongFork(GateRegister.Rdx, IdOffset), Custom, Game);
        var song = SongEntry(id);
        var returnBuffer = (IntPtr)0x1110;
        var result = (long)Call(gate, returnBuffer, song, (IntPtr)7, (IntPtr)9);
        Assert.Equal((custom ? CustomTag : GameTag) + Mix(returnBuffer, song, (IntPtr)7, (IntPtr)9), result);
    }

    [Fact]
    public void SongForkPassesFloatAndStackArgumentsThrough()
    {
        var custom = (IntPtr)(delegate* unmanaged<IntPtr, float, IntPtr, IntPtr, IntPtr, IntPtr>)&CustomTarget5;
        var game = (IntPtr)(delegate* unmanaged<IntPtr, float, IntPtr, IntPtr, IntPtr, IntPtr>)&GameTarget5;
        var gate = Place(GateCode.SongFork(GateRegister.Rcx, IdOffset), custom, game);
        var call = (delegate* unmanaged<IntPtr, float, IntPtr, IntPtr, IntPtr, IntPtr>)gate;

        var ours = SongEntry("custom_abc");
        var theirs = SongEntry("their_song");
        var expectOurs = CustomTag + Mix(ours, (IntPtr)750, (IntPtr)3, (IntPtr)4) + 5 * 11;
        var expectTheirs = GameTag + Mix(theirs, (IntPtr)1250, (IntPtr)3, (IntPtr)4) + 5 * 11;
        Assert.Equal(expectOurs, (long)call(ours, 0.75f, (IntPtr)3, (IntPtr)4, (IntPtr)5));
        Assert.Equal(expectTheirs, (long)call(theirs, 1.25f, (IntPtr)3, (IntPtr)4, (IntPtr)5));
    }

    [Fact]
    public void SongForkClearsThePlayingFlagOnlyOnTheGamesPath()
    {
        var flag = Marshal.AllocHGlobal(8);
        _memory.Add(flag);
        var gate = Place(GateCode.SongFork(GateRegister.Rdx, IdOffset, (long)flag), Custom, Game);

        *(byte*)flag = 1;
        Call(gate, IntPtr.Zero, SongEntry("custom_abc"), IntPtr.Zero, IntPtr.Zero);
        Assert.Equal(1, *(byte*)flag);

        Call(gate, IntPtr.Zero, SongEntry("their_song"), IntPtr.Zero, IntPtr.Zero);
        Assert.Equal(0, *(byte*)flag);
    }

    [Fact]
    public void SkipBodiesAsCustomTargetsReturnZero()
    {
        var zero = PlaceBytes(GateCode.SkipBody(GateSkip.Zero));
        var gate = Place(GateCode.SongFork(GateRegister.Rdx, IdOffset), zero, Game);
        Assert.Equal(IntPtr.Zero, Call(gate, (IntPtr)0x55, SongEntry("custom_abc"), (IntPtr)1, (IntPtr)1));
        Assert.NotEqual(IntPtr.Zero, Call(gate, (IntPtr)0x55, SongEntry("their_song"), (IntPtr)1, (IntPtr)1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SkipWhileFlagRunsTheOriginalOnlyWhenTheFlagIsClear(int kind)
    {
        var skip = (GateSkip)kind;
        var flag = Marshal.AllocHGlobal(8);
        _memory.Add(flag);
        var gate = Place(GateCode.SkipWhileFlag((long)flag, skip), IntPtr.Zero, Game);
        var buffer = Marshal.AllocHGlobal(16);
        _memory.Add(buffer);

        *(byte*)flag = 0;
        var calls = _gameCalls;
        Assert.Equal(GameTag + Mix(buffer, (IntPtr)2, (IntPtr)3, (IntPtr)4), (long)Call(gate, buffer, (IntPtr)2, (IntPtr)3, (IntPtr)4));
        Assert.Equal(calls + 1, _gameCalls);

        *(byte*)flag = 1;
        new Span<byte>((void*)buffer, 16).Fill(0xFF);
        var result = Call(gate, buffer, (IntPtr)2, (IntPtr)3, (IntPtr)4);
        Assert.Equal(calls + 1, _gameCalls);
        if (skip == GateSkip.Zero) Assert.Equal(0, (long)result & 0xFF);
        if (skip == GateSkip.Struct16)
        {
            Assert.Equal(buffer, result);
            Assert.True(new Span<byte>((void*)buffer, 16).IndexOfAnyExcept((byte)0) < 0);
        }
    }
}
