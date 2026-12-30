using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A visiting sub kept by its own crew, as ours is by ours: they put out fires, weld the holes, mend what breaks, pump the water out, feed
/// the reactor, tend their wounded, and stand at their posts when all is well. On 30 Dec the Nikitandr (a captain and guards, not one
/// welding tool) lay flooded to the ceiling for ten minutes and nobody lifted a hand.
/// </summary>
internal static class ShipCare
{
    private sealed class State
    {
        internal double NextLook, NextPosts, NextReactor, NextReport, NextCharge;
        internal readonly Dictionary<(ushort, ushort), double> Given = new();
        internal readonly HashSet<ushort> Tooled = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RkkfVisit, State> states = new();

    /// <summary>Tenths of the whole volume in the ballast that keep a sub level (the game's own figure).</summary>
    private const float Neutral = SubmarineBody.NeutralBallastPercentage;

    /// <summary>The ballast rooms of a sub: those with a pump the helm works, or named so.</summary>
    internal static List<Hull> Ballast(Submarine sub)
    {
        var fed = Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<Steering>() is not null)
            .SelectMany(i => i.Connections ?? new List<Connection>()).Where(c => c.Name == "velocity_y_out")
            .SelectMany(c => c.Recipients).Select(r => r.Item).ToHashSet();
        var rooms = Item.ItemList.Where(i => i.Submarine == sub && i.CurrentHull is not null && i.GetComponent<Pump>() is not null
                && (fed.Contains(i) || (i.CurrentHull.RoomName ?? "").Contains("ballast", StringComparison.OrdinalIgnoreCase)
                    || i.CurrentHull.DisplayName.Value.Contains("балласт", StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.CurrentHull).Distinct().ToList();
        // A tank drawn as several joined rooms is one tank to its pump: the Coalition's patrol boat has it so, and all its water went into one of them.
        var whole = new List<Hull>();
        foreach (var room in rooms)
        {
            var joined = new List<Hull>();
            room.GetLinkedHulls(joined, true);
            foreach (var h in joined.Append(room)) if (!whole.Contains(h)) whole.Add(h);
        }
        return whole;
    }

    /// <summary>How full the ballast stands (0–1).</summary>
    internal static float BallastFill(Submarine sub)
    {
        var rooms = Ballast(sub);
        var volume = rooms.Sum(h => h.Volume);
        return volume <= 0 ? 0 : rooms.Sum(h => h.WaterVolume) / volume;
    }

    /// <summary>
    /// The rooms dry, the ballast filled just enough to hang level. All rooms used to be emptied, the ballast with them: the sub came out
    /// light as a cork, shot up at 5–7 (30 Dec, 01:08) and broke against the roof of the passage.
    /// </summary>
    internal static void Trim(Submarine sub)
    {
        var ballast = Ballast(sub);
        var hulls = Hull.HullList.Where(h => h.Submarine == sub).ToList();
        foreach (var h in hulls)
        {
            h.OxygenPercentage = 100;
            if (h.WaterVolume > 0 && !ballast.Contains(h)) h.WaterVolume = 0;
        }
        var room = ballast.Sum(h => h.Volume);
        if (room <= 0) return;
        var share = Math.Clamp(hulls.Sum(h => h.Volume) * Neutral / room, 0, 0.95f);
        foreach (var h in ballast) h.WaterVolume = h.Volume * share;
    }

    private static bool Working(AIObjective o) => o is AIObjectiveFixLeak or AIObjectiveRepairItem or AIObjectiveExtinguishFire
        or EvacuateObjective or BoardObjective or SabotageObjective or MiningObjective or GatherObjective or AIObjectiveCombat;

    internal static void Update(RkkfVisit visit)
    {
        var s = states.GetOrCreateValue(visit);
        var now = Timing.TotalTime;
        if (now < s.NextLook) return;
        s.NextLook = now + 2;
        var sub = visit.Sub;
        if (sub.Removed || Rkkf.Hidden(sub)) return;
        // The small ones have no reactor: their batteries last the whole way. Run down after twenty minutes, they stopped the ballast pumps, and she hung or sank.
        if (now >= s.NextCharge)
        {
            s.NextCharge = now + 10;
            var own = Item.ItemList.Where(i => i.Submarine == sub).ToList();
            if (own.All(i => i.GetComponent<Reactor>() is null))
                foreach (var i in own)
                    if (i.GetComponent<PowerContainer>() is { } battery && i.Condition > 0
                        // Not the guns' capacitors: those charge from the grid as they should.
                        && !i.Prefab.Identifier.Value.Contains("capacitor", StringComparison.OrdinalIgnoreCase)) battery.Charge = battery.GetCapacity();
        }
        var able = visit.Crew.Where(c => !c.IsDead && !c.Removed && !c.IsIncapacitated && !c.IsHandcuffed && c.Submarine == sub && c.AIController is HumanAIController).ToList();
        if (able.Count == 0) return;
        foreach (var c in able) Equip(c, s);

        var free = able.Where(c => !((HumanAIController)c.AIController).ObjectiveManager.Objectives.Any(Working)
            && ((HumanAIController)c.AIController).ObjectiveManager.CurrentObjective is not AIObjectiveCombat).ToList();
        // The commander keeps the helm while there is anybody else; the hands who know the work first, those at the guns last.
        if (able.Count > 2 && visit.Commander is { } boss) free.Remove(boss);
        bool AtGun(Character c) => c.CurrentOrders?.Any(o => o.Identifier == "operateweapons") == true;
        bool Taken<T>(Func<T, bool> same) where T : AIObjective => able.Any(c => ((HumanAIController)c.AIController).ObjectiveManager.Objectives.OfType<T>().Any(same));
        bool Give(Func<Character, float> rank, Entity target, Vector2 at, Func<Character, AIObjectiveManager, AIObjective> make)
        {
            // Only where he gets to without leaving the hull: two of the Hemulen swam round her outside in their shirts to mend a generator.
            var place = target as Hull ?? (target as Item)?.CurrentHull ?? (target as Gap)?.linkedTo.OfType<Hull>().FirstOrDefault(h => h.Submarine == sub);
            var man = free.Where(c => place is not null && Access.CanReach(c, place)).Where(c => !s.Given.TryGetValue((c.ID, target.ID), out var t) || now - t > 25 || now < t)
                .OrderBy(c => rank(c) + (AtGun(c) ? 3 : 0)).ThenBy(c => Vector2.DistanceSquared(c.WorldPosition, at)).FirstOrDefault();
            if (man is null) return false;
            s.Given[(man.ID, target.ID)] = now;
            free.Remove(man);
            var manager = ((HumanAIController)man.AIController).ObjectiveManager;
            // The game's people of a station stand where they are told to: with work to do they are let go.
            if (manager.ForcedOrder is not null) manager.ClearForcedOrder();
            manager.AddObjective(make(man, manager));
            return true;
        }
        float Hands(Character c) => c.HasJob("mechanic") ? 0 : c.HasJob("engineer") ? 1 : c.HasJob("medicaldoctor") ? 2.5f : 2;

        foreach (var h in Hull.HullList.Where(h => h.Submarine == sub && h.FireSources.Count > 0).ToList())
            if (!Taken<AIObjectiveExtinguishFire>(o => Burning(o) == h)) Give(Hands, h, h.WorldPosition, (c, m) => new AIObjectiveExtinguishFire(c, h, m));

        var leaks = RkkfVisit.Leaks(sub);
        foreach (var leak in leaks.OrderByDescending(g => g.Size * g.Open).Take(8))
            if (!Taken<AIObjectiveFixLeak>(o => o.Leak == leak)) Give(Hands, leak, leak.WorldPosition, (c, m) => new AIObjectiveFixLeak(leak, c, m, isPriority: true));

        var broken = Item.RepairableItems.Where(i => !i.Removed && i.Submarine == sub && i.CurrentHull is { FireSources.Count: 0 }
            && i.Repairables.Any(r => r.IsBelowRepairThreshold)).OrderBy(Order).Take(8).ToList();
        foreach (var item in broken)
            if (!Taken<AIObjectiveRepairItem>(o => o.Item == item))
            {
                var electric = item.Repairables.Any(r => r.RequiredSkills.Any(k => k.Identifier == "electrical"));
                Give(c => electric ? c.HasJob("engineer") ? 0 : Hands(c) + 1 : Hands(c), item, item.WorldPosition, (c, m) => new AIObjectiveRepairItem(c, item, m, isPriority: true));
            }

        Drain(sub);
        SteamPipes.Visitors(sub, able, (line, colour) => visit.Print($"«{visit.Name}»: {line}", colour));
        if (now >= s.NextReactor) { s.NextReactor = now + 10; Feed(sub); }
        if (now >= s.NextPosts) { s.NextPosts = now + 30; Posts(visit, free); }
        if (now >= s.NextReport)
        {
            s.NextReport = now + 60;
            // How she sails, for the log file: with this it is seen what is the matter when one of them hangs or sinks.
            NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, $"ход «{visit.Name}»: {visit.State}; скорость {sub.Velocity.X:0.0} / {sub.Velocity.Y:0.0}, глубина {(int)sub.RealWorldDepth} м, "
                + $"до нас {(Submarine.MainSub is { } us ? (int)(Vector2.Distance(us.WorldPosition, sub.WorldPosition) / 100) : 0)} м, балласт {BallastFill(sub) * 100:0}%, вода {RkkfVisit.Flooding(sub) * 100:0}%"
                + $"{(broken.Count > 0 ? $"; сломано: {string.Join(", ", broken.Select(i => i.Name).Distinct())}" : "")}");
            if (leaks.Count > 0 || broken.Count > 0)
            visit.Print($"«{visit.Name}»: экипаж за работой — пробоин {leaks.Count}, поломок {broken.Count}, воды {RkkfVisit.Flooding(sub) * 100:0}%, на ногах {able.Count}", null);
        }
    }

