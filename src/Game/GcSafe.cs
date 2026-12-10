using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace StageTourCustomSongs.Game;

/// <summary>
/// Keeps the game's garbage collector aware of references the mod stores in game memory.
/// <para>
/// The game collects garbage incrementally: a collection runs a little at a time across many frames, and memory it has
/// already looked at is only looked at again if the write that changed it went through the game's write barrier.
/// The interop layer uses that barrier for single fields but not for array elements or copied structs, so a name put
/// into an array during a collection (a venue load runs one) can be freed while the array still points at it, and the
/// game later reads garbage. Re-storing every slot through the barrier marks the object for another look.
/// </para>
/// </summary>
internal static unsafe class GcSafe
{
    public static T Touch<T>(T obj) where T : Il2CppObjectBase
    {
        var ptr = obj.Pointer;
        var size = (long)IL2CPP.il2cpp_object_get_size(ptr);
        for (long offset = 2 * IntPtr.Size; offset + IntPtr.Size <= size; offset += IntPtr.Size)
        {
            var slot = ptr + (nint)offset;
            IL2CPP.il2cpp_gc_wbarrier_set_field(ptr, slot, *(IntPtr*)slot);
        }

        return obj;
    }

    public static Il2CppStringArray Strings(params string[] values) => Touch(new Il2CppStringArray(values));
}
