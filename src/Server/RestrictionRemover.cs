using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace RestrictionRemover;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.vipe-exx2.restrictionremover";
    public string Name { get; init; } = "Configurable restrictions";
    public string Author { get; init; } = "Vipe_Exx2";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("2.0.0");
#if SPT5
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
#else
    public SemanticVersioning.Range SptVersion { get; init; } = new("~4.1.7");
#endif
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
}

public record ModConfig : IRequestData
{
    public bool RemoveHeadwearRestrictions { get; init; } = true;
    public bool RemoveFaceCoverRestrictions { get; init; } = true;
    public bool RemoveEyewearRestrictions { get; init; } = true;
    public bool RemoveHeadsetRestrictions { get; init; } = true;
    public bool RemoveBodyArmorRestrictions { get; init; }
    public bool RemoveWeaponPartRestrictions { get; init; }
    public bool RemoveRailRestrictions { get; init; }
    public bool RemoveSecureContainerRestrictions { get; init; }
    public bool RemoveContainerInContainerRestrictions { get; init; }
    public bool RemoveItemInContainerRestrictions { get; init; }
    public bool RemoveBackpackRestrictions { get; init; }
    public bool RemoveSpecialSlotRestrictions { get; init; }
    public bool RemoveHolsterRestrictions { get; init; }
    public bool RemovePrimaryWeaponRestrictions { get; init; }
    public bool RemoveDropRestrictions { get; init; }
    public bool RemoveCarryLimitRestrictions { get; init; }
    public bool RemoveInsuranceRestrictions { get; init; }
    public bool RemoveWeightRestrictions { get; init; }
    public bool RemoveInertiaRestrictions { get; init; }
    public bool RemoveFoundInRaidRestrictions { get; init; }
    public bool RemoveRaidModdingRestrictions { get; init; }
    public bool RemoveEquippedModdingRestrictions { get; init; }
    /// <summary>From 0, the normal game, to 100, every direction.</summary>
    [JsonConverter(typeof(PercentConverter))]
    public int RemoveFreeLookRestrictions { get; init; }
    public bool RemoveFieldOfViewRestrictions { get; init; } = true;
    public bool RemoveAimZoomRestrictions { get; init; }
    public bool RemovePurchaseLimitRestrictions { get; init; }
    public bool RemoveFleaItemRestrictions { get; init; }
    public bool RemoveFleaLevelRestrictions { get; init; }
    public bool DropSecureContainerOnDeath { get; init; }
    public bool DropSpecialSlotsOnDeath { get; init; }
}

/// <summary>Reads a slider. It also takes the true and false that it used to be before it became a slider.</summary>
public class PercentConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => 100,
        JsonTokenType.False => 0,
        JsonTokenType.Number => (int)Math.Clamp(reader.GetDouble(), 0, 100),
        _ => throw new JsonException("Expected a number from 0 to 100."),
    };

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

[Flags]
public enum Category
{
    None = 0,
    Headwear = 1,
    FaceCover = 2,
    Eyewear = 4,
    Headset = 8,
    BodyArmor = 16,
    WeaponPart = 32,
}

// Runs last, so it has the final say over what other mods set and also covers the items they add.
[Injectable(InjectionType.Singleton, TypePriority = int.MaxValue)]
public class RestrictionRemoverMod(TemplateTable templates, GlobalTable globals, TradersTable traders, LostOnDeathConfig lostOnDeath, QuestConfig quests, SaveServer saves, Flea flea, ILogger<RestrictionRemoverMod> logger) : IOnLoad
{
    internal static readonly MongoId DefaultInventory = new("55d7217a4bdc2d86028b456d");

    private const Category Gear =
        Category.Headwear | Category.FaceCover | Category.Eyewear | Category.Headset | Category.BodyArmor;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed record Original(
        TemplateItem Item, Category Category, MongoId[] Conflicts,
        bool? Headwear, bool? FaceCover, bool? Eyewear, bool? Earpiece, bool? ArmorVest, bool? Folding, bool? Collapsible);

    private readonly Lock _lock = new();
    private readonly List<Original> _originals = [];
    private readonly StorageLimits _storage = new(templates, globals);
    private readonly WeightAndTraders _weightAndTraders = new(globals, traders);
    private readonly InertiaRules _inertia = new(globals);
    private readonly QuestItems _questItems = new(templates, quests, saves);
    private readonly DeathRules _death = new(lostOnDeath, logger);
    private readonly Rails _rails = new(logger);
    private bool _remembered;
    private Dictionary<MongoId, Category> _categories = [];

    public ModConfig Config { get; private set; } = new();