    private static readonly System.Reflection.FieldInfo? FireHull = typeof(AIObjectiveExtinguishFire).GetFields(System.Reflection.BindingFlags.Instance
        | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).FirstOrDefault(f => f.FieldType == typeof(Hull));
    private static Hull? Burning(AIObjectiveExtinguishFire o) => FireHull?.GetValue(o) as Hull;

    /// <summary>What a sub cannot live without first: reactor, junction boxes, engines, pumps, oxygen; the rest after.</summary>
    private static int Order(Item i) => i.GetComponent<Reactor>() is not null ? 0 : i.GetComponent<PowerTransfer>() is not null ? 1
        : i.GetComponent<Pump>() is not null ? 2 : i.GetComponent<Steering>() is not null ? 3 : i.Components.Any(c => c.GetType().Name is "Engine" or "OxygenGenerator") ? 3 : 5;

    /// <summary>The tools of the trade, once each: a welder with fuel, a wrench, a screwdriver, an extinguisher for those who work with their hands.</summary>
    private static void Equip(Character c, State s)
    {
        if (c.Inventory is not { } inv || !s.Tooled.Add(c.ID)) return;
        bool Has(string id) => inv.FindItemByIdentifier(id.ToIdentifier(), recursive: true) is not null;
        void Put(string id, Action<Item>? then = null)
        {
            if (!Has(id) && ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p)) Entity.Spawner?.AddItemToSpawnQueue(p, inv, onSpawned: then);
        }
        Put("weldingtool", tool =>
        {
            if (tool.OwnInventory is { } own && ItemPrefab.Prefabs.TryGet("weldingfueltank".ToIdentifier(), out var fuel)) Entity.Spawner?.AddItemToSpawnQueue(fuel, own);
        });
        Put("screwdriver");
        Put("wrench");
        if (c.HasJob("mechanic") || c.HasJob("engineer")) Put("extinguisher");
        // The game's own order: tend whoever is hurt aboard.
        if (c.HasJob("medicaldoctor") && OrderPrefab.Prefabs.TryGet("rescue".ToIdentifier(), out var rescue))
            c.SetOrder(rescue.CreateInstance(OrderPrefab.OrderTargetType.Entity).WithManualPriority(CharacterInfo.HighestManualOrderPriority), isNewOrder: true, speak: false, force: true);
        if (c.HasJob("medicaldoctor") && !Has("antibleeding1") && ItemPrefab.Prefabs.TryGet("antibleeding1".ToIdentifier(), out var bandage))
            for (var n = 0; n < 4; n++) Entity.Spawner?.AddItemToSpawnQueue(bandage, inv);
    }

