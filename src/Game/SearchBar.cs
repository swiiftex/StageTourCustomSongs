using System;
using Il2CppRebirthClient.Menu.MusicLibrary;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StageTourCustomSongs.Game;

/// <summary>
/// A search bar over the top of the music library's song list. Ctrl+F (or F3, or a click on the bar) starts typing;
/// the list shows matching songs as you type, using the game's own song search (title and artist).
/// Enter keeps the results and goes back to the list; Escape clears the search.
/// While typing, the keyboard does not move the menus (see <see cref="LibraryNavigation"/>).
/// </summary>
internal static class SearchBar
{
    private const float SearchDelay = 0.15f;
    private const float BarHeight = 46f, Margin = 8f;

    private static MusicLibrary? _library;
    private static SongList? _list;
    private static Canvas? _listCanvas;
    private static float _nextFind;

    private static GameObject? _root;
    private static RectTransform? _bar;
    private static TextMeshProUGUI? _label;
    private static bool _gaveUp, _reported, _placementLogged;

    private static string _text = string.Empty;
    private static bool _typing, _waitForKeysUp;
    private static string? _applied;
    private static IntPtr _appliedList;
    private static float _applyAt = -1f;
    private static float _nextBackspace;

    /// <summary>True while keys typed belong to the search bar (and for as long as any of them is still held after).</summary>
    public static bool IsTyping => _typing || _waitForKeysUp;

    /// <summary>The music library's song list when it is open and the menu focus is on it, otherwise null.</summary>
    public static SongList? FocusedSongList()
    {
        var list = _list;
        if (!Alive(list) || !Alive(_library) || !_library!.isActiveAndEnabled || !list!.isActiveAndEnabled) return null;
        var group = list.NavGroup;
        var focused = group?.NavManager?.FocusedNavGroup;
        return group is not null && focused is not null && focused.Pointer == group.Pointer ? list : null;
    }

    /// <summary>The game rebuilt the list (a new sort or song list): run the search again on the new list.</summary>
    public static void ListRefreshed(MusicLibrary library)
    {
        if (_text.Length > 0 && library._songList is { } list) Apply(list);
    }

    /// <summary>Call every frame.</summary>
    public static void Tick()
    {
        try
        {
            Update();
        }
        catch (Exception e)
        {
            _typing = false;
            _waitForKeysUp = false;
            if (_root is not null) _root.SetActive(false);
            if (!_reported)
            {
                _reported = true;
                CustomSongsMod.Log.Error("The song search bar failed: " + e);
            }
        }
    }

    private static void Update()
    {
        var keyboard = Keyboard.current;
        if (_waitForKeysUp && (keyboard is null || !keyboard.anyKey.isPressed)) _waitForKeysUp = false;

        FindLibrary();
        var list = FocusedSongList();
        var open = Alive(_list) && Alive(_library) && _library!.isActiveAndEnabled && _list!.isActiveAndEnabled;
        if (!open)
        {
            StopTyping();
            if (_root is not null) _root.SetActive(false);
            return;
        }

        // A different list than the one searched (the library was rebuilt): search it too.
        if (_text.Length > 0 && _list!.Pointer != _appliedList && _applyAt < 0f) _applyAt = Time.unscaledTime;

        if (list is not null || _typing)
        {
            if (!Ensure()) return;
            _root!.SetActive(true);
            Place(_list!);
            if (keyboard is not null) ReadKeys(keyboard);
        }
        else if (_root is not null) _root.SetActive(false);

        if (_applyAt >= 0f && Time.unscaledTime >= _applyAt) Apply(_list!);
        if (_label is not null) _label.text = LabelText();
    }

    private static void FindLibrary()
    {
        if (Alive(_library) && _library!.isActiveAndEnabled) return;
        if (Time.unscaledTime < _nextFind) return;
        _nextFind = Time.unscaledTime + 0.5f;
        _library = Object.FindAnyObjectByType<MusicLibrary>();
        _list = Alive(_library) ? _library!._songList : null;
        _listCanvas = null;
    }

