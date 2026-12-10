using System;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StageTourCustomSongs.Game;

/// <summary>
/// A small spinner and progress line in the bottom-right corner while the song folders are searched,
/// then a short summary when the search ends. Drawn on its own overlay canvas; it never takes input.
/// </summary>
internal static class ScanIndicator
{
    private const float SummarySeconds = 5f;

    private static GameObject? _root;
    private static RectTransform? _spinner;
    private static TextMeshProUGUI? _text;
    private static float _hideAt = -1f;
    private static bool _gaveUp;

    /// <summary>Shows the search's progress; call every frame while it runs.</summary>
    public static void Progress(int processed, int found)
    {
        if (!Ensure()) return;
        _hideAt = -1f;
        _spinner!.gameObject.SetActive(true);
        _spinner.localEulerAngles = new Vector3(0f, 0f, -Time.unscaledTime * 270f % 360f);
        _text!.text = found == 0
            ? "Finding custom songs..."
            : $"Loading custom songs  {processed:N0} / {found:N0}";
    }

    /// <summary>Shows a one-line result for a few seconds, then removes the indicator.</summary>
    public static void Finished(string message)
    {
        if (!Ensure()) return;
        _spinner!.gameObject.SetActive(false);
        _text!.text = message;
        _hideAt = Time.unscaledTime + SummarySeconds;
    }

    /// <summary>Removes the summary once its time is up; call every frame.</summary>
    public static void Tick()
    {
        if (_root is null || _hideAt < 0f || Time.unscaledTime < _hideAt) return;
        Object.Destroy(_root);
        _root = null;
        _spinner = null;
        _text = null;
        _hideAt = -1f;
    }

    /// <summary>Builds the overlay on first use. False when the game has no font loaded yet, or building it failed once.</summary>
    private static bool Ensure()
    {
        if (_root is not null) return true;
        if (_gaveUp) return false;
        try
        {
            var font = Object.FindAnyObjectByType<TextMeshProUGUI>()?.font ?? TMP_Settings.defaultFontAsset;
            if (font is null) return false;

            _root = new GameObject("StageTourCustomSongs.ScanIndicator");
            Object.DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var panel = Child("Panel", _root.transform);
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(1f, 0f);
            panel.anchoredPosition = new Vector2(-36f, 36f);
            panel.sizeDelta = new Vector2(470f, 60f);
            var background = panel.gameObject.AddComponent<Image>();
            background.color = new Color(0f, 0f, 0f, 0.7f);
            background.raycastTarget = false;

            _spinner = Child("Spinner", panel);
            _spinner.anchorMin = _spinner.anchorMax = new Vector2(0f, 0.5f);
            _spinner.pivot = new Vector2(0.5f, 0.5f);
            _spinner.anchoredPosition = new Vector2(30f, 0f);
            _spinner.sizeDelta = new Vector2(20f, 20f);
            var square = _spinner.gameObject.AddComponent<Image>();
            square.color = new Color(1f, 0.8f, 0.25f, 1f);
            square.raycastTarget = false;

            var label = Child("Text", panel);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(58f, 0f);
            label.offsetMax = new Vector2(-16f, 0f);
            _text = label.gameObject.AddComponent<TextMeshProUGUI>();
            _text.font = font;
            _text.fontSize = 24f;
            _text.color = Color.white;
            _text.alignment = TextAlignmentOptions.MidlineLeft;
            _text.enableWordWrapping = false;
            _text.raycastTarget = false;
            return true;
        }
        catch (Exception e)
        {
            _gaveUp = true;
            CustomSongsMod.Log.Warning("Could not show the song search indicator: " + e.Message);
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
}
