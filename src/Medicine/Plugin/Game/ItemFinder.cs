using Barotrauma;
using NtcsBotAi.Core;
using NtcsBotAi.Profiles.Neurotrauma;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>Finds treatment items for the medic and decides whether it is safe to take them (FR-04: never from another living character).</summary>
internal static class ItemFinder
{
    private const float InventorySeconds = 1;

    /// <summary>Time to hand for a world item: distance ÷ 300 + 1 s (03 §4).</summary>
    private const float WorldUnitsPerSecond = 300;

    private static readonly InvSlotType[] Hands = [InvSlotType.RightHand, InvSlotType.LeftHand];
    private static readonly InvSlotType[] AnySlot = [InvSlotType.Any];

    /// <summary>Options in hand, in the inventory (including backpacks) and in the world of the same submarine.</summary>
    // NTCS Bot Logistics — optimization: every choice of treatment walked the whole item list of the level (thousands of items, two
    // submarines) for each rescuer, once a second or more; with twenty patients that was the bulk of the medic engine's time. The
    // items of the wanted kinds are now gathered once every half second and shared by every rescuer.
    private const double IndexSeconds = 1.0;   // tester's fix (was 0.5 s)
    private static readonly Dictionary<IReadOnlySet<string>, (double At, List<Item> Items)> index = new(ReferenceEqualityComparer.Instance);

    /// <summary>Forgets the index (round end and unload; tester's fix).</summary>
    internal static void Clear() => index.Clear();

    internal static List<Item> Candidates(IReadOnlySet<string> itemIds)
    {
        var now = Timing.TotalTime;
        if (index.TryGetValue(itemIds, out var cached) && now - cached.At < IndexSeconds && now >= cached.At) return cached.Items;
        var items = new List<Item>();
        foreach (var item in Item.ItemList)
            if (!item.Removed && itemIds.Contains(item.Prefab.Identifier.Value)) items.Add(item);
        index[itemIds] = (now, items);
        return items;
    }

    private static bool Powered(Item item) => item.Prefab.Identifier.Value is NtIds.AutoPulse or NtIds.Defibrillator or NtIds.Aed;

    internal static IReadOnlyList<ItemOption> Options(Character medic, IReadOnlySet<string> itemIds, RoundCoordinator round, AssignmentKey key, double now)
    {
        var options = new List<ItemOption>();
        var seen = new HashSet<ushort>();
        foreach (var item in medic.HeldItems) Add(item, ItemSource.InHand, 0);
        foreach (var item in medic.Inventory.AllItems)
        {
            Add(item, ItemSource.Inventory, InventorySeconds);
            // A battery already working in one device he carries is not a refill for the other: the last cell went from the defibrillator to
            // the autopulse and back again and again for three minutes, and the autopulse hardly got onto the dying man (28 Dec, 16:10–16:13).
            foreach (var inner in item.ContainedItems)
                if (!Powered(item) || !NtIds.Batteries.Contains(inner.Prefab.Identifier.Value)) Add(inner, ItemSource.Inventory, InventorySeconds);
        }
        foreach (var item in Candidates(itemIds))
        {
            if (item.Removed || !SameSub(medic, item)) continue;
            if (round.Failures.Has(FailureMemory.UnreachableItem(medic.ID, item.ID), now) || !IsSafeToTake(medic, item, round, key, now, requireReach: false)) continue;
            Add(item, ItemSource.World, Vector2.Distance(medic.WorldPosition, WhereIs(item)) / WorldUnitsPerSecond + 1);
        }
        return options;

        void Add(Item item, ItemSource source, float seconds)
        {
            // The failure memory also applies to what the medic carries: a refill the game refused does not come back in a loop.
            // Only donor organs out of the refrigerated container are transplanted: not a stranger's from the cabinet, nor one lying about.
            if (NtcsLogistics.Donors.IsOrgan(item.Prefab.Identifier.Value) && !NtcsLogistics.Donors.Usable(item, medic)) return;
            if (item.Removed || !itemIds.Contains(item.Prefab.Identifier.Value) || InBreathingGear(item)
                || round.Failures.Has(FailureMemory.UnreachableItem(medic.ID, item.ID), now) || !seen.Add(item.ID)) return;
            if (Runtime.Inspector is { } inspector) options.Add(inspector.Describe(item, source, seconds));
        }
    }

    /// <summary>
    /// Never from another living character, player or bot, even unconscious (nor from a nested container); from a corpse, yes
    /// (ADR-0019: what it carried saves someone else, and the game lets you open the inventory of whoever fell). Never from a suit or mask. With condition, without a reservation by
    /// another pair and, if requested, within the medic's reach. Called before the fetch and again immediately before taking.
    /// </summary>
    internal static bool IsSafeToTake(Character medic, Item item, RoundCoordinator round, AssignmentKey key, double now, bool requireReach) =>
        !item.Removed && item.Condition > 0 && !InBreathingGear(item) && !NtcsLogistics.Cargo.Is(item)
        && (item.GetRootInventoryOwner() is not Character owner || owner == medic || owner.IsDead)
        && !round.Reservations.IsReservedByOther(item.ID, key, now) && !InsideReservedByOther(item, round, key, now)
        && (!requireReach || CanReach(medic, item));

    /// <summary>Inside an item reserved by another pair (the AED battery another medic went to fetch).</summary>
    private static bool InsideReservedByOther(Item item, RoundCoordinator round, AssignmentKey key, double now)
    {
        for (var parent = item.ParentInventory?.Owner as Item; parent is not null; parent = parent.ParentInventory?.Owner as Item)
            if (round.Reservations.IsReservedByOther(parent.ID, key, now)) return true;
        return false;
    }