    private static void ReadKeys(Keyboard keyboard)
    {
        var ctrl = keyboard.ctrlKey.isPressed;
        if (!_typing)
        {
            if ((ctrl && keyboard.fKey.wasPressedThisFrame) || keyboard.f3Key.wasPressedThisFrame || ClickedBar()) StartTyping();
            return;
        }

        if (ClickedOutside() || keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
        {
            if (_applyAt >= 0f) Apply(_list!);
            StopTyping();
            return;
        }

        if (keyboard.escapeKey.wasPressedThisFrame)
        {
            SetText(string.Empty);
            Apply(_list!);
            StopTyping();
            return;
        }

        var backspace = keyboard.backspaceKey;
        if (backspace.wasPressedThisFrame || (backspace.isPressed && Time.unscaledTime >= _nextBackspace))
        {
            _nextBackspace = Time.unscaledTime + (backspace.wasPressedThisFrame ? 0.45f : 0.04f);
            if (_text.Length > 0) SetText(ctrl ? string.Empty : _text[..^1]);
        }

        if (ctrl) return;
        for (var key = Key.Space; key <= Key.Digit0; key++) Type(keyboard, key);
        for (var key = Key.Numpad0; key <= Key.Numpad9; key++) Type(keyboard, key);
    }

    private static void Type(Keyboard keyboard, Key key)
    {
        if (key is Key.Enter or Key.Tab or Key.Backquote) return;
        var control = keyboard[key];
        if (control is null || !control.wasPressedThisFrame) return;

        char c;
        if (key == Key.Space) c = ' ';
        else if (key is >= Key.Numpad0 and <= Key.Numpad9) c = (char)('0' + (key - Key.Numpad0));
        else
        {
            var name = control.displayName;
            if (string.IsNullOrEmpty(name) || name.Length != 1) return;
            c = char.ToLowerInvariant(name[0]);
        }

        if (_text.Length < 60) SetText(_text + c);
    }

    private static void SetText(string text)
    {
        if (text == _text) return;
        _text = text;
        _applyAt = Time.unscaledTime + SearchDelay;
    }

    private static void Apply(SongList list)
    {
        _applyAt = -1f;
        var search = _text.Trim();
        if (search == _applied && list.Pointer == _appliedList) return;
        list.Search(search);
        _applied = search;
        _appliedList = list.Pointer;
    }

    private static void StartTyping()
    {
        _typing = true;
        _waitForKeysUp = false;
    }

    private static void StopTyping()
    {
        if (!_typing) return;
        _typing = false;
        _waitForKeysUp = true;
    }

    private static string LabelText()
    {
        var caret = _typing && Time.unscaledTime % 1f < 0.55f ? "<color=#FFCC40>|</color>" : " ";
        if (_text.Length > 0) return "<color=#FFCC40>Search:</color>  " + Escape(_text) + caret;
        return _typing
            ? "<color=#FFCC40>Search:</color>  " + caret + "<color=#8C8C8C>type a song or artist, Enter to finish, Esc to clear</color>"
            : "<color=#8C8C8C>Search songs (Ctrl+F)    Hold orange and scroll to skip sections</color>";
    }

    private static string Escape(string text) => text.Replace("<", "<​");

    // ---- Drawing ----

    /// <summary>Puts the bar just above the song list, or over its top edge when there is no room above.</summary>
    private static void Place(SongList list)
    {
        var rect = list.transform.TryCast<RectTransform>();
        if (rect is null) return;
        if (!Alive(_listCanvas)) _listCanvas = list.GetComponentInParent<Canvas>()?.rootCanvas;

        var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
        rect.GetWorldCorners(corners);
        var camera = _listCanvas is not null && _listCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? _listCanvas.worldCamera : null;
        Vector2 Screen(Vector3 world) => camera is null ? new Vector2(world.x, world.y) : (Vector2)camera.WorldToScreenPoint(world);
        Vector2 bottomLeft = Screen(corners[0]), topRight = Screen(corners[2]);

        var scale = UnityEngine.Screen.height / 1080f;
        var height = BarHeight * scale;
        var left = Mathf.Clamp(bottomLeft.x, 0f, UnityEngine.Screen.width - 200f * scale);
        var width = Mathf.Clamp(topRight.x - bottomLeft.x, 420f * scale, UnityEngine.Screen.width - left);
        var top = Mathf.Min(topRight.y, UnityEngine.Screen.height);
        var y = top + Margin * scale + height <= UnityEngine.Screen.height ? top + Margin * scale : top - height;

        _bar!.anchoredPosition = new Vector2(left, y);
        _bar.sizeDelta = new Vector2(width, height);
        _label!.fontSize = 22f * scale;

        if (!_placementLogged)
        {
            _placementLogged = true;
            CustomSongsMod.Log.Msg($"Search bar placed at {left:0},{y:0} size {width:0}x{height:0}; song list on screen {bottomLeft} to {topRight} ({UnityEngine.Screen.width}x{UnityEngine.Screen.height}).");
        }
    }

    private static bool ClickedBar() => Clicked(out var inside) && inside;

    private static bool ClickedOutside() => Clicked(out var inside) && !inside;

    private static bool Clicked(out bool insideBar)
    {
        insideBar = false;
        var mouse = Mouse.current;
        if (mouse is null || _bar is null || !mouse.leftButton.wasPressedThisFrame) return false;
        var at = mouse.position.ReadValue();
        var origin = _bar.anchoredPosition;
        var size = _bar.sizeDelta;
        insideBar = at.x >= origin.x && at.x <= origin.x + size.x && at.y >= origin.y && at.y <= origin.y + size.y;
        return true;
    }

    /// <summary>Builds the bar on first use, on its own overlay canvas laid out in screen pixels.</summary>
    private static bool Ensure()
    {
        if (_root is not null) return true;
        if (_gaveUp) return false;
        try
        {
            var font = Object.FindAnyObjectByType<TextMeshProUGUI>()?.font ?? TMP_Settings.defaultFontAsset;
            if (font is null) return false;

            _root = new GameObject("StageTourCustomSongs.SearchBar");
            Object.DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 31000;

            _bar = Child("Bar", _root.transform);
            _bar.anchorMin = _bar.anchorMax = _bar.pivot = Vector2.zero;
            var background = _bar.gameObject.AddComponent<Image>();
            background.color = new Color(0.05f, 0.05f, 0.07f, 0.85f);
            background.raycastTarget = false;

            var label = Child("Text", _bar);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(16f, 0f);
            label.offsetMax = new Vector2(-16f, 0f);
            _label = label.gameObject.AddComponent<TextMeshProUGUI>();
            _label.font = font;
            _label.richText = true;
            _label.color = Color.white;
            _label.alignment = TextAlignmentOptions.MidlineLeft;
            _label.enableWordWrapping = false;
            _label.overflowMode = TextOverflowModes.Ellipsis;
            _label.raycastTarget = false;
            return true;
        }
        catch (Exception e)
        {
            _gaveUp = true;
            CustomSongsMod.Log.Warning("Could not show the song search bar: " + e.Message);
            if (_root is not null) Object.Destroy(_root);
            _root = null;
            return false;
        }
    }

    private static RectTransform Child(string name, Transform parent)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        return go.AddComponent<RectTransform>();
    }

    private static bool Alive(Object? obj) => obj is not null && !obj.WasCollected && obj != null;
}
