using Barotrauma;

namespace NtcsLogistics;

/// <summary>Buying for the crew's roles at the outpost's stores, paid from the crew's bank (above its reserve unless urgent).</summary>
internal static class Shop
{
    internal readonly record struct Bought(string Name, int Count, int Paid);

    /// <summary>
    /// Buys up to <paramref name="want"/> of the cheapest item on sale that <paramref name="match"/> accepts and hands each to
    /// <paramref name="deliver"/> (it spawns it where it should go). Nothing when nothing matches or there is no money.
    /// </summary>
    /// <param name="spendable">How much may be spent (default: the bank above its reserve, all of it when urgent).</param>
    /// <param name="take">Takes the money (default: from the bank).</param>
    internal static Bought? Buy(CampaignMode campaign, Func<ItemPrefab, bool> match, int want, bool urgent, Action<ItemPrefab> deliver,
        Func<bool, int>? spendable = null, Func<int, bool>? take = null)
    {
        if (want <= 0 || campaign.Map?.CurrentLocation?.Stores is not { Count: > 0 } stores) return null;
        var offer = stores.Values
            .SelectMany(store => store.Stock.Where(s => s.Quantity > 0 && match(s.ItemPrefab))
                .Select(s => (Store: store, Stock: s, Price: store.GetAdjustedItemBuyPrice(s.ItemPrefab))))
            .Where(o => o.Price > 0)
            .OrderBy(o => o.Price)
            .FirstOrDefault();
        if (offer.Store is null) return null;

        var budget = spendable?.Invoke(urgent) ?? Budget.Spendable(campaign, urgent);
        var count = Math.Min(Math.Min(want, offer.Stock.Quantity), budget / offer.Price);
        if (count <= 0 || !(take?.Invoke(count * offer.Price) ?? campaign.Bank.TryDeduct(count * offer.Price))) return new Bought(offer.Stock.ItemPrefab.Name.Value, 0, 0);
        offer.Store.Balance += count * offer.Price;
        var prefab = offer.Stock.ItemPrefab;
        offer.Store.RemoveStock([new PurchasedItem(prefab, count, 0)]);
        for (var i = 0; i < count; i++) deliver(prefab);
        return new Bought(prefab.Name.Value, count, count * offer.Price);
    }

    /// <summary>Is the item aboard the crew's own sub (or a sub docked to it), loose, in a container or in someone's pockets.</summary>
    internal static bool Aboard(Item item, Submarine sub) => !item.Removed && !Cargo.Is(item)
        && (item.Submarine ?? item.GetRootInventoryOwner()?.Submarine) is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where));
}
