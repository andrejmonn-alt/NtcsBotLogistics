using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Security keeps the guns fed.
/// <list type="bullet">
/// <item><b>Turret loaders.</b> Every 5 s: a loader of a gun or of a depth-charge tube on the main sub with an empty slot or a spent
/// box, and good ammunition for it aboard (in a cabinet, on the floor — the boxes bought at the outpost lie by the loaders) — one
/// officer is given the game's own order «Загрузить: боеприпасы для турелей»: the guard first, a gunner only with no guard or no
/// alarm. Dismissed when every loader is full or nothing is left to load, or 3 minutes on. The game drops that order at an outpost:
/// the loading is done after undocking. Nuclear rounds are not loaded by bots (they are ignored, <see cref="Blasts"/>).</item>
/// <item><b>Hand guns.</b> Every 5 s: an officer not fighting whose gun is empty (no magazine, or a spent one) and who carries a
/// good magazine or rounds for it puts them in; the spent magazine goes into his pockets, or on the floor when they are full.</item>
/// </list>
/// Nothing of it happened before: the game's bots reload a gun only in a fight, and nobody loaded the turrets without an order.
/// </summary>
internal static class Ammo
{
    private const float Interval = 5;
    private const double OrderTimeout = 180;
    private static float timer;
    private static readonly Dictionary<Character, double> loading = new();
    private static readonly Identifier[] LoaderTags = ["turretammosource".ToIdentifier(), "depthchargeammosource".ToIdentifier()];

    internal static void Reset()
    {
        loading.Clear();
        timer = 0;
    }

    internal static void Update(float deltaTime, List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        try { Turrets(bots, sub, print); } catch (Exception e) { print($"боеприпасы: ошибка заряжания пушек: {e.Message}", Color.Red); }
        try { HandGuns(bots, print); } catch (Exception e) { print($"боеприпасы: ошибка перезарядки: {e.Message}", Color.Red); }
    }

    private static bool Spent(Item i) => i.Condition <= 0.01f;

    /// <summary>Loaders that want ammunition, each with the count of good rounds for it aboard.</summary>
    private static List<(ItemContainer Loader, int Rounds)> Hungry(Submarine sub)
    {
        var loaders = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && LoaderTags.Any(i.HasTag) && i.GetComponent<ItemContainer>() is not null)
            .Select(i => i.GetComponent<ItemContainer>()!).ToList();
        var loaderItems = loaders.Select(l => l.Item).ToHashSet();
        var result = new List<(ItemContainer, int)>();
        foreach (var l in loaders)
        {
            var inv = l.Inventory;
            var wants = inv.AllItems.Any(Spent) || inv.AllItems.Count() < l.Capacity;
            if (!wants) continue;
            var rounds = Item.ItemList.Count(i => !i.Removed && !Spent(i) && !i.OrderedToBeIgnored && i.Submarine == sub && l.CanBeContained(i)
                && (i.Container is null || !loaderItems.Contains(i.Container) && i.Container.GetComponent<Turret>() is null)
                && i.ParentInventory?.Owner is not Character);
            if (rounds > 0) result.Add((l, rounds));
        }
        return result;
    }

    private static void Turrets(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (!OrderPrefab.Prefabs.TryGet("loaditems".ToIdentifier(), out var prefab)) return;
        var hungry = Hungry(sub);
        // Drop the orders the mod gave: done, timed out, or the man is gone.
        foreach (var (who, since) in loading.ToList())
        {
            var order = who.CurrentOrders?.FirstOrDefault(o => o.Identifier == "loaditems" && o.OrderGiver is null);
            if (who.IsDead || who.Removed || order is null) { loading.Remove(who); continue; }
            if (hungry.Count == 0 || now - since > OrderTimeout)
            {
                who.SetOrder(order.GetDismissal(), isNewOrder: true, speak: false, force: true);
                loading.Remove(who);
                print($"боеприпасы: {who.Name} — заряжание окончено", null);
            }
        }
        if (hungry.Count == 0 || loading.Count > 0 || Outpost.Docked()) return;
        var alarm = Readiness.Current >= Readiness.Grade.Боевая;
        var officer = bots.Where(b => b.Submarine == sub && Life.Able(b) && b.HasBothHands && !b.LockHands && !SecurityBusy(b)
                && SecurityTeam.Guards(b, alarm) && SecurityTeam.Of(b) != SbRole.Hydro
                && !(b.CurrentOrders ?? new List<Order>()).Any(o => o.Identifier != "dismissed" && o.OrderGiver is not null))
            .OrderBy(SecurityTeam.GuardRank).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, hungry[0].Loader.Item.WorldPosition)).FirstOrDefault();
        if (officer is null) return;
        officer.SetOrder(new Order(prefab, "turretammo".ToIdentifier(), (Entity?)null, null).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
            isNewOrder: true, speak: false, force: true);
        loading[officer] = now;
        var names = string.Join(", ", hungry.Select(h => $"«{h.Loader.Item.Name}»").Distinct().Take(4));
        print($"боеприпасы: {officer.Name} — зарядить {names}", Color.LightBlue);
        Ustav.Report(officer, $"Иду заряжать: {names}.", Channel.Guard, identifier: "ntcslogistics.ammo.load".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    private static bool SecurityBusy(Character b) => b.AIController is HumanAIController ai
        && ai.ObjectiveManager.Objectives.Any(o => o is RescueObjective or ConfiscateObjective or EscortObjective or HydrophoneObjective or SweepObjective)
        || b.CurrentOrders?.Any(o => o.Identifier == "operateweapons") == true;

    private static void HandGuns(List<Character> bots, Action<string, Color?> print)
    {
        foreach (var b in bots)
        {
            if (b.Inventory is null || !Life.Able(b) || b.IsHandcuffed) continue;
            if (b.AIController is HumanAIController ai && ai.ObjectiveManager.CurrentObjective is AIObjectiveCombat) continue;
            foreach (var gun in b.Inventory.FindAllItems(i => i.GetComponent<RangedWeapon>() is not null, recursive: true))
            {
                if (gun.GetComponent<ItemContainer>() is not { } mag || Blasts.BlastGun(gun)) continue;
                var inside = mag.Inventory.AllItems.ToList();
                if (inside.Any(i => !Spent(i))) continue;   // still loaded
                var fresh = b.Inventory.FindAllItems(i => i != gun && !Spent(i) && mag.CanBeContained(i) && i.Container != gun
                        && !Blasts.BlastAmmo(i.Prefab), recursive: true)
                    .OrderByDescending(i => i.Condition).FirstOrDefault();
                if (fresh is null) continue;
                foreach (var spent in inside)
                    if (!b.Inventory.TryPutItem(spent, b, CharacterInventory.AnySlot)) spent.Drop(b);
                if (mag.Inventory.TryPutItem(fresh, b))
                    print($"боеприпасы: {b.Name} перезарядил «{gun.Name}» ({fresh.Name})", null);
            }
        }
    }

    internal static IEnumerable<string> Describe(Submarine? sub)
    {
        if (sub is null) yield break;
        var h = Hungry(sub);
        yield return h.Count == 0 ? "заряжатели: всё полно (или нечем заряжать)" : "заряжатели: ждут — " + string.Join(", ", h.Select(x => $"{x.Loader.Item.Name} (есть {x.Rounds})"));
        foreach (var (who, since) in loading) yield return $"  заряжает: {who.Name}, {(int)(Timing.TotalTime - since)} с";
    }
}
