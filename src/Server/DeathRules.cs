using System.Reflection;
using HarmonyLib;
using Microsoft.Extensions.Logging;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Services.Commerce;

namespace RestrictionRemover;

/// <summary>What is lost on death besides the normal gear. Only does anything at the end of a raid.</summary>
internal sealed class DeathRules(LostOnDeathConfig settings, ILogger logger)
{
    private static volatile bool _dropSpecialSlots;
    private static bool _patched;

    private bool _secureContainerLost;

    public void Remember() => _secureContainerLost = settings.Equipment.SecuredContainer;

    public void Apply(ModConfig config)
    {
        settings.Equipment.SecuredContainer = _secureContainerLost || config.DropSecureContainerOnDeath;
        _dropSpecialSlots = config.DropSpecialSlotsOnDeath;
        // Only hooks into the server once an option needs it.
        if (!_patched && (config.DropSpecialSlotsOnDeath || config.RemoveSpecialSlotRestrictions))
        {
            _patched = true;
            Patch();
        }
    }

    private void Patch()
    {
        try
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var harmony = new Harmony("com.vipe-exx2.restrictionremover");
            harmony.Patch(typeof(InRaidHelper).GetMethod("GetInventoryItemsLostOnDeath", any), postfix: new HarmonyMethod(typeof(DeathRules), nameof(AfterLostItems)));
            harmony.Patch(typeof(InsuranceService).GetMethod("ItemCannotBeLostOnDeath", any), postfix: new HarmonyMethod(typeof(DeathRules), nameof(AfterCannotBeLost)));
        }
        catch (Exception e)
        {
            logger.LogError("[Configurable restrictions] Could not change what is lost from special slots: {Error}", e.Message);
        }
    }

    // SPT never looks at the special slots here, whatever its own setting says.
    // The head-mounted camera of SPT 5.0 is not an item in the inventory, so it always stays.
    private static void AfterLostItems(PmcData __0, ref IEnumerable<Item> __result)
    {
        if (_dropSpecialSlots && __0.Inventory?.Items is { } items)
        {
            __result = __result.Concat(items.Where(InSpecialSlot));
        }
    }

    // Insurance only pays for what is really lost, so this has to match the rule above.
    private static void AfterCannotBeLost(Item __0, IEnumerable<Item> __1, ref bool __result)
    {
        // SPT would also pay for what is inside a rig in a special slot, even though the rig is kept.
        if (InSpecialSlot(__0) || (!__result && !_dropSpecialSlots && IsInsideSpecialSlot(__0, __1)))
        {
            __result = !_dropSpecialSlots;
        }
    }

    private static bool InSpecialSlot(Item item) => item.SlotId?.StartsWith("SpecialSlot", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsInsideSpecialSlot(Item item, IEnumerable<Item> items)
    {
        // The lost item itself may no longer have its old parent, so the inventory comes first.
        var current = items.FirstOrDefault(i => i.Id == item.Id) ?? item;
        for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(current?.ParentId); depth++)
        {
            MongoId parent = current.ParentId;
            current = items.FirstOrDefault(i => i.Id == parent);
            if (current is not null && InSpecialSlot(current))
            {
                return true;
            }
        }

        return false;
    }
}
