using System.Reflection;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace RestrictionRemover;

/// <summary>What fits in containers, backpacks, special slots and the holster, and what can be dropped in a raid or insured.</summary>
internal sealed class StorageLimits(TemplateTable templates, GlobalTable globals)
{
    // The game walks through nested backpacks one inside the other, so there has to be some limit to keep it from crashing.
    private const double MaxNestedBackpacks = 100;

    private enum Kind
    {
        Other,
        SecureContainer,
        Container,
        Backpack,
        Vest,
        Pockets,
    }

    private enum SlotKind
    {
        Other,
        Special,
        Holster,
        Primary,
    }

    private sealed record GridOriginal(GridProperties Grid, Kind Kind, GridFilter[] Filters);

    private sealed record SlotOriginal(SlotProperties Slot, SlotKind Kind, SlotFilter[] Filters);

    private sealed record StorageOriginal(
        TemplateItemProperties Item, Kind Kind, bool? CanPutIntoDuringTheRaid, bool? ForbidMissingVitalParts, bool? ForbidNonEmptyContainers);

    private sealed record FlagOriginal(TemplateItemProperties Item, PropertyInfo Property, object? Before, object Removed);

    private sealed record LockedOriginal(TemplateItemProperties Item, EquipmentSlots[] Slots);

    // Set by name, because the two SPT versions store these with different types.
    private static readonly (string Name, object Removed)[] DropFlags =
    [
        ("IsUndiscardable", false), ("IsUnRemovable", false), ("DiscardingBlock", false), ("Unlootable", false), ("DiscardLimit", -1d),
    ];

    private static readonly (string Name, object Removed)[] InsuranceFlags = [("InsuranceDisabled", false), ("IsAlwaysAvailableForInsurance", true)];

    private static readonly HashSet<MongoId> FixedStorage =
    [
        BaseClasses.LOOT_CONTAINER, BaseClasses.RANDOM_LOOT_CONTAINER, BaseClasses.STASH, BaseClasses.HIDEOUT_AREA_CONTAINER,
        BaseClasses.STATIONARY_CONTAINER, BaseClasses.INVENTORY,
    ];

    private readonly List<GridOriginal> _grids = [];
    private readonly List<SlotOriginal> _slots = [];
    private readonly List<StorageOriginal> _storages = [];
    private readonly List<FlagOriginal> _dropFlags = [];
    private readonly List<FlagOriginal> _specialSlotOnly = [];
    private readonly List<FlagOriginal> _insuranceFlags = [];
    private readonly List<LockedOriginal> _lockedInRaid = [];
    private Dictionary<MongoId, Kind> _kinds = [];
    // The item groups above secure containers, cases and backpacks, with everything directly inside them.
    private Dictionary<MongoId, MongoId[]> _groups = [];
    private MongoId[] _containers = [];
    private MongoId[] _ordinaryItems = [];
    private RestrictionsInRaid[] _carryLimits = [];
    private double _maxNestedBackpacks;
    private bool _discardLimits;

