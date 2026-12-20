namespace NtcsBotAi.Core;

/// <summary>What a consumed item is worth (ADR-0022): lifesaving items are kept for whoever needs them; standard ones cost less to spend.</summary>
public enum SupplyClass { Lifesaving, Standard }

/// <summary>How much of an item the submarine has against its reserve (ADR-0022). Ordered from best to worst.</summary>
public enum SupplyTier { Plenty, Low, Critical }

/// <summary>
/// Stock rules of the supply conservation (ADR-0022, 03 §14): a reserve sized by the crew, the tier from stock against reserve, the price an
/// optional treatment must pay in recovery minutes saved, and the weight a scarce consumable loses among similar options.
/// </summary>
public static class SupplyPolicy
{
    /// <summary>A real player's optional benefit counts this many times a bot's.</summary>
    public const float PlayerBenefit = 1.5f;

    /// <summary>Units kept in reserve for a crew of <paramref name="crew"/>: lifesaving max(2, ⌈N/2⌉), standard max(1, ⌈N/4⌉).</summary>
    public static int Reserve(SupplyClass supplyClass, int crew)
    {
        var n = Math.Max(crew, 0);
        return supplyClass == SupplyClass.Lifesaving ? Math.Max(2, (n + 1) / 2) : Math.Max(1, (n + 3) / 4);
    }

    /// <summary>Critical at or below the reserve, low up to twice the reserve, plenty above.</summary>
    public static SupplyTier TierOf(int count, int reserve) =>
        count <= reserve ? SupplyTier.Critical : count <= 2 * reserve ? SupplyTier.Low : SupplyTier.Plenty;

    /// <summary>Recovery minutes an optional treatment must save to spend the item; <c>null</c> = never (critical stock).</summary>
    public static float? PriceMinutes(SupplyClass supplyClass, SupplyTier tier) => (supplyClass, tier) switch
    {
        (_, SupplyTier.Critical) => null,
        (SupplyClass.Lifesaving, SupplyTier.Plenty) => 15,
        (SupplyClass.Lifesaving, _) => 45,
        (_, SupplyTier.Plenty) => 5,
        _ => 15,
    };

    /// <summary>
    /// Optional treatment pays off: the recovery minutes it saves (times <see cref="PlayerBenefit"/> for a real player) reach the price of the
    /// item at its current tier.
    /// </summary>
    public static bool PaysOff(float savedSeconds, bool player, SupplyClass supplyClass, SupplyTier tier) =>
        PriceMinutes(supplyClass, tier) is { } price && savedSeconds / 60f * (player ? PlayerBenefit : 1f) >= price;

    /// <summary>
    /// Score multiplier of a consumable in the lowest threat band: among clinically similar options (a light bleed takes a bandage, plastiseal or
    /// suture), the scarce one loses ground. It never rejects: the only option is still chosen.
    /// </summary>
    public static float ScarcityWeight(SupplyTier tier) => tier switch
    {
        SupplyTier.Plenty => 1f,
        SupplyTier.Low => 0.85f,
        _ => 0.6f,
    };
}

/// <summary>
/// Stock tier per team and item, with hysteresis (ADR-0022): a tier gets worse at once, and only improves with one unit beyond the boundary held
/// for <see cref="ImproveSeconds"/>, so a medic picking an item up and putting it back does not flip decisions. Time in game seconds.
/// </summary>
public sealed class SupplyBoard
{
    /// <summary>How long the stock must stay one unit beyond a boundary before the tier improves.</summary>
    public const double ImproveSeconds = 5;

    private readonly Dictionary<(int Team, string ItemId), Entry> entries = new();

    private sealed class Entry
    {
        public int Count;
        public SupplyTier Tier;
        public double? ImprovingSince;
    }

    /// <summary>Records a census of one team: the count of each listed item (missing = 0), the crew size and each item's class.</summary>
    public void Update(int team, IEnumerable<string> itemIds, IReadOnlyDictionary<string, int> counts, int crew, Func<string, SupplyClass> classOf, double now)
    {
        foreach (var itemId in itemIds)
        {
            var count = counts.GetValueOrDefault(itemId);
            var reserve = SupplyPolicy.Reserve(classOf(itemId), crew);
            var raw = SupplyPolicy.TierOf(count, reserve);
            if (!entries.TryGetValue((team, itemId), out var entry))
            {
                entries[(team, itemId)] = new Entry { Count = count, Tier = raw };
                continue;
            }
            entry.Count = count;
            if (raw > entry.Tier)
            {
                entry.Tier = raw;
                entry.ImprovingSince = null;
                continue;
            }
            // One unit beyond the boundary, held: the medic who took one item along does not bring the tier back and forth.
            var strict = SupplyPolicy.TierOf(count - 1, reserve);
            if (strict < entry.Tier)
            {
                entry.ImprovingSince ??= now;
                if (now - entry.ImprovingSince.Value >= ImproveSeconds)
                {
                    entry.Tier = strict;
                    entry.ImprovingSince = null;
                }
            }
            else entry.ImprovingSince = null;
        }
    }

    /// <summary>Tier of the item for the team; <c>null</c> before its first census (treated as unknown, never as plenty).</summary>
    public SupplyTier? Tier(int team, string itemId) => entries.TryGetValue((team, itemId), out var entry) ? entry.Tier : null;

    /// <summary>Units counted at the last census (0 if never counted).</summary>
    public int Count(int team, string itemId) => entries.TryGetValue((team, itemId), out var entry) ? entry.Count : 0;

    /// <summary>The team's items, for diagnostics.</summary>
    public IEnumerable<(string ItemId, int Count, SupplyTier Tier)> Of(int team) =>
        entries.Where(kv => kv.Key.Team == team).Select(kv => (kv.Key.ItemId, kv.Value.Count, kv.Value.Tier)).OrderBy(e => e.ItemId, StringComparer.Ordinal);

    public void Clear() => entries.Clear();
}
