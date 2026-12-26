using HarmonyLib;
using Microsoft.Extensions.Logging;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.HttpResponse;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Servers;

namespace RestrictionRemover;

/// <summary>
/// Lets scopes, lasers, flashlights and foregrips share all Picatinny rails. Only the copy of the items that is sent to the game is
/// different, so the weapons of bots and traders stay normal.
/// </summary>
internal sealed class Rails(ILogger logger)
{
    // A kind of rail: what its slots are called, parts that clamp straight onto Picatinny, and which parts of that slot may go elsewhere.
    // A slot that takes one of the marker parts is a Picatinny rail, and not a dovetail, scope ring or M-LOK slot.
    private sealed record Kind(string SlotName, HashSet<MongoId> Markers, Func<Dictionary<MongoId, TemplateItem>, MongoId, bool> Shares);

    private static readonly Kind[] Kinds =
    [
        new("mod_scope",
        [
            new("58491f3324597764bc48fa02"), // EOTech XPS3-0
            new("570fd721d2720bc5458b4596"), // Trijicon MRS
            new("57ae0171245977343c27bfcf"), // PK-06
            new("577d128124597739d65d0e56"), // Burris FastFire mount
            new("5649a2464bdc2d91118b45a8"), // 45 degree offset mount
        ], IsScope),
        new("mod_tactical",
        [
            new("544909bb4bdc2d6f028b4577"), // AN/PEQ-15
            new("5c06595c0db834001a66af6c"), // LA-5B/PEQ
            new("5c5952732e2216398b5abda2"), // Perst-3
            new("56def37dd2720bec348b456a"), // SureFire X400
            new("5a7b483fe899ef0016170d15"), // SureFire XC1
            new("5649a2464bdc2d91118b45a8"), // 45 degree offset mount
        ], IsLaser),
        new("mod_foregrip",
        [
            new("5c87ca002e221600114cb150"), // KAC vertical grip
            new("5c1bc5612e221602b5429350"), // RK-1
            new("59f8a37386f7747af3328f06"), // Fortis Shift
            new("558032614bdc2de7118b4585"), // MK46K
        ], (items, id) => IsA(items, id, BaseClasses.FOREGRIP)),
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
            // Goes last, so that changes other mods make to the answer are kept.
            new Harmony("com.vipe-exx2.restrictionremover.rails").Patch(
                typeof(DataCallbacks).GetMethod(nameof(DataCallbacks.GetTemplateItems)),
                postfix: new HarmonyMethod(typeof(Rails), nameof(AfterGetTemplateItems)) { priority = Priority.Last });
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterGetTemplateItems(ref ValueTask<StreamedJsonBody> __result)
    {
        if (_active is { } rails)
        {
            __result = rails.Change(__result);
        }
    }

    private async ValueTask<StreamedJsonBody> Change(ValueTask<StreamedJsonBody> normal)
    {
        var body = await normal;
        try
        {
            if (body.Payload is GetBodyResponseData<Dictionary<MongoId, TemplateItem>> { Data: { } items } answer)
            {
                return new StreamedJsonBody(answer with { Data = WithSharedRails(items) });
            }

            logger.LogWarning("[Configurable restrictions] Another mod changed how items are sent to the game, so the Picatinny rails option does nothing.");
        }
        catch (Exception e)
        {
            Report(e);
        }

        return body;
    }

    private void Report(Exception e) => logger.LogError("[Configurable restrictions] Could not change what fits on rails: {Error}", e.Message);

    /// <summary>A copy of the items in which all Picatinny rails take the same parts. The given items are not changed.</summary>
    internal static Dictionary<MongoId, TemplateItem> WithSharedRails(Dictionary<MongoId, TemplateItem> items)
    {
        var parts = Kinds.Select(kind => PartsOn(items, kind)).ToArray();
        // What each kind of rail gets: the parts of all the other kinds.
        var added = Kinds.Select((_, own) => parts.Where((_, other) => other != own).SelectMany(p => p).ToHashSet()).ToArray();
        var result = new Dictionary<MongoId, TemplateItem>(items);
        foreach (var (id, item) in items)
        {
            if (item?.Properties?.Slots?.ToArray() is not { Length: > 0 } slots)
            {
                continue;
            }

            var changed = false;
            for (var i = 0; i < slots.Length; i++)
            {
                var kind = Array.FindIndex(Kinds, k => IsRail(slots[i], k));
                if (kind >= 0)
                {
                    changed = true;
                    slots[i] = With(slots[i], added[kind]);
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
            Filters = slot.Properties.Filters!.Select(f => f?.Filter is { Count: > 0 } ? f with { Filter = [.. f.Filter, .. added] } : f!).ToArray(),
        },
    };

    // Leaves out parts that mostly go on something else, such as a dovetail sight that one odd slot takes as well.
    private static HashSet<MongoId> PartsOn(Dictionary<MongoId, TemplateItem> items, Kind kind)
    {
        var counts = new Dictionary<MongoId, (int Rails, int Others)>();
        foreach (var slot in items.Values.SelectMany(item => item?.Properties?.Slots ?? []).Where(slot => IsNamed(slot, kind.SlotName)))
        {
            var rail = IsRail(slot, kind);
            foreach (var id in Accepted(slot).Distinct())
            {
                var (rails, others) = counts.GetValueOrDefault(id);
                counts[id] = rail ? (rails + 1, others) : (rails, others + 1);
            }
        }

        return counts.Where(c => c.Value.Rails > c.Value.Others && kind.Shares(items, c.Key)).Select(c => c.Key).ToHashSet();
    }

    private static bool IsNamed(Slot? slot, string name) => slot?.Name?.StartsWith(name, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsRail(Slot? slot, Kind kind) => IsNamed(slot, kind.SlotName) && Accepted(slot!).Any(kind.Markers.Contains);

    private static IEnumerable<MongoId> Accepted(Slot slot) => slot.Properties?.Filters?.SelectMany(f => f?.Filter ?? []) ?? [];

    private static bool IsScope(Dictionary<MongoId, TemplateItem> items, MongoId id) => IsA(items, id, BaseClasses.SIGHTS)
        ? !IsA(items, id, BaseClasses.IRON_SIGHT)
        : IsA(items, id, BaseClasses.MOUNT) && SlotsOf(items, id).Any(slot => IsNamed(slot, "mod_scope"));

    private static bool IsLaser(Dictionary<MongoId, TemplateItem> items, MongoId id) =>
        IsA(items, id, BaseClasses.TACTICAL_COMBO) || IsA(items, id, BaseClasses.FLASHLIGHT) || IsA(items, id, BaseClasses.LIGHT_LASER)
        // Rings that hold a flashlight.
        || (IsA(items, id, BaseClasses.MOUNT) && SlotsOf(items, id) is { Length: > 0 } slots
            && slots.All(slot => IsNamed(slot, "mod_tactical") || IsNamed(slot, "mod_flashlight")));

    private static Slot[] SlotsOf(Dictionary<MongoId, TemplateItem> items, MongoId id) => items.GetValueOrDefault(id)?.Properties?.Slots?.ToArray() ?? [];

    private static bool IsA(Dictionary<MongoId, TemplateItem> items, MongoId id, MongoId group)
    {
        // Depth limit guards against a broken modded item whose parents form a loop.
        for (var depth = 0; depth < 32 && items.TryGetValue(id, out var item) && item is not null; depth++, id = item.Parent)
        {
            if (id == group)
            {
                return true;
            }
        }

        return false;
    }
}
