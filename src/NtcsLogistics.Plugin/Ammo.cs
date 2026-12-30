using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Security keeps the guns fed.
/// <list type="bullet">
/// <item><b>Turret loaders.</b> Every 5 s: a loader of a gun or of a depth-charge tube on the main sub with an empty slot or a spent
/// box, and good ammunition for it aboard (in a cabinet, on the floor — the boxes bought at the outpost lie by the loaders) — an
/// officer carries it there himself (<see cref="ReloadObjective"/>), an empty gun before a half-full one, up to two men at once: the
/// guard first, then a gunner whose own gun is closed to bots, then (no alarm) any gunner. Not at an outpost: after undocking.
/// Nuclear rounds are not loaded by bots (<see cref="Blasts"/>). A gun that is empty with nothing aboard for it is reported.</item>
/// <item><b>Hand guns.</b> Every 5 s: an officer not fighting whose gun is empty (no magazine, or a spent one) and who carries a
/// good magazine or rounds for it puts them in; the spent magazine goes into his pockets, or on the floor when they are full.</item>
/// </list>
/// Nothing of it happened before: the game's bots reload a gun only in a fight, and nobody loaded the turrets without an order.
/// </summary>
internal static class Ammo
{
    private const float Interval = 5;
    private const int Loaders = 2;
    private static float timer;
    /// <summary>Who is loading what (for the log when it ends).</summary>
    private static readonly Dictionary<Character, ReloadObjective> loading = new();
    /// <summary>A man who could not do it, and the loader: not again for a minute.</summary>
    private static readonly Dictionary<(ushort, ushort), double> failed = new();
    private static readonly HashSet<ushort> special = new();
    /// <summary>Loaders reported as empty with nothing aboard for them.</summary>
    private static readonly HashSet<ushort> dry = new();
    private static readonly Identifier[] LoaderTags = ["turretammosource".ToIdentifier(), "depthchargeammosource".ToIdentifier()];

    internal static void Reset()
    {
        loading.Clear();
        failed.Clear();
        dry.Clear();
        special.Clear();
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

    internal static bool Spent(Item i) => i.Condition <= 0.01f;

    internal static bool Loader(Item i) => LoaderTags.Any(i.HasTag);

    internal static bool InLoader(Item i) => i.Container is { } c && (LoaderTags.Any(c.HasTag) || c.GetComponent<Turret>() is not null);

    /// <summary>An empty slot or a spent round.</summary>
    internal static bool Wants(ItemContainer loader) =>
        loader.Inventory.AllItems.Any(Spent) || loader.Inventory.AllItems.Count() < loader.Capacity;

    private static bool Empty(ItemContainer loader) => loader.Inventory.AllItems.All(Spent);

    /// <summary>Good rounds aboard this loader takes, that nobody carries and no other loader holds.</summary>
    internal static IEnumerable<Item> RoundsFor(ItemContainer loader, Submarine? sub) => Item.ItemList.Where(i => !i.Removed && !Spent(i)
        && !i.OrderedToBeIgnored && i.Submarine == sub && i != loader.Item && loader.CanBeContained(i) && (!Blasts.Nuclear(i.Prefab) || RailNuke.On && RailNuke.Shell(i.Prefab)) && !InLoader(i) && !Cargo.Is(i)
        && i.GetRootInventoryOwner() is not Character);

    /// <summary>A gun fed from loaders, and all of them empty at this moment.</summary>
    internal static bool Dry(Item gun, Turret turret)
    {
        if (turret.LaunchWithoutProjectile) return false;
        var loaders = gun.linkedTo.OfType<Item>().Append(gun).Where(Loader).Select(i => i.GetComponent<ItemContainer>()).OfType<ItemContainer>().ToList();
        return loaders.Count > 0 && loaders.All(Empty);
    }

    /// <summary>A gun with every loader of it empty and nothing aboard the bots may put in.</summary>
    internal static bool NothingFor(Item gun, Submarine sub)
    {
        var loaders = gun.linkedTo.OfType<Item>().Concat(Item.ItemList.Where(i => i.linkedTo.Contains(gun))).Distinct()
            .Where(i => LoaderTags.Any(i.HasTag)).Select(i => i.GetComponent<ItemContainer>()).OfType<ItemContainer>().ToList();
        return loaders.Count > 0 && loaders.All(l => Empty(l) && !RoundsFor(l, sub).Any()
            // One in somebody's hands is on its way here.
            && !SubCache.GetOurBots().Any(b => b.Inventory?.AllItems.Any(i => l.CanBeContained(i) && !Blasts.Nuclear(i.Prefab)) == true));
    }

    /// <summary>Another man is already on his way to this very box.</summary>
    internal static bool Claimed(Item i, ReloadObjective me) => loading.Values.Any(o => o != me && !o.Abandon && !o.IsCompleted && o.Round == i);

    private static List<ItemContainer> AllLoaders(Submarine sub) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && LoaderTags.Any(i.HasTag))
        .Select(i => i.GetComponent<ItemContainer>()).OfType<ItemContainer>().Where(Ours).ToList();

    /// <summary>
    /// Not a loader a hand weapon was put into (the Legat's surgery coilgun fires a syringe gun): it stays as the players set it up, also
    /// after the weapon is taken out.
    /// </summary>
    private static bool Ours(ItemContainer l)
    {
        if (FarFire.HandWeaponIn(l)) special.Add(l.Item.ID);
        return !special.Contains(l.Item.ID);
    }