    private static string ConfigPath =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "config.json");

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            try
            {
                Config = ReadConfig();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                logger.LogError("[Configurable restrictions] Could not read config.json, so nothing was changed: {Error}", e.Message);
                Config = new ModConfig
                {
                    RemoveHeadwearRestrictions = false, RemoveFaceCoverRestrictions = false, RemoveEyewearRestrictions = false, RemoveHeadsetRestrictions = false,
                    RemoveFieldOfViewRestrictions = false,
                };
                return Task.CompletedTask;
            }

            Apply();
        }

        return Task.CompletedTask;
    }

    private static ModConfig ReadConfig() => JsonSerializer.Deserialize<ModConfig>(File.ReadAllText(ConfigPath), JsonOptions) ?? new ModConfig();

    internal void PrepareFlea()
    {
        lock (_lock)
        {
            try
            {
                flea.ApplyRules(ReadConfig());
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                // Reported when the rest loads.
            }
        }
    }

    /// <summary>Called when a setting is changed in the F12 menu.</summary>
    public void Change(ModConfig config)
    {
        lock (_lock)
        {
            if (config == Config)
            {
                return;
            }

            Config = config;
            Apply();
            try
            {
                ConfigFile.Save(ConfigPath, config);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogError("[Configurable restrictions] Could not save config.json: {Error}", e.Message);
            }
        }
    }

    // Keeps what the game and other mods set, so an option can be switched off again.
    private void Remember()
    {
        var items = templates.Items;
        var slots = ReadEquipmentSlots(items);
        _categories = items.Keys.ToDictionary(id => id, id => Categorize(items, slots, id));
        _originals.Clear();
        foreach (var (id, item) in items)
        {
            if (item.Properties is not { } p)
            {
                continue;
            }

            var blocksAny = p.BlocksHeadwear == true || p.BlocksFaceCover == true || p.BlocksEyewear == true || p.BlocksEarpiece == true
                || p.BlocksArmorVest == true || p.BlocksFolding == true || p.BlocksCollapsible == true;
            if (blocksAny || p.ConflictingItems is { Count: > 0 })
            {
                _originals.Add(new Original(
                    item, _categories[id], p.ConflictingItems?.ToArray() ?? [], p.BlocksHeadwear, p.BlocksFaceCover, p.BlocksEyewear,
                    p.BlocksEarpiece, p.BlocksArmorVest, p.BlocksFolding, p.BlocksCollapsible));
            }
        }

        _storage.Remember();
        _weightAndTraders.Remember();
        _death.Remember();
    }

    private void Apply()
    {
        var active = ActiveOptions(Config);
        if (!_remembered)
        {
            // With everything off there is nothing to look through or change.
            if (active.Length == 0)
            {
                logger.LogInformation("[Configurable restrictions] Every option is false, nothing changed.");
                return;
            }

            Remember();
            _remembered = true;
        }

        var enabled = Enabled(Config);
        int blocks = 0, conflicts = 0;
        foreach (var original in _originals)
        {
            blocks += ApplyBlocks(original, enabled);
            if (original.Conflicts.Length == 0)
            {
                continue;
            }

            // Swapped for a new set instead of edited, because the server may be reading the old one right now.
            var kept = original.Conflicts
                .Where(other => !ShouldRemoveConflict(original.Category, _categories.GetValueOrDefault(other), enabled))
                .ToHashSet();
            conflicts += original.Conflicts.Length - kept.Count;
            original.Item.Properties!.ConflictingItems = kept;
        }

        _storage.Apply(Config);
        _weightAndTraders.Apply(Config);
        _inertia.Apply(Config);
        _questItems.Apply(Config);
        _death.Apply(Config);
        flea.Apply(Config);
        _rails.Apply(Config);
        if (active.Length == 0)
        {
            logger.LogInformation("[Configurable restrictions] Every option is false, nothing changed.");
            return;
        }

        logger.LogInformation(
            "[Configurable restrictions] Active: {Enabled}. Removed {Blocks} slot blocks and {Conflicts} item conflicts.",
            string.Join(", ", active), blocks, conflicts);
    }

    private static string[] ActiveOptions(ModConfig config) => typeof(ModConfig).GetProperties()
        .Where(p => p.GetValue(config) is true or > 0)
        .Select(p => p.Name.StartsWith("Remove") ? p.Name["Remove".Length..^"Restrictions".Length] : p.Name)
        .ToArray();

    private static Category Enabled(ModConfig config) =>
        (config.RemoveHeadwearRestrictions ? Category.Headwear : 0)
        | (config.RemoveFaceCoverRestrictions ? Category.FaceCover : 0)
        | (config.RemoveEyewearRestrictions ? Category.Eyewear : 0)
        | (config.RemoveHeadsetRestrictions ? Category.Headset : 0)
        | (config.RemoveBodyArmorRestrictions ? Category.BodyArmor : 0)
        | (config.RemoveWeaponPartRestrictions ? Category.WeaponPart : 0);

    // Lets custom gear with an unusual parent be recognised by the equipment slot it was made for.
    private static Dictionary<MongoId, Category> ReadEquipmentSlots(Dictionary<MongoId, TemplateItem> items)
    {
        var result = new Dictionary<MongoId, Category>();
        foreach (var slot in items.GetValueOrDefault(DefaultInventory)?.Properties?.Slots ?? [])
        {
            var category = slot.Name switch
            {
                "Headwear" => Category.Headwear,
                "Eyewear" => Category.Eyewear,
                "Earpiece" => Category.Headset,
                "ArmorVest" or "TacticalVest" => Category.BodyArmor,
                // Also matches added slots such as DualFaceCover's FaceCover2.
                { } name when name.StartsWith("FaceCover", StringComparison.Ordinal) => Category.FaceCover,
                _ => Category.None,
            };
            if (category == Category.None)
            {
                continue;
            }

            foreach (var id in slot.Properties?.Filters?.SelectMany(f => f.Filter ?? []) ?? [])
            {
                result.TryAdd(id, category);
            }
        }

        return result;
    }

    private static Category Categorize(Dictionary<MongoId, TemplateItem> items, Dictionary<MongoId, Category> slots, MongoId id)
    {
        var underArmoredEquipment = false;
        // Depth limit guards against a broken modded item whose parents form a loop.
        for (var depth = 0; depth < 32 && items.TryGetValue(id, out var item); depth++, id = item.Parent)
        {
            if (slots.TryGetValue(id, out var category)) return category;
            if (id == BaseClasses.HEADWEAR) return Category.Headwear;
            if (id == BaseClasses.FACE_COVER) return Category.FaceCover;
            if (id == BaseClasses.VISORS) return Category.Eyewear;
            if (id == BaseClasses.HEADPHONES) return Category.Headset;
            if (id == BaseClasses.ARMOR || id == BaseClasses.VEST) return Category.BodyArmor;
            if (id == BaseClasses.MOD || id == BaseClasses.WEAPON) return Category.WeaponPart;
            if (id == BaseClasses.ARMORED_EQUIPMENT) underArmoredEquipment = true;
        }

        // What is left under ArmoredEquipment is helmet attachments: face shields, ear covers, mandibles.
        return underArmoredEquipment ? Category.Headwear : Category.None;
    }

    private static bool ShouldRemoveConflict(Category own, Category other, Category enabled)
    {
        if (((own | other) & enabled & Gear) != 0)
        {
            return true;
        }

        return enabled.HasFlag(Category.WeaponPart) && own == Category.WeaponPart && other == Category.WeaponPart;
    }

    private static int ApplyBlocks(Original original, Category enabled)
    {
        var props = original.Item.Properties!;
        // An enabled category neither blocks other slots nor has its own slot blocked.
        var ownEnabled = (original.Category & enabled & Gear) != 0;
        var count = 0;
        props.BlocksHeadwear = Value(original.Headwear, Category.Headwear, "Headwear");
        props.BlocksFaceCover = Value(original.FaceCover, Category.FaceCover, "FaceCover");
        props.BlocksEyewear = Value(original.Eyewear, Category.Eyewear, "Eyewear");
        props.BlocksEarpiece = Value(original.Earpiece, Category.Headset, "Earpiece");
        props.BlocksArmorVest = Value(original.ArmorVest, Category.BodyArmor, "ArmorVest");
        props.BlocksFolding = Value(original.Folding, Category.WeaponPart, "Folding");
        props.BlocksCollapsible = Value(original.Collapsible, Category.WeaponPart, "Collapsible");
        return count;

        bool? Value(bool? before, Category slot, string name)
        {
            if (before != true)
            {
                return before;
            }

            var remove = (enabled & slot) != 0 || (ownEnabled && slot != Category.WeaponPart);
            count += remove ? 1 : 0;
            // The server keeps a second copy of these flags for building bots.
            if (original.Item.Blocks.ContainsKey(name))
            {
                original.Item.Blocks[name] = !remove;
            }

            return !remove;
        }
    }
}

