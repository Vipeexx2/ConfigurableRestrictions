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
    RagfairOfferGenerator generator, RagfairOfferService offers, RagfairServerHelper helper)
{
    private const int FirstLevel = 1;

    private readonly List<TemplateItem> _banned = [];
    private readonly HashSet<MongoId> _added = [];
    private readonly List<Action> _undoItems = [];
    private readonly List<Action> _undoLevels = [];
    private bool _everything;
    private bool _anyLevel;
    private bool _filled;

    /// <summary>Changes the rules only. Before the server fills the flea market, this is all it takes.</summary>
    internal void ApplyRules(ModConfig settings)
    {
        if (settings.RemoveFleaItemRestrictions)
        {
            AllowEverything();
        }
        else if (_everything)
        {
            _undoItems.ForEach(undo => undo());
            _undoItems.Clear();
            _banned.ForEach(item => item.Properties!.CanSellOnRagfair = false);
            _banned.Clear();
        }

        if (settings.RemoveFleaLevelRestrictions)
        {
            AllowAnyLevel();
        }
        else if (_anyLevel)
        {
            _undoLevels.ForEach(undo => undo());
            _undoLevels.Clear();
        }

        _anyLevel = settings.RemoveFleaLevelRestrictions;
    }

    /// <summary>Changes the rules, and the offers with them.</summary>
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
        Change(_undoItems, blacklist.EnableBsgList, false, value => blacklist.EnableBsgList = value);
        Change(_undoItems, blacklist.EnableCustomItemCategoryList, false, value => blacklist.EnableCustomItemCategoryList = value);
        Change(_undoItems, blacklist.DamagedAmmoPacks, false, value => blacklist.DamagedAmmoPacks = value);
        Change(_undoItems, blacklist.TraderItems, false, value => blacklist.TraderItems = value);
        Change(_undoItems, config.Dynamic.RemoveSeasonalItemsWhenNotInEvent, false, value => config.Dynamic.RemoveSeasonalItemsWhenNotInEvent = value);
        if (blacklist.Custom.Count > 0)
        {
            Change(_undoItems, blacklist.Custom, [], value => blacklist.Custom = value);
        }
    }

    private void AllowAnyLevel()
    {
        var rules = globals.Configuration.RagFair;
        if (rules.MinUserLevel > FirstLevel)
        {
            Change(_undoLevels, rules.MinUserLevel, FirstLevel, value => rules.MinUserLevel = value);
        }

#if SPT5
        // Items and whole categories have their own level here. The game checks these too.
        Change(_undoLevels, rules.RagfairMinUserLevelByCategory, false, value => rules.RagfairMinUserLevelByCategory = value);
        foreach (var p in templates.Items.Values.Select(item => item.Properties).OfType<TemplateItemProperties>().Where(p => p.RagfairLevelToTrade > 0))
        {
            Change(_undoLevels, p.RagfairLevelToTrade, 0, value => p.RagfairLevelToTrade = value);
        }

        foreach (var category in templates.Handbook.Categories.Where(category => category.RagfairLevelToTrade > 0))
        {
            Change(_undoLevels, category.RagfairLevelToTrade, 0, value => category.RagfairLevelToTrade = value);
        }
#else
        Change(_undoLevels, config.TieredFlea.Enabled, false, value => config.TieredFlea.Enabled = value);
#endif
    }

    private static void Change<T>(List<Action> undo, T before, T after, Action<T> set)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            set(after);
            undo.Add(() => set(before));
        }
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

        if (missing.Count > 0)
        {
            generator.GenerateDynamicOffers(missing);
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

// Runs just before the server fills the flea market, so it does that with the right rules straight away.
[Injectable(InjectionType.Singleton, TypePriority = OnLoadOrder.RagfairCallbacks - 1)]
public class FleaPreparation(RestrictionRemoverMod mod) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        mod.PrepareFlea();
        return Task.CompletedTask;
    }
}
