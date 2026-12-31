using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.InventoryLogic.Operations;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Keeps a search going when you switch between the tabs of the inventory. The game stops it because the panel with the container closes.</summary>
internal static class TabSearching
{
    private static readonly List<ActiveSearchContentOperation> Kept = new();
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static bool _patched;
    private static bool _reported;
    private static bool _keep;

    public static void Start(ManualLogSource log, ConfigEntry<bool> enabled)
    {
        _log = log;
        _enabled = enabled;
        _enabled.SettingChanged += (_, _) => Patch();
        Patch();
    }

    // Only hooks into the game once the option is on.
    private static void Patch()
    {
        if (_patched || !_enabled.Value)
        {
            return;
        }

        _patched = true;
        try
        {
            var harmony = new Harmony("com.vipe-exx2.restrictionremover.tabsearching");
            // First the one that ends what was kept, so that nothing is ever kept without it.
            Hook(harmony, typeof(InventoryScreen), nameof(InventoryScreen.Close), after: nameof(AfterScreenClose));
            Hook(harmony, typeof(ActiveSearchContentOperation), nameof(ActiveSearchContentOperation.Terminate), nameof(BeforeTerminate));
            Hook(harmony, typeof(SearchableView), nameof(SearchableView.Close), nameof(BeforeViewClose), nameof(AfterViewClose));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void Hook(Harmony harmony, Type type, string name, string before = null, string after = null)
    {
        var target = AccessTools.DeclaredMethod(type, name, Type.EmptyTypes) ?? throw new MissingMethodException(type.Name, name);
        var prefix = before == null ? null : new HarmonyMethod(typeof(TabSearching), before);
        var last = after == null ? null : new HarmonyMethod(typeof(TabSearching), after);
#if SPT5
        harmony.Patch(target, prefix, last);
#else
        // Also runs when the game's own code fails.
        harmony.Patch(target, prefix, finalizer: last);
#endif
    }

    private static void BeforeViewClose()
    {
        _keep = false;
        try
        {
            _keep = _enabled.Value && IsSwitchingTabs();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterViewClose() => _keep = false;

    // The game calls this for the search of a panel that closes.
    private static bool BeforeTerminate(ActiveSearchContentOperation __instance)
    {
        if (!_keep)
        {
            return true;
        }

        Kept.Add(__instance);
        return false;
    }

    // No panel may be left to stop it, for example with the map open.
    private static void AfterScreenClose()
    {
        _keep = false;
        foreach (var search in Kept)
        {
            try
            {
                if (!search.Terminated)
                {
                    search.Terminate();
                }
            }
            catch (Exception e)
            {
                Report(e);
            }
        }

        Kept.Clear();
    }

    private static bool IsSwitchingTabs()
    {
        var ui = MonoBehaviourSingleton<CommonUI>.Instance;
        return ui != null && ui.InventoryScreen != null && GetTabs(ui.InventoryScreen) is { _isChangingSelection: true };
    }

#if SPT5
    private static TabGroup GetTabs(InventoryScreen screen) => screen._tabs;
#else
    private static readonly AccessTools.FieldRef<InventoryScreen, TabGroup> Tabs = AccessTools.FieldRefAccess<InventoryScreen, TabGroup>("_tabs");

    private static TabGroup GetTabs(InventoryScreen screen) => Tabs(screen);
#endif

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Searching while switching tabs: " + e);
        }
    }
}