    public void Remember()
    {
        var items = templates.Items;
        _kinds = items.Keys.ToDictionary(id => id, id => ReadKind(items, id));
        AddFromEquipmentSlots(items);
        AddUnusualCases(items);
        _groups = ReadGroups(items, _kinds);
        var split = Split(BaseClasses.ITEM).ToLookup(id => IsContainer(_kinds.GetValueOrDefault(id)));
        _containers = split[true].ToArray();
        _ordinaryItems = split[false].ToArray();
        foreach (var (id, item) in items)
        {
            if (item.Properties is not { } p)
            {
                continue;
            }

            var kind = _kinds[id];
            var grids = p.Grids?.Where(g => g.Properties is not null).Select(g => g.Properties!).ToArray() ?? [];
            if (kind != Kind.Other && grids.Length > 0)
            {
                _grids.AddRange(grids.Where(g => g.Filters?.Any() == true).Select(g => new GridOriginal(g, kind, g.Filters!.ToArray())));
                _storages.Add(new StorageOriginal(p, kind, p.CanPutIntoDuringTheRaid, p.ForbidMissingVitalParts, p.ForbidNonEmptyContainers));
            }

            foreach (var slot in p.Slots ?? [])
            {
                var slotKind = slot.Name switch
                {
                    "Holster" => SlotKind.Holster,
                    "FirstPrimaryWeapon" or "SecondPrimaryWeapon" => SlotKind.Primary,
                    { } name when name.StartsWith("SpecialSlot", StringComparison.Ordinal) => SlotKind.Special,
                    _ => SlotKind.Other,
                };
                if (slotKind != SlotKind.Other && slot.Properties?.Filters?.Any() == true)
                {
                    _slots.Add(new SlotOriginal(slot.Properties, slotKind, slot.Properties.Filters.ToArray()));
                }
            }

            RememberFlag(_specialSlotOnly, p, "IsSpecialSlotOnly", false);
            // Pockets are part of the character, so those always stay put.
            if (kind == Kind.Pockets)
            {
                continue;
            }

            // The client keeps whatever is in a secure container out as well.
            foreach (var (name, removed) in kind == Kind.SecureContainer || item.Type == "Node" ? [] : InsuranceFlags)
            {
                RememberFlag(_insuranceFlags, p, name, removed);
            }

            foreach (var (name, removed) in DropFlags)
            {
                RememberFlag(_dropFlags, p, name, removed);
            }

            if (p.CantRemoveFromSlotsDuringRaid?.Any() == true)
            {
                _lockedInRaid.Add(new LockedOriginal(p, p.CantRemoveFromSlotsDuringRaid.ToArray()));
            }
        }

        _maxNestedBackpacks = globals.Configuration.ItemsCommonSettings.MaxBackpackInserting;
        _discardLimits = globals.Configuration.DiscardLimitsEnabled;
        _carryLimits = globals.Configuration.RestrictionsInRaid;
    }

    // Lists are swapped for new ones instead of edited, because the server may be reading the old ones right now.
    public void Apply(ModConfig config)
    {
        foreach (var (grid, kind, filters) in _grids)
        {
            grid.Filters = AcceptsAll(kind, config)
                ? [new GridFilter { Filter = [BaseClasses.ITEM], ExcludedFilter = [] }]
                : filters.Select(f => f with
                {
                    Filter = kind == Kind.Container ? [.. f.Filter ?? [], .. AlsoAccepted(config)] : f.Filter,
                    ExcludedFilter = f.ExcludedFilter?.SelectMany(id => StillExcluded(id, kind, config)).ToHashSet(),
                }).ToArray();
        }

        foreach (var (item, kind, canPutInto, forbidParts, forbidFilled) in _storages)
        {
            var open = IsOpen(kind, config);
            item.CanPutIntoDuringTheRaid = open && canPutInto == false ? true : canPutInto;
            item.ForbidMissingVitalParts = open && forbidParts == true ? false : forbidParts;
            item.ForbidNonEmptyContainers = open && forbidFilled == true ? false : forbidFilled;
        }

        foreach (var (slot, kind, filters) in _slots)
        {
            slot.Filters = kind switch
            {
                SlotKind.Special when config.RemoveSpecialSlotRestrictions => [new SlotFilter { Filter = [BaseClasses.ITEM] }],
                SlotKind.Holster when config.RemoveHolsterRestrictions => WithAnyGun(filters),
                SlotKind.Primary when config.RemovePrimaryWeaponRestrictions => WithAnyGun(filters),
                _ => filters,
            };
        }

        SetFlags(_specialSlotOnly, config.RemoveSecureContainerRestrictions);
        SetFlags(_dropFlags, config.RemoveDropRestrictions);
        SetFlags(_insuranceFlags, config.RemoveInsuranceRestrictions);
        foreach (var (item, slots) in _lockedInRaid)
        {
            item.CantRemoveFromSlotsDuringRaid = config.RemoveDropRestrictions ? [] : slots;
        }

        globals.Configuration.DiscardLimitsEnabled = _discardLimits && !config.RemoveDropRestrictions;
        globals.Configuration.RestrictionsInRaid = config.RemoveCarryLimitRestrictions ? [] : _carryLimits;
        // Zero or less already means there is no limit.
        globals.Configuration.ItemsCommonSettings.MaxBackpackInserting =
            config.RemoveBackpackRestrictions && _maxNestedBackpacks > 0 ? Math.Max(_maxNestedBackpacks, MaxNestedBackpacks) : _maxNestedBackpacks;
    }

