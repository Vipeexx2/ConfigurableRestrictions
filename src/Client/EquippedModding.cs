using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.WeaponModding;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Lets you mod, rebuild and disassemble a weapon outside of a raid while you are wearing it.</summary>
internal static class EquippedModding
{
    // Why the game grays out the buttons. Any other reason, such as a missing workbench, still counts.
    private static readonly HashSet<string> Reasons = new HashSet<string>
    {
        "You can't edit equipped weapon",
        "You can't edit equipped armor",
        "You can't disassemble equipped item",
    };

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
        var harmony = new Harmony("com.vipe-exx2.restrictionremover.equippedmodding");
        // The buttons themselves.
        Hook(harmony, typeof(ItemContextInteractionsSwitcher), nameof(ItemContextInteractionsSwitcher.IsInteractive), after: nameof(AfterIsInteractive));
        // Vital parts on the modding screen and in the inspect window.
        Hook(harmony, typeof(ModdingScreenSlotView), nameof(ModdingScreenSlotView.Show), after: nameof(AfterShowSlot));
        Hook(harmony, typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.GetModLockedState), nameof(BeforeGetModLockedState), nameof(AfterGetModLockedState));
        // Which weapon a build may be put on.
        Hook(harmony, typeof(EditBuildScreen), nameof(EditBuildScreen.IsAcceptableItem), after: nameof(AfterIsAcceptableItem));
        // A build is put together piece by piece, so a receiver goes on before its barrel does.
        Hook(harmony, typeof(ItemManipulator), nameof(ItemManipulator.CheckMissingParts), after: nameof(AfterCheckMissingParts));
    }

    private static void Hook(Harmony harmony, Type type, string name, string before = null, string after = null) => Try(() =>
    {
        var target = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.Name, name);
        harmony.Patch(target, before == null ? null : new HarmonyMethod(typeof(EquippedModding), before), after == null ? null : new HarmonyMethod(typeof(EquippedModding), after));
    });

#pragma warning disable CS0618 // The game uses it for exactly these checks.
    private static bool Active => _enabled.Value && !InGameStatus.InRaid;
#pragma warning restore CS0618

    private static void AfterIsInteractive(EItemInfoButton __0, ref IResult __result)
    {
        if (!Active || (__0 != EItemInfoButton.Modding && __0 != EItemInfoButton.EditBuild && __0 != EItemInfoButton.Disassemble))
        {
            return;
        }

        try
        {
            if (__result != null && __result.Failed && Reasons.Contains(__result.Error))
            {
                __result = SuccessfulResult.New;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterShowSlot(ModdingScreenSlotView __instance)
    {
        if (Active)
        {
            Try(() =>
            {
                if (IsLocked(__instance))
                {
                    __instance.SetLockedStatus(false);
                }
            });
        }
    }

    // The window only uses this to see whether the weapon is equipped.
    private static void BeforeGetModLockedState(ItemSpecificationPanel __instance, ref InventoryEquipment __state)
    {
        if (Active)
        {
            __state = GetEquipment(__instance);
            SetEquipment(__instance, null);
        }
    }

    private static void AfterGetModLockedState(ItemSpecificationPanel __instance, InventoryEquipment __state)
    {
        if (__state != null)
        {
            SetEquipment(__instance, __state);
        }
    }

    private static void AfterIsAcceptableItem(EditBuildScreen __instance, Item __0, ref bool __result)
    {
        if (__result || __0 == null || !Active)
        {
            return;
        }

        try
        {
            __result = BodyOf(__instance)?.Id == __0.Id && __0.PinLockState != EItemPinLockState.Locked;
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // The game still refuses to equip a weapon that isn't complete.
    private static void AfterCheckMissingParts(ItemAddress __1, ref bool __result)
    {
        if (__result || !Active)
        {
            return;
        }

        try
        {
            __result = IsWeaponOrPart(__1?.Container?.ParentItem);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

#if SPT5
    private static bool IsWeaponOrPart(Item item) => item != null && (item.TryCast<Weapon>() != null || item.TryCast<Mod>() != null);

    private static bool IsLocked(ModdingScreenSlotView view) => view._locked;

    private static Item BodyOf(EditBuildScreen screen) => screen._itemBody;

    private static InventoryEquipment GetEquipment(ItemSpecificationPanel panel) => panel._equipment;

    private static void SetEquipment(ItemSpecificationPanel panel, InventoryEquipment equipment) => panel._equipment = equipment;
#else
    private static readonly AccessTools.FieldRef<ModdingScreenSlotView, bool> Locked = AccessTools.FieldRefAccess<ModdingScreenSlotView, bool>("_locked");
    private static readonly AccessTools.FieldRef<EditBuildScreen, Item> Body = AccessTools.FieldRefAccess<EditBuildScreen, Item>("_itemBody");
    private static readonly AccessTools.FieldRef<ItemSpecificationPanel, InventoryEquipment> Equipment = AccessTools.FieldRefAccess<ItemSpecificationPanel, InventoryEquipment>("_equipment");

    private static bool IsWeaponOrPart(Item item) => item is Weapon || item is Mod;

    private static bool IsLocked(ModdingScreenSlotView view) => Locked(view);

    private static Item BodyOf(EditBuildScreen screen) => Body(screen);

    private static InventoryEquipment GetEquipment(ItemSpecificationPanel panel) => Equipment(panel);

    private static void SetEquipment(ItemSpecificationPanel panel, InventoryEquipment equipment) => Equipment(panel) = equipment;
#endif

    private static void Try(Action action)
    {
        try
        {
            action();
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
            _log?.LogWarning("Modding equipped weapons: " + e);
        }
    }
}
