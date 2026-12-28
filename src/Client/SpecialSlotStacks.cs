using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using Diz.LanguageExtensions;
using EFT.InventoryLogic;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Lets special slots hold a full stack, such as ammo or money. The game itself only puts single items in slots.</summary>
internal static class SpecialSlotStacks
{
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static bool _reported;

    // Hooked in even while the option is off, because a stack that is already in a special slot could not be loaded otherwise.
    public static void Start(ManualLogSource log, ConfigEntry<bool> enabled)
    {
        _log = log;
        _enabled = enabled;
        try
        {
            new Harmony("com.vipe-exx2.restrictionremover.stacks").Patch(
                AccessTools.Method(typeof(Slot), nameof(Slot.AddInternal), new[] { typeof(Item), typeof(bool), typeof(bool), typeof(bool) }),
                new HarmonyMethod(typeof(SpecialSlotStacks), nameof(BeforeAdd)), new HarmonyMethod(typeof(SpecialSlotStacks), nameof(AfterAdd)));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // The slot refuses anything but a count of one, so that is what it gets to see while it decides.
    private static void BeforeAdd(Slot __instance, Item __0, bool __1, ref int __state)
    {
        try
        {
            // Loading a character ignores restrictions.
            var allowed = __1 || _enabled.Value;
            if (allowed && __0 != null && __0.StackObjectsCount > 1 && __instance.IsSpecial)
            {
                __state = __0.StackObjectsCount;
                __0.StackObjectsCount = 1;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterAdd(Item __0, int __state, OperationResult<ContainerAddResult> __result)
    {
        if (__state == 0)
        {
            return;
        }

        try
        {
            __0.StackObjectsCount = __state;
            // Moving an item is called off if the slot did not take all of it.
            if (__result.Succeeded && __result.Value != null)
            {
                __result.Value._itemsCount = __state;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Stacks in special slots: " + e);
        }
    }
}
