using Barotrauma;
using Microsoft.Xna.Framework;
using Barotrauma.Items.Components;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Trading "by phone" while docked at an outpost in the campaign: surplus medicines are sold to the outpost's stores, money goes to the
/// crew's bank; what cannot be made is bought within <see cref="Trade.DefaultBudget"/> and appears in a medicine cabinet.
/// </summary>
internal static class Outpost
{
    /// <summary>The campaign, when docked at an outpost in it; null otherwise.</summary>
    internal static CampaignMode? DockedCampaign()
    {
        if (GameMain.GameSession?.Campaign is not { } campaign) return null;
        if (Submarine.MainSub is not { } sub || !sub.DockedTo.Any(s => s.Info is { IsOutpost: true })) return null;
        return campaign.Map?.CurrentLocation?.Stores is { Count: > 0 } ? campaign : null;
    }

    /// <summary>True while docked at any outpost (campaign or not).</summary>
    internal static bool Docked() => Submarine.MainSub is { } sub && sub.DockedTo.Any(s => s.Info is { IsOutpost: true });

    /// <summary>Sells everything above its cap: half of the money to the crew's bank, half to the medical fund. Returns the lines sold.</summary>
    internal static IReadOnlyList<TradeLine> SellExcess(CampaignMode campaign, StockPolicy policy, Stock stock, Character medic)
    {
        var stores = campaign.Map.CurrentLocation.Stores.Values.ToList();
        var sold = new List<TradeLine>();
        foreach (var (itemId, amount) in Trade.Excess(policy, stock))
        {
            if (!ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab)) continue;
            // The store that pays the most for it and still has money.
            var best = stores
                .Select(s => (Store: s, Price: s.GetAdjustedItemSellPrice(prefab)))
                .Where(x => x.Price > 0)
                .OrderByDescending(x => x.Price)
                .FirstOrDefault();
            if (best.Store is null) continue;

            var count = Math.Min(amount, best.Store.Balance / best.Price);
            var units = Census.FindOwnUnits([itemId], medic).Take(count).ToList();
            if (units.Count == 0) continue;

            foreach (var unit in units) Entity.Spawner?.AddItemToRemoveQueue(unit);
            var total = units.Count * best.Price;
            best.Store.Balance -= total;
            var (toFund, toBank) = Trade.SplitSale(total);
            Ledger.Fund += toFund;
            campaign.Bank.Give(toBank);
            sold.Add(new TradeLine(itemId, units.Count, best.Price));
        }
        return sold;
    }

    /// <summary>
    /// Buys, first, what the medic asked for while treating, with no limit, from the medical fund only; then medicines below their
    /// minimum that cannot be made on board, ready-made, from the fund, up to half of it; then raw materials for the rest, within
    /// the budget, from the medical fund first and the rest from the crew's bank.
    /// Bought items are put into a medicine cabinet (or at the medic's feet).
    /// </summary>
    internal static (IReadOnlyList<TradeLine> Bought, int FromFund, int FromBank) BuyMissing(CampaignMode campaign, IEnumerable<SupplyPlan> plans, Character medic, int budget)
    {
        var stores = campaign.Map.CurrentLocation.Stores.Values.ToList();
        var storeOf = new Dictionary<string, Location.StoreInfo>(StringComparer.OrdinalIgnoreCase);

        Offer? OfferFor(string itemId)
        {
            if (!ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab)) return null;
            var best = stores
                .Select(s => (Store: s, Stock: s.Stock.FirstOrDefault(p => p.ItemPrefab == prefab)))
                .Where(x => x.Stock is { Quantity: > 0 })
                .Select(x => (x.Store, Quantity: x.Stock!.Quantity, Price: x.Store.GetAdjustedItemBuyPrice(prefab)))
                .Where(x => x.Price > 0)
                .OrderBy(x => x.Price)
                .FirstOrDefault();
            if (best.Store is null) return null;
            storeOf[itemId] = best.Store;
            return new Offer(best.Price, best.Quantity);
        }

        var bought = new List<TradeLine>();
        int fromFund = 0, fromBank = 0;

        void Pay(IEnumerable<TradeLine> lines, bool fundOnly)
        {
            foreach (var line in lines)
            {
                if (!ItemPrefab.Prefabs.TryGet(line.ItemId.ToIdentifier(), out var prefab)) continue;
                var fund = Math.Min(Ledger.Fund, line.Total);
                var bank = line.Total - fund;
                if (bank > 0 && (fundOnly || bank > Budget.Spendable(campaign, urgent: false) || !campaign.Bank.TryDeduct(bank))) continue;
                Ledger.Fund -= fund;
                fromFund += fund;
                fromBank += bank;

                var store = storeOf[line.ItemId];
                store.Balance += line.Total;
                store.RemoveStock([new PurchasedItem(prefab, line.Amount, 0)]);
                for (var i = 0; i < line.Amount; i++) Deliver(prefab, medic);
                bought.Add(line);
            }
        }

        // 1. What the medic asked for while treating: no limit, paid from the medical fund only.
        var requested = Trade.Wanted(plans, Ledger.Requested).Where(w => Ledger.Requested.Contains(w.ItemId)).ToList();
        Pay(Trade.Buy(requested, OfferFor, Ledger.Fund), fundOnly: true);
        foreach (var line in bought) Ledger.Requested.Remove(line.ItemId);

        // 2. Medicines below their minimum that cannot be made from what is on board: bought ready-made, worst shortage first,
        //    from the fund only, up to half of what is in it (the other half stays for emergencies and requests).
        var planList = plans.ToList();
        var readyMade = planList.Where(p => !p.Complete && p.Wanted > 0 && !Ledger.Requested.Contains(p.ItemId))
            .Select(p => (p.ItemId, p.Wanted))
            .ToList();
        var before = bought.Count;
        // In four rounds, a quarter of every shortage in each: twenty packs of blood alone ate the half, and nothing else was bought.
        var half = Ledger.Fund / 2;
        var still = readyMade.ToDictionary(r => r.ItemId, r => r.Wanted, StringComparer.OrdinalIgnoreCase);
        for (var round = 4; round > 0 && half > 0; round--)
        {
            var from = bought.Count;
            Pay(Trade.Buy(readyMade.Select(r => (r.ItemId, (still[r.ItemId] + round - 1) / round)).Where(r => r.Item2 > 0), OfferFor, half), fundOnly: true);
            foreach (var line in bought.Skip(from)) { still[line.ItemId] -= line.Amount; half -= line.Total; }
        }
        var boughtReady = bought.Skip(before).Select(l => l.ItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 3. Raw materials for the rest: within the limit per stop, from the fund first, then the crew's bank.
        var alreadyBought = bought.Select(l => l.ItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rest = Trade.Wanted(planList.Where(p => !boughtReady.Contains(p.ItemId)))
            .Where(w => !alreadyBought.Contains(w.ItemId)).ToList();
        Pay(Trade.Buy(rest, OfferFor, Math.Min(budget, Ledger.Fund + campaign.Bank.Balance)), fundOnly: false);

        return (bought.GroupBy(l => (l.ItemId, l.PricePerUnit)).Select(g => new TradeLine(g.Key.ItemId, g.Sum(l => l.Amount), g.Key.PricePerUnit)).ToList(), fromFund, fromBank);
    }

    /// <summary>
    /// Spawns one unit in a medicine cabinet with room on the crew's own sub (not the respawn shuttle, not the outpost), the one
    /// nearest to the medic first; without room anywhere, next to the medic.
    /// </summary>
    internal static void Deliver(ItemPrefab prefab, Character medic)
    {
        var sub = Submarine.MainSub;
        var cabinet = Item.ItemList
            .Where(i => i.Prefab.Identifier.Value is "medcabinet" && i.Submarine is { } where
                && (where == sub || (where.Info is { IsPlayer: true } && sub is not null && sub.DockedTo.Contains(where) && where.Info.Type != SubmarineType.Outpost)))
            .OrderBy(i => i.Submarine == sub ? 0 : 1)
            .ThenBy(i => Vector2.DistanceSquared(i.WorldPosition, medic.WorldPosition))
            .Select(i => i.GetComponent<ItemContainer>())
            .FirstOrDefault(c => c is not null && c.Inventory.HowManyCanBePut(prefab) > 0);
        if (cabinet is not null)
            Entity.Spawner?.AddItemToSpawnQueue(prefab, cabinet.Inventory, onSpawned: Census.MarkOwned);
        else
            Entity.Spawner?.AddItemToSpawnQueue(prefab, medic.WorldPosition, onSpawned: Census.MarkOwned);
    }

    internal static string Format(IEnumerable<TradeLine> lines) =>
        string.Join(", ", lines.Select(l => $"{Census.DisplayName(l.ItemId)} ×{l.Amount} ({l.Total} мк)"));
}
