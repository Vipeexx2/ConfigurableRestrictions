using Microsoft.Extensions.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Ragfair;
using SPTarkov.Server.Core.Helpers.Ragfair;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Ragfair;

namespace RestrictionRemover;

/// <summary>What is for sale on the flea market, and from which level.</summary>
[Injectable(InjectionType.Singleton)]
public class Flea(
    TemplateTable templates, GlobalTable globals, RagfairConfig config, RagfairAssortGenerator assorts,
    RagfairOfferGenerator generator, RagfairOfferService offers, RagfairServerHelper helper, ILogger<Flea> logger)
{
    private const int FirstLevel = 1;

    private readonly List<TemplateItem> _banned = [];
    private readonly HashSet<MongoId> _added = [];
    private readonly Changes _itemRules = new();
    private readonly Changes _levelRules = new();
    private bool _everything;
    private bool _anyLevel;
    private bool _filled;

    private void ApplyRules(ModConfig settings)
    {
        if (settings.RemoveFleaItemRestrictions)
        {
            AllowEverything();
        }
        else if (_everything)
        {
            _itemRules.Undo();
            _banned.ForEach(item => item.Properties!.CanSellOnRagfair = false);
            _banned.Clear();
        }

        if (settings.RemoveFleaLevelRestrictions)
        {
            AllowAnyLevel();
        }
        else if (_anyLevel)
        {
            _levelRules.Undo();
        }

        _anyLevel = settings.RemoveFleaLevelRestrictions;
    }

    /// <summary>
    /// Changes the rules, and the offers with them. Not used before the server has filled the flea market itself:
    /// one broken item among the added ones would keep the server from starting.
    /// </summary>
    internal void Apply(ModConfig settings)
    {
        var before = _everything;
        ApplyRules(settings);
        _everything = settings.RemoveFleaItemRestrictions;
        if (_everything && !_filled)
        {
            AddMissingOffers();
        }
        else if (before && !_everything)
        {
            RemoveBannedOffers();
        }

        _filled = _everything;
    }

    // Can run again: other mods may have added items or bans since the last time.
    private void AllowEverything()
    {
        _everything = true;
        foreach (var item in templates.Items.Values)
        {
            if (item.Type == "Item" && item.Properties is { } p && p.QuestItem != true && p.CanSellOnRagfair != true)
            {
                p.CanSellOnRagfair = true;
                _banned.Add(item);
            }
        }

        var blacklist = config.Dynamic.Blacklist;
        _itemRules.Set(blacklist.EnableBsgList, false, value => blacklist.EnableBsgList = value);
        _itemRules.Set(blacklist.EnableCustomItemCategoryList, false, value => blacklist.EnableCustomItemCategoryList = value);
        _itemRules.Set(blacklist.DamagedAmmoPacks, false, value => blacklist.DamagedAmmoPacks = value);
        _itemRules.Set(blacklist.TraderItems, false, value => blacklist.TraderItems = value);
        _itemRules.Set(config.Dynamic.RemoveSeasonalItemsWhenNotInEvent, false, value => config.Dynamic.RemoveSeasonalItemsWhenNotInEvent = value);
        if (blacklist.Custom.Count > 0)
        {
            _itemRules.Set(blacklist.Custom, [], value => blacklist.Custom = value);
        }
    }

    private void AllowAnyLevel()
    {
        var rules = globals.Configuration.RagFair;
        if (rules.MinUserLevel > FirstLevel)
        {
            _levelRules.Set(rules.MinUserLevel, FirstLevel, value => rules.MinUserLevel = value);
        }

#if SPT5
        // Items and whole categories have their own level here. The game checks these too.
        _levelRules.Set(rules.RagfairMinUserLevelByCategory, false, value => rules.RagfairMinUserLevelByCategory = value);
        foreach (var p in templates.Items.Values.Select(item => item.Properties).OfType<TemplateItemProperties>().Where(p => p.RagfairLevelToTrade > 0))
        {
            _levelRules.Set(p.RagfairLevelToTrade, 0, value => p.RagfairLevelToTrade = value);
        }

        foreach (var category in templates.Handbook.Categories.Where(category => category.RagfairLevelToTrade > 0))
        {
            _levelRules.Set(category.RagfairLevelToTrade, 0, value => category.RagfairLevelToTrade = value);
        }
#else
        _levelRules.Set(config.TieredFlea.Enabled, false, value => config.TieredFlea.Enabled = value);
#endif
    }

    private void AddMissingOffers()
    {
        var offered = offers.GetOffers().Where(IsFromServer).Select(Root).ToHashSet();
        var missing = new List<List<Item>>();
        foreach (var assort in assorts.GenerateRagfairAssortItems())
        {
            var id = assort[0].Template;
            if (offered.Contains(id) || !templates.Items.TryGetValue(id, out var item) || !helper.IsItemValidRagfairItem(new(true, item)))
            {
                continue;
            }

            // Handed over like expired offers, which the server replaces one for one.
            var count = assort[0].Upd?.SptPresetId is null ? helper.GetOfferCountByBaseType(item.Parent) : 1;
            missing.AddRange(Enumerable.Repeat(assort, Math.Max(count, 1)));
            _added.Add(id);
        }

        if (missing.Count == 0)
        {
            return;
        }

        try
        {
            generator.GenerateDynamicOffers(missing);
        }
        catch (AggregateException e)
        {
            // The server makes every offer on its own, so a broken item from another mod only costs its own offers.
            logger.LogWarning(
                "[Configurable restrictions] {Count} flea market offers could not be made, probably for a broken item from another mod: {Error}",
                e.InnerExceptions.Count, e.InnerExceptions[0].Message);
        }
    }

    private void RemoveBannedOffers()
    {
        // Leaves out seasonal items again too.
        var allowed = assorts.GenerateRagfairAssortItems().Select(assort => assort[0].Template)
            .Where(id => !_added.Contains(id) && templates.Items.TryGetValue(id, out var item) && helper.IsItemValidRagfairItem(new(true, item)))
            .ToHashSet();
        foreach (var offer in offers.GetOffers().Where(offer => IsFromServer(offer) && !allowed.Contains(Root(offer))))
        {
            offers.RemoveOfferById(offer.Id);
        }

        _added.Clear();
    }

    // Not the traders' offers, and not your own.
    private static bool IsFromServer(SPTarkov.Server.Core.Models.Eft.Ragfair.RagfairOffer offer) =>
        offer.CreatedBy == OfferCreator.FakePlayer && offer.Items is { Count: > 0 };

    private static MongoId Root(SPTarkov.Server.Core.Models.Eft.Ragfair.RagfairOffer offer) => offer.Items![0].Template;
}
