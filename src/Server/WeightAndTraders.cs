using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace RestrictionRemover;

/// <summary>How much weight slows you down, and how much you can buy from traders.</summary>
internal sealed class WeightAndTraders(GlobalTable globals, TradersTable traders)
{
    // The same limits the game gives to characters that weight doesn't affect.
    private const float NoLimitFrom = 9000;
    private const float NoLimitTo = 10000;
    // What traders already have of items that never run out.
    private const double EndlessStock = 9999999;

    private sealed record OfferOriginal(int? Max, bool? Unlimited, double? Stock);

    // By id, because the server replaces the offers with copies every time a trader restocks.
    private readonly Dictionary<(MongoId Trader, MongoId Offer), OfferOriginal> _offers = [];
    private Vector3 _walk, _base, _sprint, _walkSpeed, _inertia;
    private bool _endless;

    public void Remember()
    {
        var stamina = globals.Configuration.Stamina;
        (_walk, _base, _sprint, _walkSpeed) =
            (stamina.WalkOverweightLimits, stamina.BaseOverweightLimits, stamina.SprintOverweightLimits, stamina.WalkSpeedOverweightLimits);
        _inertia = globals.Configuration.Inertia.InertiaLimits;

        _offers.Clear();
        foreach (var (id, trader) in traders)
        {
            // Fence sells single used items, and new ones all the time.
            if (id == Traders.FENCE)
            {
                continue;
            }

            foreach (var item in trader.Assort?.Items ?? [])
            {
                if (item.ParentId == "hideout" && item.Upd is { } upd && (upd.BuyRestrictionMax is not null || upd.UnlimitedCount != true))
                {
                    _offers[(id, item.Id)] = new OfferOriginal(upd.BuyRestrictionMax, upd.UnlimitedCount, upd.StackObjectsCount);
                }
            }
        }
    }

    public void Apply(ModConfig config)
    {
        var stamina = globals.Configuration.Stamina;
        stamina.WalkOverweightLimits = Limit(_walk);
        stamina.BaseOverweightLimits = Limit(_base);
        stamina.SprintOverweightLimits = Limit(_sprint);
        stamina.WalkSpeedOverweightLimits = Limit(_walkSpeed);
        globals.Configuration.Inertia.InertiaLimits = config.RemoveInertiaRestrictions ? NoLimit(_inertia) : Limit(_inertia);

        if (config.RemovePurchaseLimitRestrictions != _endless)
        {
            _endless = config.RemovePurchaseLimitRestrictions;
            ApplyPurchaseLimits();
        }

        Vector3 Limit(Vector3 before) => config.RemoveWeightRestrictions ? NoLimit(before) : before;

        static Vector3 NoLimit(Vector3 before) => new(NoLimitFrom, NoLimitTo, before.Z);
    }

    private void ApplyPurchaseLimits()
    {
        foreach (var (id, trader) in traders)
        {
            var changed = false;
            foreach (var item in trader.Assort?.Items ?? [])
            {
                if (item.Upd is not { } upd || !_offers.TryGetValue((id, item.Id), out var original))
                {
                    continue;
                }

                upd.BuyRestrictionMax = _endless ? null : original.Max;
                upd.UnlimitedCount = _endless ? true : original.Unlimited;
                upd.StackObjectsCount = _endless && original.Unlimited != true ? EndlessStock : original.Stock;
                changed = true;
            }

            // The flea market has its own copy of these offers. The server makes a new one within a minute.
            if (changed && trader.Base is { } info)
            {
                info.RefreshTraderRagfairOffers = true;
            }
        }
    }
}