    // Melee weapons are not under WEAPON, so they stay out.
    private static SlotFilter[] WithAnyGun(SlotFilter[] filters) =>
        filters.Select(f => f with { Filter = [.. f.Filter ?? [], BaseClasses.WEAPON] }).ToArray();

    private static bool AcceptsAll(Kind kind, ModConfig config) => kind switch
    {
        Kind.SecureContainer => config.RemoveSecureContainerRestrictions,
        Kind.Container => config.RemoveContainerInContainerRestrictions && config.RemoveItemInContainerRestrictions,
        _ => false,
    };

    private static bool IsOpen(Kind kind, ModConfig config) => AcceptsAll(kind, config)
        || (kind == Kind.Container && (config.RemoveContainerInContainerRestrictions || config.RemoveItemInContainerRestrictions));

    // What a case takes on top of its normal items when only one of the two container options is on.
    private IEnumerable<MongoId> AlsoAccepted(ModConfig config) =>
        config.RemoveContainerInContainerRestrictions ? _containers : config.RemoveItemInContainerRestrictions ? _ordinaryItems : [];

    private static bool IsContainer(Kind kind) => kind is Kind.Container or Kind.SecureContainer;

    // Splits a group up until containers and all other items are apart.
    private IEnumerable<MongoId> Split(MongoId id) =>
        !IsContainer(_kinds.GetValueOrDefault(id)) && _groups.TryGetValue(id, out var children) ? children.SelectMany(Split) : [id];

    // Some storage excludes a whole group such as "everything searchable", which is then split up to let only the allowed part in.
    private IEnumerable<MongoId> StillExcluded(MongoId excluded, Kind storage, ModConfig config)
    {
        if (AllowAgain(excluded, storage, config))
        {
            return [];
        }

        return _groups.TryGetValue(excluded, out var children) && children.Any(id => ContainsAllowed(id, storage, config))
            ? children.SelectMany(id => StillExcluded(id, storage, config))
            : [excluded];
    }

    private bool ContainsAllowed(MongoId id, Kind storage, ModConfig config) =>
        AllowAgain(id, storage, config) || (_groups.TryGetValue(id, out var children) && children.Any(child => ContainsAllowed(child, storage, config)));

    private bool AllowAgain(MongoId excluded, Kind storage, ModConfig config) => _kinds.GetValueOrDefault(excluded) switch
    {
        // What goes in a secure container is only up to its own option.
        Kind.Container or Kind.SecureContainer => config.RemoveContainerInContainerRestrictions && storage != Kind.SecureContainer,
        Kind.Backpack when storage == Kind.Backpack => config.RemoveBackpackRestrictions,
        // Groups are split up first, because they have containers in them.
        _ => config.RemoveItemInContainerRestrictions && storage == Kind.Container && !_groups.ContainsKey(excluded),
    };

    private static void RememberFlag(List<FlagOriginal> list, TemplateItemProperties item, string name, object removed)
    {
        // A missing property means this SPT version does not have that limit.
        var property = typeof(TemplateItemProperties).GetProperty(name);
        var before = property?.GetValue(item);
        // A limit below zero already means there is none, and so does a missing value.
        if (property is not null && !Equals(before, removed) && before is not < 0d && (before is not null || removed is true))
        {
            list.Add(new FlagOriginal(item, property, before, removed));
        }
    }

