using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The RKKF's look: the separatist commander's uniform (the game's «securityseparatistsuniform3», worn by its elite separatist
/// troops) and a ballistic helmet. Worn by every security bot of our crew and by every RKKF crewman except their medics. What
/// they wore in those slots before is taken away.
/// </summary>
internal static class Outfit
{
    internal static readonly Identifier Uniform = "securityseparatistsuniform3".ToIdentifier();
    internal static readonly Identifier Helmet = "ballistichelmet1".ToIdentifier();
    private static readonly HashSet<ushort> dressed = new();
    private static float timer;

    internal static void Reset() => dressed.Clear();

    /// <summary>Our security bots, checked every 10 s (they may be hired or spawned at any time).</summary>
    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 10;
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.IsHuman && c.IsOurCrew() && c.HasJob("securityofficer")).ToList())
            Dress(c);
    }

    internal static void Dress(Character c)
    {
        if (c.Inventory is not { } inv || !dressed.Add(c.ID)) return;
        Wear(c, inv, Uniform, InvSlotType.InnerClothes);
        Wear(c, inv, Helmet, InvSlotType.Head);
    }

    private static void Wear(Character c, CharacterInventory inv, Identifier id, InvSlotType slot)
    {
        if (!ItemPrefab.Prefabs.TryGet(id, out var prefab)) return;
        var worn = inv.GetItemInLimbSlot(slot);
        if (worn?.Prefab.Identifier == id) return;
        if (worn is not null) Entity.Spawner?.AddEntityToRemoveQueue(worn);
        Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: item =>
        {
            if (!c.Removed && !c.IsDead) inv.TryPutItem(item, c, new List<InvSlotType> { slot });
        });
    }
}
