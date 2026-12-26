using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Lets you take any part off a weapon in a raid, and put it back. Weapons someone is using keep the normal rules.</summary>
internal static class RaidModding
{
    // Far deeper than weapon parts go, so a broken item can't hang the game.
    private const int MaxDepth = 256;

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
        var harmony = new Harmony("com.vipe-exx2.restrictionremover.raidmodding");
        // Every move and swap, the last check before a move is carried out, dropping a part onto a weapon, and the "Raid lock" label.
        Hook(harmony, typeof(ItemManipulator), nameof(ItemManipulator.MovePathCheck), new[] { typeof(Item), typeof(ItemAddress), typeof(ItemController) }, nameof(BeforeMovePathCheck));
        Hook(harmony, typeof(Mod), nameof(Mod.CanBeMoved), new[] { typeof(IContainer) }, nameof(BeforeCanBeMoved));
        Hook(harmony, typeof(CompoundItem), nameof(CompoundItem.Apply), new[] { typeof(ItemController), typeof(Item), typeof(int), typeof(bool) }, nameof(BeforeApply));
        Hook(harmony, typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.GetModLockedState), new[] { typeof(Slot) }, nameof(BeforeGetModLockedState));
    }

    private static void Hook(Harmony harmony, Type type, string name, Type[] parameters, string before)
    {
        try
        {
            var target = AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.Name, name);
            var after = new HarmonyMethod(typeof(RaidModding), nameof(After));
#if SPT5
            harmony.Patch(target, new HarmonyMethod(typeof(RaidModding), before), after);
#else
            harmony.Patch(target, new HarmonyMethod(typeof(RaidModding), before), finalizer: after);
#endif
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

#pragma warning disable CS0618 // The game uses it for exactly these checks.
    private static bool Active => _enabled.Value && InGameStatus.InRaid;
#pragma warning restore CS0618

    private static void BeforeMovePathCheck(Item __0, ItemAddress __1, ref Unlocked __state)
    {
        if (Active)
        {
            __state = Unlock(__0, AsSlot(__0?.CurrentAddress?.Container), AsSlot(__1?.Container));
        }
    }

    private static void BeforeCanBeMoved(Mod __instance, IContainer __0, ref Unlocked __state)
    {
        if (Active)
        {
            __state = Unlock(__instance, AsSlot(__0));
        }
    }

    private static void BeforeGetModLockedState(Slot __0, ref Unlocked __state)
    {
        if (Active)
        {
            __state = Unlock(__0?.ContainedItem, __0);
        }
    }

    // The game looks for a free slot in the whole weapon here.
    private static void BeforeApply(CompoundItem __instance, Item __1, ref Unlocked __state)
    {
        if (!Active || AsMod(__1) == null)
        {
            return;
        }

        try
        {
            __state = Unlock(__1, SlotsOf(__instance));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void After(Unlocked __state) => __state?.Restore();

    // The locks are part of the weapon and of the kind of part, so they are only lifted while the game checks this one move.
    private static Unlocked Unlock(Item part, params Slot[] slots)
    {
        var unlocked = new Unlocked();
        try
        {
            var any = false;
            var all = true;
            foreach (var slot in slots)
            {
                if (slot == null)
                {
                    continue;
                }

                var allowed = MayChange(slot);
                any |= allowed;
                all &= allowed;
                if (allowed && slot.Required)
                {
                    unlocked.Slots.Add(slot);
                    SetRequired(slot, false);
                }
            }

            var template = any && all ? TemplateOf(part) : null;
            if (template != null && !template.RaidModdable)
            {
                unlocked.Template = template;
                template.RaidModdable = true;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }

        return unlocked;
    }

    /// <summary>Whether a slot is part of a weapon or loose weapon part that nobody alive is using.</summary>
    internal static bool MayChange(Slot slot)
    {
        if (slot.IsSpecial)
        {
            return true;
        }

        var item = slot.ParentItem;
        for (var depth = 0; item != null && depth < MaxDepth; depth++)
        {
            var weapon = IsWeapon(item);
            if (!weapon && AsMod(item) == null)
            {
                return false;
            }

            var outer = AsSlot(item.CurrentAddress?.Container);
            var parent = outer?.ParentItem;
            if (parent != null && (IsWeapon(parent) || AsMod(parent) != null))
            {
                item = parent;
                continue;
            }

            // Parts on a helmet and such are not weapon parts.
            return weapon ? !InUse(item, parent) : outer == null;
        }

        return false;
    }

    private static bool InUse(Item weapon, Item wornBy)
    {
        var world = Singleton<GameWorld>.Instance;
        if (world == null)
        {
            return true;
        }

        if (IsUsing(world.MainPlayer, weapon, wornBy))
        {
            return true;
        }

        foreach (var player in world.AllAlivePlayersList)
        {
            if (IsUsing(player, weapon, wornBy))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUsing(Player player, Item weapon, Item wornBy) => player != null
        && ((wornBy != null && player.InventoryController?.Inventory?.Equipment?.Id == wornBy.Id) || player.HandsController?.Item?.Id == weapon.Id);

#if SPT5
    private static Slot AsSlot(IContainer container) => container?.TryCast<Slot>();

    private static Mod AsMod(Item item) => item?.TryCast<Mod>();

    private static bool IsWeapon(Item item) => item.TryCast<Weapon>() != null;

    private static ModTemplate TemplateOf(Item item) => item?.Template?.TryCast<ModTemplate>();

    private static void SetRequired(Slot slot, bool required) => slot.Required = required;

    private static Slot[] SlotsOf(CompoundItem item)
    {
        var slots = new List<Slot>();
        var all = item.AllSlots.GetEnumerator();
        var steps = all.Cast<Il2CppSystem.Collections.IEnumerator>();
        while (steps.MoveNext())
        {
            slots.Add(all.Current);
        }

        return slots.ToArray();
    }
#else
    private static Slot AsSlot(IContainer container) => container as Slot;

    private static Mod AsMod(Item item) => item as Mod;

    private static bool IsWeapon(Item item) => item is Weapon;

    private static ModTemplate TemplateOf(Item item) => item?.Template as ModTemplate;

    private static readonly AccessTools.FieldRef<Slot, bool> Required = AccessTools.FieldRefAccess<Slot, bool>("Required");

    private static void SetRequired(Slot slot, bool required) => Required(slot) = required;

    private static Slot[] SlotsOf(CompoundItem item) => System.Linq.Enumerable.ToArray(item.AllSlots);
#endif

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Stripping weapons in a raid: " + e);
        }
    }

    internal sealed class Unlocked
    {
        public readonly List<Slot> Slots = new List<Slot>();
        public ModTemplate Template;

        public void Restore()
        {
            foreach (var slot in Slots)
            {
                SetRequired(slot, true);
            }

            if (Template != null)
            {
                Template.RaidModdable = false;
            }
        }
    }
}
