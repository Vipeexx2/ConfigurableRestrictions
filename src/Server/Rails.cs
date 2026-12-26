using System.Reflection;
using HarmonyLib;
using Microsoft.Extensions.Logging;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Servers;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace RestrictionRemover;

/// <summary>
/// Lets scopes go on Picatinny rails made for lasers, and the other way around. Only the copy of the items that is sent to the game
/// is different, so the weapons of bots and traders stay normal.
/// </summary>
internal sealed class Rails(TemplateTable templates, HttpResponseUtil http, ILogger logger)
{
    private const string ScopeSlot = "mod_scope";
    private const string LaserSlot = "mod_tactical";

    // Parts that clamp straight onto a Picatinny rail. A slot that takes one of them is such a rail, and not a dovetail or scope ring.
    private static readonly HashSet<MongoId> OnScopeRails =
    [
        new("58491f3324597764bc48fa02"), // EOTech XPS3-0
        new("570fd721d2720bc5458b4596"), // Trijicon MRS
        new("57ae0171245977343c27bfcf"), // PK-06
        new("577d128124597739d65d0e56"), // Burris FastFire mount
        new("5649a2464bdc2d91118b45a8"), // 45 degree offset mount
    ];

    private static readonly HashSet<MongoId> OnLaserRails =
    [
        new("544909bb4bdc2d6f028b4577"), // AN/PEQ-15
        new("5c06595c0db834001a66af6c"), // LA-5B/PEQ
        new("5c5952732e2216398b5abda2"), // Perst-3
        new("56def37dd2720bec348b456a"), // SureFire X400
        new("5a7b483fe899ef0016170d15"), // SureFire XC1
        new("5649a2464bdc2d91118b45a8"), // 45 degree offset mount
    ];

    private static volatile Rails? _active;
    private static bool _patched;

    public void Apply(ModConfig config)
    {
        _active = config.RemoveRailRestrictions ? this : null;
        // Only hooks into the server once the option is on.
        if (_patched || !config.RemoveRailRestrictions)
        {
            return;
        }

        _patched = true;
        try
        {
            new Harmony("com.vipe-exx2.restrictionremover.rails").Patch(
                typeof(DataCallbacks).GetMethod(nameof(DataCallbacks.GetTemplateItems)), postfix: new HarmonyMethod(typeof(Rails), nameof(AfterGetTemplateItems)));
        }
        catch (Exception e)
        {
            logger.LogError("[Configurable restrictions] Could not change what fits on rails: {Error}", e.Message);
        }
    }

    private static void AfterGetTemplateItems(ref ValueTask<StreamedJsonBody> __result)
    {
        if (_active?.Answer() is { } answer)
        {
            __result = new ValueTask<StreamedJsonBody>(answer);
        }
    }

    private StreamedJsonBody? Answer()
    {
        try
        {
            return http.GetStreamedBody(WithSharedRails(templates.Items));
        }
        catch (Exception e)
        {
            logger.LogError("[Configurable restrictions] Could not change what fits on rails: {Error}", e.Message);
            return null;
        }
    }

    /// <summary>A copy of the items in which Picatinny rails for scopes and for lasers take both. The given items are not changed.</summary>
    internal static Dictionary<MongoId, TemplateItem> WithSharedRails(Dictionary<MongoId, TemplateItem> items)
    {
        var scopes = PartsOn(items, ScopeSlot, OnScopeRails, id => IsScope(items, id));
        var lasers = PartsOn(items, LaserSlot, OnLaserRails, id => IsLaser(items, id));
        var result = new Dictionary<MongoId, TemplateItem>(items);
        foreach (var (id, item) in items)
        {
            if (item.Properties?.Slots?.ToArray() is not { Length: > 0 } slots)
            {
                continue;
            }

            var changed = false;
            for (var i = 0; i < slots.Length; i++)
            {
                var added = IsRail(slots[i], ScopeSlot, OnScopeRails) ? lasers : IsRail(slots[i], LaserSlot, OnLaserRails) ? scopes : null;
                if (added is not null)
                {
                    changed = true;
                    slots[i] = With(slots[i], added);
                }
            }

            if (changed)
            {
                result[id] = item with { Properties = item.Properties with { Slots = slots } };
            }
        }

        return result;
    }

    private static Slot With(Slot slot, HashSet<MongoId> added) => slot with
    {
        Properties = slot.Properties! with
        {
            // The game wants a part to pass every list, so it has to be added to each of them.
            Filters = slot.Properties.Filters!.Select(f => f.Filter is { Count: > 0 } ? f with { Filter = [.. f.Filter, .. added] } : f).ToArray(),
        },
    };

    // Leaves out parts that mostly go on something else, such as a dovetail sight that one odd slot takes as well.
    private static HashSet<MongoId> PartsOn(Dictionary<MongoId, TemplateItem> items, string slotName, HashSet<MongoId> railParts, Func<MongoId, bool> wanted)
    {
        var counts = new Dictionary<MongoId, (int Rails, int Others)>();
        foreach (var slot in items.Values.SelectMany(item => item.Properties?.Slots ?? []).Where(slot => IsNamed(slot, slotName)))
        {
            var rail = IsRail(slot, slotName, railParts);
            foreach (var id in Accepted(slot).Distinct())
            {
                var (rails, others) = counts.GetValueOrDefault(id);
                counts[id] = rail ? (rails + 1, others) : (rails, others + 1);
            }
        }

        return counts.Where(c => c.Value.Rails > c.Value.Others && wanted(c.Key)).Select(c => c.Key).ToHashSet();
    }

    private static bool IsNamed(Slot slot, string name) => slot.Name?.StartsWith(name, StringComparison.Ordinal) == true;

    private static bool IsRail(Slot slot, string name, HashSet<MongoId> railParts) => IsNamed(slot, name) && Accepted(slot).Any(railParts.Contains);

    private static IEnumerable<MongoId> Accepted(Slot slot) => slot.Properties?.Filters?.SelectMany(f => f.Filter ?? []) ?? [];

    private static bool IsScope(Dictionary<MongoId, TemplateItem> items, MongoId id) => IsA(items, id, BaseClasses.SIGHTS)
        ? !IsA(items, id, BaseClasses.IRON_SIGHT)
        : IsA(items, id, BaseClasses.MOUNT) && SlotsOf(items, id).Any(slot => IsNamed(slot, ScopeSlot));

    private static bool IsLaser(Dictionary<MongoId, TemplateItem> items, MongoId id) =>
        IsA(items, id, BaseClasses.TACTICAL_COMBO) || IsA(items, id, BaseClasses.FLASHLIGHT) || IsA(items, id, BaseClasses.LIGHT_LASER)
        // Rings that hold a flashlight.
        || (IsA(items, id, BaseClasses.MOUNT) && SlotsOf(items, id) is { Length: > 0 } slots
            && slots.All(slot => IsNamed(slot, LaserSlot) || IsNamed(slot, "mod_flashlight")));

    private static Slot[] SlotsOf(Dictionary<MongoId, TemplateItem> items, MongoId id) => items.GetValueOrDefault(id)?.Properties?.Slots?.ToArray() ?? [];

    private static bool IsA(Dictionary<MongoId, TemplateItem> items, MongoId id, MongoId group)
    {
        // Depth limit guards against a broken modded item whose parents form a loop.
        for (var depth = 0; depth < 32 && items.TryGetValue(id, out var item); depth++, id = item.Parent)
        {
            if (id == group)
            {
                return true;
            }
        }

        return false;
    }
}