    /// <summary>Loaders that want ammunition, each with the count of good rounds for it aboard: the empty ones first.</summary>
    private static List<(ItemContainer Loader, int Rounds)> Hungry(Submarine sub) => AllLoaders(sub).Where(Wants)
        .Select(l => (Loader: l, Rounds: RoundsFor(l, sub).Count())).Where(x => x.Rounds > 0)
        .OrderBy(x => Empty(x.Loader) ? 0 : 1).ToList();

    private static string Where(ItemContainer l) => $"«{l.Item.Name}» ({l.Item.CurrentHull?.DisplayName.Value ?? "?"})";

    private static void Turrets(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        foreach (var (who, job) in loading.ToList())
        {
            var alive = !who.IsDead && !who.Removed && who.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Contains(job);
            if (alive && !job.IsCompleted && !job.Abandon && now - job.Since > 90)
                job.Give($"полторы минуты занят другим ({((HumanAIController)who.AIController).ObjectiveManager.CurrentObjective?.GetType().Name.Replace("AIObjective", "") ?? "—"})");
            if (alive && !job.IsCompleted && !job.Abandon) continue;
            loading.Remove(who);
            if (job.IsCompleted) { print($"боеприпасы: {who.Name} зарядил {Where(job.Loader)} — {job.Loaded} шт.", Color.LightGreen); continue; }
            failed[(who.ID, job.Loader.Item.ID)] = now;
            print($"боеприпасы: {who.Name} не зарядил {Where(job.Loader)} — {job.Problem ?? "сняли с дела"}{(job.Loaded > 0 ? $" (успел {job.Loaded})" : "")}", Color.Orange);
        }
        Dry(bots, sub, print);
        if (Outpost.Docked()) return;
        var alarm = Readiness.Current >= Readiness.Grade.Боевая;
        foreach (var (loader, rounds) in Hungry(sub))
        {
            if (loading.Count >= Loaders) return;
            if (loading.Values.Any(o => o.Loader == loader)) continue;
            var officer = bots.Where(b => b.Submarine == sub && Life.Able(b) && b.HasBothHands && !b.LockHands && !loading.ContainsKey(b) && !SecurityBusy(b)
                    && !(failed.TryGetValue((b.ID, loader.Item.ID), out var at) && now - at < 60)
                    && SecurityTeam.Of(b) != SbRole.Hydro && (SecurityTeam.Guards(b, alarm) || Idle(b))
                    && !(b.CurrentOrders ?? new List<Order>()).Any(o => o.Identifier != "dismissed" && o.OrderGiver is not null))
                .OrderBy(b => SecurityTeam.Of(b) == SbRole.Gunner && Idle(b) ? 1 : SecurityTeam.GuardRank(b) * 2)
                .ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, loader.Item.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController mind) continue;
            var job = new ReloadObjective(officer, mind.ObjectiveManager, loader);
            mind.ObjectiveManager.AddObjective(job);
            loading[officer] = job;
            print($"боеприпасы: {officer.Name} — зарядить {Where(loader)}{(Empty(loader) ? ", пусто" : "")}, есть {rounds}", Color.LightBlue);
            Ustav.Report(officer, $"Иду заряжать: «{loader.Item.Name}»{(Empty(loader) ? " — пусто" : "")}.", Channel.Guard, identifier: "ntcslogistics.ammo.load".ToIdentifier(), minDurationBetweenSimilar: 60);
        }
    }

    /// <summary>A gunner with nothing to do: every gun of his is closed to bots now (torpedoes and missiles at a small or near target).</summary>
    private static bool Idle(Character b) => SecurityTeam.Of(b) == SbRole.Gunner && SecurityTeam.SectorOf(b) is { Count: > 0 } mine
        && mine.All(p => p.Guns.All(g => g.Item.OrderedToBeIgnored));

    /// <summary>An empty loader with nothing aboard for it: said once, and again after it has been filled and emptied.</summary>
    private static void Dry(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        foreach (var l in AllLoaders(sub))
        {
            if (!Empty(l)) { dry.Remove(l.Item.ID); continue; }
            if (dry.Contains(l.Item.ID) || RoundsFor(l, sub).Any()) continue;
            dry.Add(l.Item.ID);
            print($"боеприпасы: {Where(l)} пуст, и заряжать нечем — на борту нет подходящих", Color.OrangeRed);
            if (bots.FirstOrDefault(b => Life.Able(b)) is { } voice)
                Ustav.Report(voice, $"«{l.Item.Name}» пуст, боеприпасов к нему на борту нет.", Channel.Guard, identifier: $"ntcslogistics.ammo.dry.{l.Item.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
        }
    }

    private static bool SecurityBusy(Character b) => b.AIController is HumanAIController ai
        && ai.ObjectiveManager.Objectives.Any(o => o is CasualtyObjective or RescueObjective or ConfiscateObjective or EscortObjective or HydrophoneObjective or SweepObjective)
        || b.CurrentOrders?.Any(o => o.Identifier == "operateweapons") == true && !Idle(b);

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
        foreach (var l in AllLoaders(sub))
        {
            var inside = l.Inventory.AllItems.Where(i => !Spent(i)).GroupBy(i => i.Name).Select(g => $"{g.Key} ×{g.Count()} ({g.Average(i => i.ConditionPercentage):0}%)");
            yield return $"{Where(l)}: {(Empty(l) ? "ПУСТО" : string.Join(", ", inside))}, на борту ещё {RoundsFor(l, sub).Count()}";
        }
        foreach (var (who, job) in loading) yield return $"  заряжает: {who.Name} → {Where(job.Loader)}, положил {job.Loaded}";
    }
}