    private static void SetFlags(List<FlagOriginal> list, bool remove)
    {
        foreach (var flag in list)
        {
            flag.Property.SetValue(flag.Item, remove ? flag.Removed : flag.Before);
        }
    }

    private static Kind ReadKind(Dictionary<MongoId, TemplateItem> items, MongoId id)
    {
        // Depth limit guards against a broken modded item whose parents form a loop.
        for (var depth = 0; depth < 32 && items.TryGetValue(id, out var item); depth++, id = item.Parent)
        {
            if (id == BaseClasses.MOB_CONTAINER) return Kind.SecureContainer;
            if (id == BaseClasses.SIMPLE_CONTAINER || id == BaseClasses.LOCKABLE_CONTAINER) return Kind.Container;
            if (id == BaseClasses.BACKPACK) return Kind.Backpack;
            if (id == BaseClasses.VEST) return Kind.Vest;
            if (id == BaseClasses.POCKETS) return Kind.Pockets;
        }

        return Kind.Other;
    }

    private static Dictionary<MongoId, MongoId[]> ReadGroups(Dictionary<MongoId, TemplateItem> items, Dictionary<MongoId, Kind> kinds)
    {
        var groups = new HashSet<MongoId>();
        // Also the groups of modded storage that sits somewhere unusual.
        var unusual = items.Values.Where(item => kinds[item.Id] is Kind.Container or Kind.SecureContainer or Kind.Backpack
            && kinds.GetValueOrDefault(item.Parent) == Kind.Other).Select(item => item.Id);
        foreach (var start in new[] { BaseClasses.MOB_CONTAINER, BaseClasses.SIMPLE_CONTAINER, BaseClasses.LOCKABLE_CONTAINER, BaseClasses.BACKPACK }.Concat(unusual).ToArray())
        {
            // Stops at a group that is already known, so a broken loop of parents can't hang it.
            for (var id = start; items.TryGetValue(id, out var item) && items.ContainsKey(item.Parent) && groups.Add(item.Parent); id = item.Parent)
            {
            }
        }

        return items.Values.Where(item => groups.Contains(item.Parent)).GroupBy(item => item.Parent, item => item.Id)
            .ToDictionary(group => group.Key, group => group.ToArray());
    }

    // Any other item with room inside is a case too, wherever a mod has put it. Lockers, stashes and loot boxes are not items you carry.
    private void AddUnusualCases(Dictionary<MongoId, TemplateItem> items)
    {
        foreach (var (id, item) in items)
        {
            if (_kinds[id] == Kind.Other && item.Type != "Node" && item.Properties?.Grids?.Any() == true && !IsFixedStorage(items, id))
            {
                _kinds[id] = Kind.Container;
            }
        }
    }

    private static bool IsFixedStorage(Dictionary<MongoId, TemplateItem> items, MongoId id)
    {
        for (var depth = 0; depth < 32 && items.TryGetValue(id, out var item); depth++, id = item.Parent)
        {
            if (FixedStorage.Contains(id)) return true;
        }

        return false;
    }

    // Lets custom storage with an unusual parent be recognised by the equipment slot it was made for.
    private void AddFromEquipmentSlots(Dictionary<MongoId, TemplateItem> items)
    {
        foreach (var slot in items.GetValueOrDefault(RestrictionRemoverMod.DefaultInventory)?.Properties?.Slots ?? [])
        {
            var kind = slot.Name switch
            {
                "SecuredContainer" => Kind.SecureContainer,
                "Backpack" => Kind.Backpack,
                "TacticalVest" => Kind.Vest,
                "Pockets" => Kind.Pockets,
                _ => Kind.Other,
            };
            foreach (var id in kind == Kind.Other ? [] : slot.Properties?.Filters?.SelectMany(f => f.Filter ?? []) ?? [])
            {
                if (_kinds.GetValueOrDefault(id) == Kind.Other && items.ContainsKey(id))
                {
                    _kinds[id] = kind;
                }
            }
        }
    }
}
