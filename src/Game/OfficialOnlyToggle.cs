using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppRebirthClient.Menu.MusicLibrary;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace StageTourCustomSongs.Game;

/// <summary>
/// "Official songs only" and "Playable by all players" on/off rows at the end of the music library's sort and filter menu. It is a copy of
/// the game's own filter toggle, so it looks and navigates like the rest of the menu (a navigable joins the
/// nearest navigation group above it when it wakes up).
/// </summary>
internal static class OfficialOnlyToggle
{
    public static void Add(SortingAndFilteringMenu menu)
    {
        AddRow(menu, "StageTourCustomSongs.OfficialOnly", "Official songs only", CustomSongsMod.OfficialOnly, CustomSongsMod.SetOfficialOnly);
        AddRow(menu, "StageTourCustomSongs.PlayableByEveryone", "Playable by all players", CustomSongsMod.PlayableByEveryoneOnly, CustomSongsMod.SetPlayableByEveryoneOnly);
    }

    private static void AddRow(SortingAndFilteringMenu menu, string name, string label, bool value, Func<bool, bool> set)
    {
        var anchor = menu._vocalsFilterButton ?? menu._fiveFretGuitarFilterButton;
        var prefab = menu._filterTogglePrefab;
        if (anchor is null || prefab is null) throw new InvalidOperationException("the menu has no filter rows to copy");

        var parent = anchor.transform.parent;
        if (parent.Find(name) is not null) return;

        var row = Object.Instantiate(prefab.gameObject, parent);
        row.name = name;
        row.transform.SetAsLastSibling();

        var filterToggle = row.GetComponent<FilterToggle>();
        var field = filterToggle._toggleField;
        var text = filterToggle._text;
        // The copied FilterToggle would apply a song filter that does not exist; the row is driven here instead.
        Object.DestroyImmediate(filterToggle);

        text.text = label;
        field.SetValueWithoutNotify(value);
        field.AddListener(DelegateSupport.ConvertDelegate<UnityAction<bool>>(new Action<bool>(on =>
        {
            try
            {
                if (set(on)) menu._musicLibrary?.RefreshSongList();
            }
            catch (Exception e)
            {
                CustomSongsMod.Log.Error("Could not change the song list: " + e);
            }
        })));
        row.SetActive(true);
    }
}

[HarmonyPatch(typeof(SortingAndFilteringMenu), nameof(SortingAndFilteringMenu.Awake))]
internal static class SortMenuPatch
{
    private static void Postfix(SortingAndFilteringMenu __instance)
    {
        try
        {
            OfficialOnlyToggle.Add(__instance);
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Warning("Could not add the song toggles to the sort menu: " + e.Message);
        }
    }
}
