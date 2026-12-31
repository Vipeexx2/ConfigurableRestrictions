using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Lets you swap the plates of armor you are wearing in a raid. Outside of raids the game already allows it.</summary>
internal static class EquippedPlates
{
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static bool _patched;
    private static bool _reported;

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
        var harmony = new Harmony("com.vipe-exx2.restrictionremover.equippedplates");
        // Putting a plate in. Being worn in a raid is the only thing this method checks.
        Hook(harmony, typeof(ArmorSlot), nameof(ArmorSlot.CanAcceptRaid), after: nameof(AfterCanAcceptRaid));
        // The lock on a plate in the inspect window, which also stops you from dragging it out.
        Hook(harmony, typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.GetModLockedState), nameof(BeforeGetModLockedState), nameof(AfterGetModLockedState));
    }

    private static void Hook(Harmony harmony, Type type, string name, string before = null, string after = null)
    {
        try
        {
            var target = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.Name, name);
            harmony.Patch(target, before == null ? null : new HarmonyMethod(typeof(EquippedPlates), before), new HarmonyMethod(typeof(EquippedPlates), after));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterCanAcceptRaid(ref bool __result) => __result |= _enabled.Value;

    // For a plate the window only uses this to see whether the armor is worn. Built-in armor stays locked.
    private static void BeforeGetModLockedState(ItemSpecificationPanel __instance, Slot __0, ref ItemController __state)
    {
        try
        {
            if (_enabled.Value && IsPlate(__0?.ContainedItem))
            {
                __state = GetController(__instance);
                SetController(__instance, null);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterGetModLockedState(ItemSpecificationPanel __instance, ItemController __state)
    {
        if (__state != null)
        {
            SetController(__instance, __state);
        }
    }

#if SPT5
    private static bool IsPlate(Item item) => item?.TryCast<ArmorPlate>() != null;

    private static ItemController GetController(ItemSpecificationPanel panel) => panel._itemController;

    private static void SetController(ItemSpecificationPanel panel, ItemController controller) => panel._itemController = controller;
#else
    private static readonly AccessTools.FieldRef<ItemSpecificationPanel, ItemController> Controller = AccessTools.FieldRefAccess<ItemSpecificationPanel, ItemController>("_itemController");

    private static bool IsPlate(Item item) => item is ArmorPlate;

    private static ItemController GetController(ItemSpecificationPanel panel) => Controller(panel);

    private static void SetController(ItemSpecificationPanel panel, ItemController controller) => Controller(panel) = controller;
#endif

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Swapping plates on worn armor: " + e);
        }
    }
}
