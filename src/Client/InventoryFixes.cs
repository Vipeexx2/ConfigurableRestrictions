using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Comfort.Common;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using EFT.UI.Insurance;
using HarmonyLib;
#if SPT5
using Prices = Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Collections.Generic.Dictionary<string, int>>;
#else
using Prices = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, int>>;
#endif

namespace RestrictionRemover.Client;

/// <summary>Keeps the secure container out of insurance, and special slots from showing what is inside a rig or backpack.</summary>
internal static class InventoryFixes
{
    // Far deeper than items can be nested, so a broken item can't hang the game.
    private const int MaxDepth = 256;

    private static readonly HashSet<string> Reported = new HashSet<string>();
    private static Harmony _harmony;
    private static ManualLogSource _log;

    public static void Start(ManualLogSource log, bool everythingInsurable)
    {
        _log = log;
        _harmony = new Harmony("com.vipe-exx2.restrictionremover.inventory");
        Patch(typeof(SearchableSlotView), nameof(SearchableSlotView.ShowContent), new[] { typeof(Item) }, prefix: nameof(BeforeShowContent));
        // Every way to insure something goes through these.
        Patch(typeof(InsuranceCompany), nameof(InsuranceCompany.ItemTypeAvailableForInsurance), new[] { typeof(Item) }, postfix: nameof(AfterItemCheck));
        Patch(typeof(InsuranceCompany), nameof(InsuranceCompany.ItemTypeAvailableForInsurance), new[] { typeof(InsuredItem) }, postfix: nameof(AfterInsuredItemCheck));
        Patch(typeof(ItemContextInteractionsSwitcher), nameof(ItemContextInteractionsSwitcher.IsInteractive), new[] { typeof(EItemInfoButton) }, postfix: nameof(AfterIsInteractive));
        if (everythingInsurable)
        {
            Patch(typeof(InsuranceCompany), nameof(InsuranceCompany.ProcessItem), new[] { typeof(Prices), typeof(InsuredItem) }, prefix: nameof(BeforeProcessItem));
        }
    }

    // One failed patch must not take the others down with it.
    private static void Patch(Type type, string name, Type[] parameters, string prefix = null, string postfix = null) => Try(() =>
    {
        var target = AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.Name, name);
        _harmony.Patch(target, prefix == null ? null : Hook(prefix), postfix == null ? null : Hook(postfix));
    });

    private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(InventoryFixes), name);

    // A special slot has the same view as the rig and backpack slots, so it would draw the inside of the item next to itself.
    // The item can still be opened in its own window.
    private static bool BeforeShowContent(SearchableSlotView __instance)
    {
        var show = true;
        Try(() => show = __instance.Slot?.IsSpecial != true);
        return show;
    }

    private static void AfterItemCheck(Item __0, ref bool __result) => __result = __result && !InSecureContainer(__0);

    private static void AfterInsuredItemCheck(InsuredItem __0, ref bool __result) => __result = __result && !InSecureContainer(__0?.Item);

    // SPT 5.0 has its own copy of the check above built into the right-click menu.
    private static void AfterIsInteractive(ItemContextInteractionsSwitcher __instance, EItemInfoButton __0, ref IResult __result)
    {
        if (__0 != EItemInfoButton.Insure || !InSecureContainer(__instance._item))
        {
            return;
        }

        var refused = new FailedResult("Item is not available for insurance", 0);
#if SPT5
        __result = refused.Cast<IResult>();
#else
        __result = refused;
#endif
    }

    // The game silently skips items that cost nothing to insure, and some items have no price at all.
    private static void BeforeProcessItem(Prices __0, InsuredItem __1) => Try(() =>
    {
        if (__0 == null || __1?.Item?.Template?.IsAlwaysAvailableForInsurance != true)
        {
            return;
        }

        foreach (var trader in __0)
        {
            if (trader.Value.TryGetValue(__1.TemplateId, out var price) && price == 0)
            {
                trader.Value[__1.TemplateId] = 1;
            }
        }
    });

    /// <summary>Whether an item is a secure container or anywhere inside one, worn or not.</summary>
    internal static bool InSecureContainer(Item item)
    {
        var found = false;
        Try(() =>
        {
            for (var depth = 0; item != null && depth < MaxDepth; depth++)
            {
                if (IsSecureContainer(item))
                {
                    found = true;
                    return;
                }

                var container = item.CurrentAddress?.Container;
                if (IsSecureSlot(container))
                {
                    found = true;
                    return;
                }

                var parent = container?.ParentItem;
                // The outermost item is its own parent.
                item = parent == null || parent.Id == item.Id ? null : parent;
            }
        });
        return found;
    }

#if SPT5
    private static bool IsSecureContainer(Item item) => item.TryCast<MobContainer>() != null;

    private static bool IsSecureSlot(IContainer container) => container?.TryCast<Slot>()?.ID == "SecuredContainer";
#else
    private static bool IsSecureContainer(Item item) => item is MobContainer;

    private static bool IsSecureSlot(IContainer container) => (container as Slot)?.ID == "SecuredContainer";
#endif

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            var problem = e.ToString();
            if (Reported.Count < 20 && Reported.Add(problem))
            {
                _log?.LogWarning("Inventory fixes: " + problem);
            }
        }
    }
}
