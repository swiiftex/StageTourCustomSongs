using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;
using MelonLoader.NativeUtils;

namespace StageTourCustomSongs.Game;

/// <summary>
/// Places native gates (<see cref="GateCode"/>) in front of game methods. A gate decides, without entering .NET,
/// whether a call is about a custom song. Calls about the game's own songs jump straight to the game's original
/// code with every register and the stack untouched, so they behave exactly as without the mod.
///
/// Harmony patches are not used for these methods: Il2CppInterop passes small structs (CancellationToken)
/// to them wrongly, and it swallows exceptions the original code throws.
/// </summary>
internal static unsafe class NativeGate
{
    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

    [DllImport("kernel32")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32")]
    private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);

    private const int PageSize = 4096;
    private static byte* _page;
    private static int _used;
    private static int _idOffset;
    private static readonly List<object> KeepAlive = new();

    /// <summary>Set while a custom song is the one being played; cleared natively when the game loads one of its own charts.</summary>
    public static byte* PlayingCustomFlag { get; private set; }

    public static void Init()
    {
        if (_page != null) return;
        _page = (byte*)VirtualAlloc(IntPtr.Zero, (UIntPtr)PageSize, 0x3000 /* commit | reserve */, 0x40 /* execute read-write */);
        if (_page == null) throw new InvalidOperationException("could not allocate memory for the native gates");
        PlayingCustomFlag = _page;
        _used = 16;

        var cls = Il2CppClassPointerStore<Il2CppRebirthCommon.Song.SongEntry>.NativeClassPtr;
        var field = IL2CPP.il2cpp_class_get_field_from_name(cls, "_id");
        if (field == IntPtr.Zero) throw new InvalidOperationException("SongEntry has no _id field");
        _idOffset = (int)IL2CPP.il2cpp_field_get_offset(field);
    }

    /// <summary>Calls whose SongEntry argument is a custom song go to <paramref name="custom"/>, a delegate with the method's native signature.</summary>
    public static void ForkOnSong<T>(MethodBase method, GateRegister song, T custom, bool clearsPlayingFlag = false) where T : Delegate
    {
        KeepAlive.Add(custom);
        Install<T>(method, GateCode.SongFork(song, _idOffset, clearsPlayingFlag ? (long)PlayingCustomFlag : 0),
            Marshal.GetFunctionPointerForDelegate(custom));
    }

    /// <summary>Skips the method when its SongEntry argument is a custom song; otherwise the original runs.</summary>
    public static void SkipForCustomSong<T>(MethodBase method, GateRegister song, GateSkip skip) where T : Delegate
        => Install<T>(method, GateCode.SongFork(song, _idOffset), Emit(GateCode.SkipBody(skip)));

    /// <summary>Skips the method while <see cref="PlayingCustomFlag"/> is set; otherwise the original runs.</summary>
    public static void SkipWhilePlayingCustom<T>(MethodBase method, GateSkip skip) where T : Delegate
        => Install<T>(method, GateCode.SkipWhileFlag((long)PlayingCustomFlag, skip), IntPtr.Zero);

    /// <summary>
    /// Sends every call of <paramref name="method"/> to <paramref name="detour"/>, a delegate with the method's native
    /// signature, and returns a delegate that calls the game's original. The detour must catch its own exceptions.
    /// </summary>
    public static T Detour<T>(MethodBase method, T detour) where T : Delegate
    {
        var hook = new NativeHook<T>(MethodPointer(method), Marshal.GetFunctionPointerForDelegate(detour));
        hook.Attach();
        if (hook.TrampolineHandle == IntPtr.Zero) throw new InvalidOperationException($"no trampoline for {method.DeclaringType?.Name}.{method.Name}");
        KeepAlive.Add(hook);
        KeepAlive.Add(detour);
        return Marshal.GetDelegateForFunctionPointer<T>(hook.TrampolineHandle);
    }

    /// <summary>The native code of a method Il2CppInterop generated a wrapper for.</summary>
    private static IntPtr MethodPointer(MethodBase generated)
    {
        var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(generated)
                    ?? throw new MissingMemberException($"no method info for {generated.DeclaringType?.Name}.{generated.Name}");
        var info = (IntPtr)field.GetValue(null)!;
        var code = *(IntPtr*)info;
        if (code == IntPtr.Zero) throw new MissingMemberException($"{generated.DeclaringType?.Name}.{generated.Name} has no native code");
        return code;
    }

    /// <summary>Writes the gate, hooks the method to it, then fills the game slot with the hook's trampoline to the original.</summary>
    private static void Install<T>(MethodBase method, GateCode.Gate gate, IntPtr custom) where T : Delegate
    {
        var target = MethodPointer(method);
        var stub = Reserve(gate.Code.Length);
        Marshal.Copy(gate.Code, 0, (IntPtr)stub, gate.Code.Length);
        if (gate.CustomSlot >= 0) *(IntPtr*)(stub + gate.CustomSlot) = custom;

        var hook = new NativeHook<T>(target, (IntPtr)stub);
        hook.Attach();
        if (hook.TrampolineHandle == IntPtr.Zero) throw new InvalidOperationException($"no trampoline for {method.DeclaringType?.Name}.{method.Name}");
        *(IntPtr*)(stub + gate.GameSlot) = hook.TrampolineHandle;
        FlushInstructionCache(GetCurrentProcess(), (IntPtr)stub, (UIntPtr)gate.Code.Length);
        KeepAlive.Add(hook);
    }

    private static IntPtr Emit(byte[] bytes)
    {
        var at = Reserve(bytes.Length);
        Marshal.Copy(bytes, 0, (IntPtr)at, bytes.Length);
        return (IntPtr)at;
    }

    private static byte* Reserve(int length)
    {
        _used = (_used + 15) & ~15;
        if (_used + length > PageSize) throw new InvalidOperationException("the native gates ran out of room");
        var at = _page + _used;
        _used += length;
        return at;
    }
}