/// <summary>Lets the client plugin show and change the settings in the F12 menu.</summary>
[Injectable]
public class RestrictionRemoverRouter(JsonUtil jsonUtil, RestrictionRemoverMod mod) : StaticRouter(jsonUtil,
[
    new RouteAction<EmptyRequestData>("/restrictionremover/get", (_, _, _, _, _) => new ValueTask<string>(JsonSerializer.Serialize(mod.Config))),
    new RouteAction<ModConfig>("/restrictionremover/set", (_, config, _, _, _) =>
    {
        mod.Change(config);
        return new ValueTask<string>(JsonSerializer.Serialize(mod.Config));
    }),
]);

internal static class ConfigFile
{
    // Writes the values into the existing file so its comments survive.
    public static void Save(string path, ModConfig config)
    {
        var text = File.ReadAllText(path);
        foreach (var property in typeof(ModConfig).GetProperties().Where(p => p.PropertyType == typeof(bool) || p.PropertyType == typeof(int)))
        {
            var value = property.GetValue(config) is int number ? number.ToString() : (bool)property.GetValue(config)! ? "true" : "false";
            var pattern = $"(\"{property.Name}\"\\s*:\\s*)(true|false|[0-9.]+)";
            if (!Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                // Missing or damaged entry: fall back to a clean file.
                text = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
                break;
            }

            text = Regex.Replace(text, pattern, "${1}" + value, RegexOptions.IgnoreCase);
        }

        File.WriteAllText(path, text);
    }
}
