using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppRebirthClient.Common.Input;
using Il2CppRebirthClient.Common.Menu;
using Il2CppRebirthClient.Menu.MusicLibrary;
using UnityEngine.InputSystem;

namespace StageTourCustomSongs.Game;

/// <summary>MenuManager's IMenuInputHandler.OnMenuInput(int playerIndex, ref MenuInput input): this, index, input pointer, method.</summary>
internal delegate void MenuInputCall(IntPtr self, int playerIndex, IntPtr input, IntPtr method);

/// <summary>
/// Song list navigation, as in YARG: hold orange and scroll up or down to jump to the previous or next section
/// (the letter, artist, genre... the list is sorted by). A tap of orange still does the game's own orange action
/// (showing the next instrument's difficulties), on release, since only then is it known that no jump followed.
/// Also keeps keys typed into the search bar from moving the menus.
/// <para>
/// Every menu input passes through MenuManager.OnMenuInput, which is hooked natively: its arguments are all pointers
/// (the input struct by reference), so none of Il2CppInterop's struct passing is involved.
/// </para>
/// </summary>
internal static unsafe class LibraryNavigation
{
    private static readonly MenuInputCall Hook = OnMenuInput;
    private static MenuInputCall? _original;
    private static int _controlOffset, _actionOffset, _stateOffset;
    private static bool _reported;

    private static readonly HashSet<int> OrangeDown = new();
    private static readonly HashSet<int> OrangeUsed = new();

    private static (IntPtr List, int Count, IntPtr First, IntPtr Last) _startsKey;
    private static List<int> _starts = new();

    public static void Install()
    {
        _controlOffset = FieldOffset("Control");
        _actionOffset = FieldOffset("Action");
        _stateOffset = FieldOffset("State");
        var method = typeof(MenuManager).GetMethod(nameof(MenuManager.RebirthClient_Common_Input_IMenuInputHandler_OnMenuInput))
                     ?? throw new MissingMethodException("MenuManager.OnMenuInput");
        _original = NativeGate.Detour(method, Hook);
    }

    /// <summary>A MenuInput field's offset in the struct itself (IL2CPP counts offsets from a boxed copy's header).</summary>
    private static int FieldOffset(string name)
    {
        var field = typeof(MenuInput).GetField("NativeFieldInfoPtr_" + name, BindingFlags.NonPublic | BindingFlags.Static)
                    ?? throw new MissingFieldException("MenuInput", name);
        return (int)IL2CPP.il2cpp_field_get_offset((IntPtr)field.GetValue(null)!) - 2 * IntPtr.Size;
    }

    private static void OnMenuInput(IntPtr self, int playerIndex, IntPtr input, IntPtr method)
    {
        try
        {
            if (Intercept(self, playerIndex, input, method)) return;
        }
        catch (Exception e)
        {
            if (!_reported)
            {
                _reported = true;
                CustomSongsMod.Log.Error("Song list navigation failed; the game's own handling continues: " + e);
            }
        }

        _original!(self, playerIndex, input, method);
    }

    /// <summary>True when the input is used up here and the game should not see it.</summary>
    private static bool Intercept(IntPtr self, int playerIndex, IntPtr input, IntPtr method)
    {
        var action = (MenuAction)(*(byte*)(input + _actionOffset));
        var state = (MenuInputState)(*(int*)(input + _stateOffset));

        if (SearchBar.IsTyping && FromKeyboard(*(IntPtr*)(input + _controlOffset))) return true;

        var list = SearchBar.FocusedSongList();
        if (list is null)
        {
            OrangeDown.Remove(playerIndex);
            return false;
        }

        if (action == MenuAction.Orange)
        {
            switch (state)
            {
                case MenuInputState.Press:
                    OrangeDown.Add(playerIndex);
                    OrangeUsed.Remove(playerIndex);
                    return true;
                case MenuInputState.Hold:
                case MenuInputState.Repeat:
                    return OrangeDown.Contains(playerIndex);
                case MenuInputState.Release:
                    if (!OrangeDown.Remove(playerIndex)) return false;
                    if (!OrangeUsed.Remove(playerIndex))
                    {
                        // A plain tap: give the game the press it was held back from, then let the release through.
                        *(int*)(input + _stateOffset) = (int)MenuInputState.Press;
                        _original!(self, playerIndex, input, method);
                        *(int*)(input + _stateOffset) = (int)MenuInputState.Release;
                    }

                    return false;
            }
        }

        if (OrangeDown.Contains(playerIndex) && action is MenuAction.Up or MenuAction.Down &&
            state is MenuInputState.Press or MenuInputState.Repeat)
        {
            OrangeUsed.Add(playerIndex);
            JumpSection(list, action == MenuAction.Down ? 1 : -1);
            return true;
        }

        return false;
    }

    private static bool FromKeyboard(IntPtr control)
    {
        if (control == IntPtr.Zero) return false;
        var keyboard = Keyboard.current;
        return keyboard is not null && new InputControl(control).device?.Pointer == keyboard.Pointer;
    }

    /// <summary>Selects the first song of the next section, or going up, the start of this section or the one before.</summary>
    private static void JumpSection(SongList list, int direction)
    {
        var group = list.NavGroup;
        var starts = SectionStarts(list);
        if (group is null || starts.Count == 0) return;

        var current = group.SelectedElement;
        var at = starts.BinarySearch(current);
        int target;
        if (direction > 0)
        {
            var next = at >= 0 ? at + 1 : ~at;
            if (next >= starts.Count) return;
            target = starts[next];
        }
        else
        {
            var previous = at >= 0 ? at - 1 : ~at - 1;
            if (previous < 0) return;
            target = starts[previous];
        }

        group.SelectElement(target, true, SelectionOrigin.Navigation);
    }

    /// <summary>The index of the first song under each section header, worked out again whenever the list changes.</summary>
    private static List<int> SectionStarts(SongList list)
    {
        var count = list.RebirthClient_Common_Menu_IDynamicNavProvider_GetItemCount();
        if (count == 0) return _starts = new List<int>();
        var key = (list.Pointer, count, Prefab(list, 0), Prefab(list, count - 1));
        if (key == _startsKey) return _starts;

        var prefabs = new IntPtr[count];
        for (var i = 0; i < count; i++) prefabs[i] = Prefab(list, i);
        var song = list._songPrefab?.Pointer ?? IntPtr.Zero;

        // Sections first; a list without them (some sorts) falls back to its subcategories.
        var starts = Starts(prefabs, list._sectionPrefab?.Pointer ?? IntPtr.Zero, song);
        if (starts.Count == 0) starts = Starts(prefabs, list._subCategoryPrefab?.Pointer ?? IntPtr.Zero, song);
        _startsKey = key;
        return _starts = starts;
    }

    private static List<int> Starts(IntPtr[] prefabs, IntPtr header, IntPtr song)
    {
        var starts = new List<int>();
        if (header == IntPtr.Zero || song == IntPtr.Zero) return starts;
        var underHeader = false;
        for (var i = 0; i < prefabs.Length; i++)
        {
            if (prefabs[i] == header) underHeader = true;
            else if (underHeader && prefabs[i] == song)
            {
                starts.Add(i);
                underHeader = false;
            }
        }

        return starts;
    }

    private static IntPtr Prefab(SongList list, int index) =>
        list.RebirthClient_Common_Menu_IDynamicNavProvider_GetPrefabAt(index)?.Pointer ?? IntPtr.Zero;
}