    /// <summary>The bilge pumps out of the rooms that took water (the ballast is the helm's).</summary>
    private static void Drain(Submarine sub)
    {
        var ballast = Ballast(sub);
        foreach (var item in Item.ItemList)
        {
            if (item.Submarine != sub || item.CurrentHull is not { } room || ballast.Contains(room) || item.Condition <= 0 || item.GetComponent<Pump>() is not { } pump) continue;
            if (room.WaterPercentage < 5) continue;
            pump.FlowPercentage = -100;
            pump.IsActive = true;
        }
    }

    /// <summary>A spent reactor gets a fresh rod, the empty ones go.</summary>
    private static void Feed(Submarine sub)
    {
        foreach (var item in Item.ItemList.Where(i => i.Submarine == sub && i.Condition > 0 && i.GetComponent<Reactor>() is not null).ToList())
        {
            var reactor = item.GetComponent<Reactor>()!;
            ReactorGuard.Visitors.Add(item);
            if (item.OwnInventory is { } slots)
            {
                var rods = slots.AllItems.ToList();
                if (rods.Sum(r => r.Condition) < 15 && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rod))
                {
                    foreach (var spent in rods.Where(r => r.Condition <= 0)) Entity.Spawner?.AddEntityToRemoveQueue(spent);
                    Entity.Spawner?.AddItemToSpawnQueue(rod, slots, spawnIfInventoryFull: false);
                }
            }
            if (!reactor.PowerOn) { reactor.PowerOn = true; reactor.AutoTemp = true; }
        }
    }

    /// <summary>With nothing to mend: the commander at the helm, an engineer by the reactor, the others walk their rounds of the machines.</summary>
    private static void Posts(RkkfVisit visit, List<Character> free)
    {
        void Send(Character c, Item? post)
        {
            if (post is null || c.AIController is not HumanAIController ai || Vector2.Distance(c.WorldPosition, post.WorldPosition) < 250) return;
            if (ai.ObjectiveManager.CurrentObjective is not (null or AIObjectiveIdle)) return;
            ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(post, c, ai.ObjectiveManager, getDivingGearIfNeeded: false));
        }
        if (visit.Commander is { } boss && boss.Submarine == visit.Sub) Send(boss, visit.Helm?.Item);
        if (free.FirstOrDefault(c => c.HasJob("engineer")) is { } engineer)
            Send(engineer, Item.ItemList.FirstOrDefault(i => i.Submarine == visit.Sub && i.GetComponent<Reactor>() is not null));
        var machines = Item.RepairableItems.Where(i => !i.Removed && i.Submarine == visit.Sub && i.CurrentHull is not null).ToList();
        if (machines.Count == 0) return;
        foreach (var c in free.Where(c => c.HasJob("mechanic") && Rand.Value() < 0.5f)) Send(c, machines[Rand.Int(machines.Count)]);
    }
}
