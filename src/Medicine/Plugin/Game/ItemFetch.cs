using Barotrauma;

namespace NtcsBotAi;

internal enum FetchResult { Walking, Taken, Reserved, Unreachable, Unsafe }

/// <summary>
/// Fetches a world item for the medic: reserves it, walks to it and, immediately before taking it, checks again that it is safe
/// (FR-04: the game's GetItem would take it without this check). Used by treatment choice and by surgery preparation.
/// </summary>
internal static class ItemFetch
{
    private const float ItemReach = 50;

    /// <param name="shelf">Where the item came from (to bring along others from the same cabinet).</param>
    internal static FetchResult Fetch(StepContext ctx, Item item, out Inventory? shelf)
    {
        shelf = null;
        var (round, key) = (ctx.Round, ctx.Session.Key);
        if (!round.Reservations.TryReserve(item.ID, key, ctx.Now) || !ItemFinder.IsSafeToTake(ctx.Medic, item, round, key, ctx.Now, requireReach: false))
            return FetchResult.Reserved;
        round.Ownership.ReportProgress(key, $"acquire:{item.ID}", ctx.Now);
        // Within reach (the corpse beside the patient, the cabinet in front), takes it without waiting for the walk to finish: the game's "go to" does not
        // finish in front of a corpse (it requires interacting with the character) nor of a stored item (its position stays where it was picked up).
        if (!ItemFinder.CanReach(ctx.Medic, item))
        {
            // Stored in someone's inventory (the body of someone who died), the target is the holder.
            ISpatialEntity target = ItemFinder.Holder(item) is { } holder ? holder : item;
            var walk = ctx.RunChild($"goto-item:{item.ID}", () =>
                new AIObjectiveGoTo(target, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier) { CloseEnough = ItemReach });
            if (walk == ChildState.Running) return FetchResult.Walking;
            if (walk == ChildState.Failed) return FetchResult.Unreachable;
        }
        ctx.CancelChildren();

        // The item may have changed owner during the walk: check again, now within reach, before taking it.
        shelf = item.ParentInventory;
        if (!ItemFinder.IsSafeToTake(ctx.Medic, item, round, key, ctx.Now, requireReach: true) || !ItemFinder.TakeItem(ctx.Medic, item))
            return FetchResult.Unsafe;
        round.Ownership.ReportProgress(key, $"pickup:{item.ID}", ctx.Now);
        return FetchResult.Taken;
    }
}
