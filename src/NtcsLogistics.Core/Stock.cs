namespace NtcsLogistics.Core;

/// <summary>How many units of each item can be used (item identifier → count). Missing items count as 0.</summary>
public sealed class Stock
{
    private readonly Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);

    public Stock() { }

    public Stock(IReadOnlyDictionary<string, int> initial)
    {
        foreach (var (id, count) in initial) Add(id, count);
    }

    public int Count(string itemId) => counts.TryGetValue(itemId, out var n) ? n : 0;

    public void Add(string itemId, int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        if (amount == 0) return;
        counts[itemId] = Count(itemId) + amount;
    }

    /// <summary>Takes up to <paramref name="amount"/> units and returns how many were actually taken.</summary>
    public int Take(string itemId, int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        var taken = Math.Min(amount, Count(itemId));
        if (taken > 0) counts[itemId] = Count(itemId) - taken;
        return taken;
    }

    public Stock Clone() => new(counts);
}

/// <summary>Target stock of the medical bay: how many units of each item the medic keeps on hand.</summary>
public sealed record StockNorms(IReadOnlyDictionary<string, int> Targets)
{
    /// <summary>For each item below its target, how many units are missing. Items at or above target are left out.</summary>
    public IReadOnlyDictionary<string, int> Deficits(Stock stock)
    {
        var deficits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, target) in Targets)
        {
            var missing = target - stock.Count(id);
            if (missing > 0) deficits[id] = missing;
        }
        return deficits;
    }
}
