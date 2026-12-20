namespace NtcsBotAi.Core;

/// <summary>Exclusive reservation of items per medic × patient pair, with a validity period (FR-03).</summary>
public sealed class Reservations
{
    /// <summary>A reservation without renewal expires after this.</summary>
    public const double TtlSeconds = 60;

    private readonly Dictionary<int, (AssignmentKey Owner, double At)> byItem = new();

    /// <summary>Reserves (or renews) the item; fails if another pair has a valid reservation.</summary>
    public bool TryReserve(int itemId, AssignmentKey owner, double now)
    {
        if (IsReservedByOther(itemId, owner, now)) return false;
        byItem[itemId] = (owner, now);
        return true;
    }

    public bool IsReservedByOther(int itemId, AssignmentKey owner, double now) =>
        Valid(itemId, now) is { } reservation && reservation.Owner != owner;

    public void Release(int itemId, AssignmentKey owner)
    {
        if (byItem.TryGetValue(itemId, out var reservation) && reservation.Owner == owner) byItem.Remove(itemId);
    }

    public void ReleaseAll(AssignmentKey owner)
    {
        foreach (var itemId in byItem.Where(kv => kv.Value.Owner == owner).Select(kv => kv.Key).ToList()) byItem.Remove(itemId);
    }

    /// <summary>Id of the medic who reserved the item, or <c>null</c> if free or expired.</summary>
    public int? ReservedBy(int itemId, double now) => Valid(itemId, now)?.Owner.MedicId;

    private (AssignmentKey Owner, double At)? Valid(int itemId, double now) =>
        byItem.TryGetValue(itemId, out var reservation) && now - reservation.At <= TtlSeconds ? reservation : null;
}
