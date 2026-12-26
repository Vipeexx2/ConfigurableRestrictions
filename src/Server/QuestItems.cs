using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;

namespace RestrictionRemover;

/// <summary>Whether quests only take items that were found in raid.</summary>
internal sealed class QuestItems(TemplateTable templates, QuestConfig quests, SaveServer saves)
{
    private readonly Changes _changes = new();
    private bool _removed;

    public void Apply(ModConfig config)
    {
        if (config.RemoveFoundInRaidRestrictions == _removed)
        {
            return;
        }

        _removed = config.RemoveFoundInRaidRestrictions;
        if (_removed)
        {
            Remove();
        }
        else
        {
            _changes.Undo();
        }
    }

    private void Remove()
    {
        Allow(templates.Quests.Values);

        // Daily and weekly quests: the ones still to come...
        foreach (var rules in quests.RepeatableQuests.SelectMany(kind => kind.QuestConfig?.CompletionConfig ?? []))
        {
            _changes.Set(rules.RequiredItemsAreFiR, false, value => rules.RequiredItemsAreFiR = value);
        }

#if SPT5
        Allow(templates.RepeatableQuests.FixedPools?.Values.SelectMany(pool => pool) ?? []);
#endif

        // ...and the ones you already have.
        foreach (var profile in saves.GetProfiles().Values)
        {
            Allow(profile.CharacterData?.PmcData?.RepeatableQuests?.SelectMany(kind => kind.ActiveQuests ?? []) ?? []);
        }
    }

    private void Allow(IEnumerable<Quest> list)
    {
        foreach (var condition in list.SelectMany(quest => quest.Conditions?.AvailableForFinish ?? []).Where(condition => condition.OnlyFoundInRaid == true))
        {
            _changes.Set(condition.OnlyFoundInRaid, false, value => condition.OnlyFoundInRaid = value);
        }
    }
}
