namespace NtcsLogistics.Core;

/// <summary>An offer of a store: price per unit and how many it has.</summary>
public sealed record Offer(int Price, int Available);

/// <summary>One purchase or sale line.</summary>
public sealed record TradeLine(string ItemId, int Amount, int PricePerUnit)
{
    public int Total => Amount * PricePerUnit;
}

/// <summary>
/// What the medic buys and sells when docked: buys what cannot be made, within a budget; sells what is above the cap,
/// half of the money to the crew's bank, half to the medical fund.
/// </summary>
public static class Trade
{
    /// <summary>Default spending cap per stop at an outpost.</summary>
    public const int DefaultBudget = 100;

    /// <summary>
    /// Items nobody on board can make, in plan order (worst shortage first), summed per item. Items the medic asked for while treating
    /// come first: what the plans miss of them, or at least one.
    /// </summary>
    public static IReadOnlyList<(string ItemId, int Amount)> Wanted(IEnumerable<SupplyPlan> plans, IEnumerable<string>? requested = null)
    {
        var order = new List<string>();
        var amounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in requested ?? [])
        {
            if (amounts.ContainsKey(id)) continue;
            order.Add(id);
            amounts[id] = 0;
        }
        foreach (var missing in plans.SelectMany(p => p.Steps).OfType<MissingStep>())
        {
            if (!amounts.ContainsKey(missing.ItemId)) order.Add(missing.ItemId);
            amounts[missing.ItemId] = amounts.GetValueOrDefault(missing.ItemId) + missing.Amount;
        }
        var asked = new HashSet<string>(requested ?? [], StringComparer.OrdinalIgnoreCase);
        return order.Select(id => (id, asked.Contains(id) ? Math.Max(1, amounts[id]) : amounts[id])).ToList();
    }

    /// <summary>
    /// Buys in the given order while the budget lasts: as many as wanted, as the store has, and as the money left pays for.
    /// Items the store does not sell, or too expensive for what is left, are skipped.
    /// </summary>
    public static IReadOnlyList<TradeLine> Buy(IEnumerable<(string ItemId, int Amount)> wanted, Func<string, Offer?> offer, int budget)
    {
        var lines = new List<TradeLine>();
        var left = budget;
        foreach (var (itemId, amount) in wanted)
        {
            if (offer(itemId) is not { Price: > 0 } o) continue;
            var count = Math.Min(Math.Min(amount, o.Available), left / o.Price);
            if (count <= 0) continue;
            lines.Add(new TradeLine(itemId, count, o.Price));
            left -= count * o.Price;
        }
        return lines;
    }

    /// <summary>Share of a sale that goes to the medical fund; the rest goes to the crew's bank.</summary>
    public const double FundShareOfSales = 0.5;

    /// <summary>Splits a sale: (to the fund, to the bank). An odd mark goes to the bank.</summary>
    public static (int Fund, int Bank) SplitSale(int total)
    {
        var fund = (int)Math.Floor(total * FundShareOfSales);
        return (fund, total - fund);
    }

    /// <summary>Everything above its cap (policy items only).</summary>
    public static IReadOnlyList<(string ItemId, int Amount)> Excess(StockPolicy policy, Stock stock) =>
        policy.Caps
            .Select(c => (ItemId: c.Key, Amount: stock.Count(c.Key) - c.Value))
            .Where(e => e.Amount > 0)
            .OrderBy(e => e.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