    /// <summary>Below this the tank is no good for loading the BVM (the same cutoff as the suit's tank).</summary>
    private const float MinTankPercent = 10;

    /// <summary>
    /// Never the tank of a suit or mask (not even the medic's own, who would run out of air), nor a nearly empty tank: a BVM
    /// loaded with it would not ventilate.
    /// </summary>
    internal static bool InBreathingGear(Item item) =>
        item.ParentInventory?.Owner is Item parent && parent.HasTag(Tags.DivingGear) || item.HasTag(Tags.OxygenSource) && Depleted(item);

    /// <summary>Contents that are no longer usable: no condition (empty battery, antiseptic running out) or tank below 10%.</summary>
    internal static bool Depleted(Item item) => item.Condition <= 0 || item.HasTag(Tags.OxygenSource) && item.ConditionPercentage < MinTankPercent;

    /// <summary>
    /// Where to fetch the item: when stored in someone's inventory (the body of someone who died), its position does not follow the holder and stays
    /// where the item was picked up; the holder's position is used.
    /// </summary>
    internal static Vector2 WhereIs(Item item) => Holder(item)?.WorldPosition ?? item.WorldPosition;

    /// <summary>The distance from which the medic takes something from a corpse.</summary>
    private const float CorpseReach = 150;

    /// <summary>
    /// Within reach to take. On a corpse, reach means distance plus an accessible inventory (the game lets you open that of whoever
    /// died): the game's check requires interacting with the character, which a corpse never allows a bot (smoke loot, probe), and
    /// nothing was taken. For everything else, the game's check.
    /// </summary>
    internal static bool CanReach(Character medic, Item item) =>
        Holder(item) is { IsDead: true } corpse
            ? Vector2.Distance(medic.WorldPosition, corpse.WorldPosition) <= CorpseReach && corpse.IsInventoryAccessibleTo(medic) && !corpse.Inventory.Locked
            : medic.CanInteractWith(item);

    /// <summary>The character whose inventory (even nested) holds the item, or <c>null</c>.</summary>
    internal static Character? Holder(Item item) => item.GetRootInventoryOwner() as Character;

    /// <summary>Gives the item to the medic: in the hands if possible, otherwise in a free slot.</summary>
    internal static bool TakeItem(Character medic, Item item) =>
        medic.Inventory.TryPutItem(item, medic, Hands) || StoreItem(medic, item) || MakeRoom(medic, item) && StoreItem(medic, item);

    /// <summary>
    /// NTCS Bot Logistics: hands and pockets full. Drops one thing that is not medicine (a tool, junk, a weapon left over), or else a
    /// spare of medicine he carries twice, to take what the patient needs. Before, the medic stood beside a dying navigator for two
    /// minutes failing every second to pick up a tank or a blood bag — «could not take the item safely», «content unreachable».
    /// </summary>
    private static bool MakeRoom(Character medic, Item wanted)
    {
        if (medic.Inventory is not { } inv) return false;
        var loose = inv.AllItems.Distinct()
            .Where(i => i != wanted && i.ParentInventory == inv && !medic.HasEquippedItem(i)
                && !i.HasTag("identitycard".ToIdentifier()) && !i.HasTag(Tags.HeavyDivingGear) && !i.HasTag(Tags.LightDivingGear)
                && inv.FindIndex(i) is var at and >= 0 && at < inv.SlotTypes.Length && inv.SlotTypes[at] == InvSlotType.Any)
            .ToList();
        bool Medical(Item i) => i.Prefab.Category.HasFlag(MapEntityCategory.Medical);
        var drop = loose.Where(i => !Medical(i)).OrderBy(i => i.Prefab.DefaultPrice?.Price ?? 0).FirstOrDefault()
            ?? loose.Where(i => loose.Count(o => o.Prefab == i.Prefab) > 1).FirstOrDefault();
        if (drop is null) return false;
        drop.Drop(medic);
        return true;
    }

    /// <summary>
    /// Stores the item in a free inventory slot (not the hands). The game refuses the insertion without the list of allowed slots:
    /// without it, the attempt always failed.
    /// </summary>
    internal static bool StoreItem(Character medic, Item item) => medic.Inventory.TryPutItem(item, medic, AnySlot);

    /// <summary>NTCS Bot Logistics: free pocket slots (not hands, not equipment).</summary>
    internal static int FreeSlots(Character c) => c.Inventory is not { } inv ? 0
        : Enumerable.Range(0, Math.Min(inv.Capacity, inv.SlotTypes.Length)).Count(i => inv.SlotTypes[i] == InvSlotType.Any && inv.GetItemAt(i) is null);

    /// <summary>Slots the medic keeps free for what the next patient needs (a tank, a blood bag, a battery).</summary>
    internal const int ReservedSlots = 3;

    internal static Item? Resolve(int entityId) => Entity.FindEntityByID((ushort)entityId) as Item;

    /// <summary>The item is with the medic (hand or inventory).</summary>
    internal static bool IsWithMedic(Character medic, Item item) => !item.Removed && item.GetRootInventoryOwner() == medic;

    private static bool SameSub(Character medic, Item item) =>
        item.Submarine is { } sub && (medic.Submarine is null || sub == medic.Submarine || medic.Submarine.IsConnectedTo(sub));
}
