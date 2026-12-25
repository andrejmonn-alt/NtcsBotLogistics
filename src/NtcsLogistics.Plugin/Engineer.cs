using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>The submarine's money rule for every role: the crew's bank never goes below this, except for what is urgent.</summary>
internal static class Budget
{
    internal const int BankReserve = 3000;

    /// <summary>How much may be spent now: everything above the reserve, or the whole bank when it is urgent.</summary>
    internal static int Spendable(CampaignMode campaign, bool urgent) =>
        urgent ? campaign.Bank.Balance : Math.Max(0, campaign.Bank.Balance - BankReserve);
}

/// <summary>
/// The engineer bot: repairs what has broken (condition 0) — pumps first — one item at a time, to full condition, with the game's
/// own repair behaviour. He does not stand at the reactor. At an outpost he buys fuel rods when fewer than 5 are aboard. Bots only;
/// runs where the game runs the bots' AI.
/// </summary>
internal static class Engineer
{
    private const string Job = "engineer";
    private const float Interval = 5;
    internal const int MinFuelRods = 5;
    /// <summary>
    /// The rods the engineer handles, in the order he prefers them when the reactor is empty: uranium, thorium, fulgurium. The volatile
    /// fulgurium rod is never put in (it can blow the reactor up), nor bought.
    /// </summary>
    internal static readonly string[] FuelRods = ["fuelrod", "thoriumfuelrod", "fulguriumfuelrod"];

    private static float timer;

    internal static IEnumerable<Character> Bots() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(Job))
        // An RKKF intern engineer aboard (this round only) works with ours.
        .Concat(Practice.Engineers);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        Airlocks.Update(sub, print);

        // Refuelling first (one engineer does it): no fuel, no power for anything else.
        var reactor = SubCache.GetReactorContainer(sub);   // shared cache (tester's fix)
        AutoControl(sub, print);
        // A respected engineer: a free assistant or mechanic carries the rods for him (he stays at his repairs).
        var helper = Character.CharacterList.Any(e => e.HasJob("engineer") && e.IsOurCrew() && Esteem.Respected(e))
            ? Character.CharacterList.FirstOrDefault(h => h.IsBot && !h.IsDead && !h.IsIncapacitated && h.IsOurCrew() && h.Submarine == sub
                && (h.HasJob("assistant") && h != Navigator.Bot() || h.HasJob("mechanic"))
                && h.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle })
            : null;
        if (reactor is not null && RefuelObjective.Needed(reactor, sub)
            && !Character.CharacterList.Any(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is RefuelObjective))
            && (helper ?? Bots().FirstOrDefault())?.AIController is HumanAIController refueller)
        {
            refueller.ObjectiveManager.AddObjective(new RefuelObjective(refueller.Character, refueller.ObjectiveManager, reactor));
            if (helper is not null) helper.Speak("Стержни поднесу, товарищ инженер!", identifier: $"ntcslogistics.rodhelp.{helper.ID}".ToIdentifier(), minDurationBetweenSimilar: 300);
        }

        // Air and suits: empty tanks to the refill shelves, missing tanks and suits made in the fabricator (EngineerGear).
        EngineerGear.Update(sub, print);

        var taken = Bots().SelectMany(Repairing).ToHashSet();
        foreach (var engineer in Bots())
        {
            if (engineer.AIController is not HumanAIController ai) continue;
            DropReactorOrder(engineer);
            if (ai.ObjectiveManager.Objectives.Any(o => o is EngineerRepairObjective or RefuelObjective)) continue;

            var broken = Broken(sub, engineer).FirstOrDefault(i => !taken.Contains(i) && !(gaveUp.TryGetValue(i, out var until) && Timing.TotalTime < until));
            if (broken is null) continue;
            taken.Add(broken);
            // Sent to the same broken item again within 30 s and it is no better: he cannot fix it (no parts, no way through) — leave
            // it for 3 minutes. Before, three engineers took turns at a dead junction box every few seconds.
            if (sentTo.TryGetValue(broken, out var last) && Timing.TotalTime - last.At < 30 && broken.Condition <= last.Condition + 0.5f)
            {
                gaveUp[broken] = Timing.TotalTime + 180;
                print($"{engineer.Name}: «{broken.Name}» не чинится — оставлю на 3 минуты", Color.Orange);
                continue;
            }
            sentTo[broken] = (Timing.TotalTime, broken.Condition);
            ai.ObjectiveManager.AddObjective(new EngineerRepairObjective(engineer, ai.ObjectiveManager, broken));
            print($"{engineer.Name}: иду чинить {broken.Name} ({(int)broken.ConditionPercentage}%)", Color.LightBlue);
        }
    }

    private static readonly Dictionary<Item, (double At, float Condition)> sentTo = new();

    /// <summary>
    /// Nobody stands at the reactor (the mod withdrew that order), so it must run by itself: with its automatic control off it heated up
    /// to a meltdown — «Реактор! Мы взорвёмся!», fires in the engine room, every junction box at 0%, and 80 s into the round the
    /// explosion tore 18 holes in the Legat (17:02). While no player is at its controls the automatic control is kept on.
    /// </summary>
    private static void AutoControl(Submarine sub, Action<string, Color?> print)
    {
        foreach (var r in Item.ItemList.Where(i => i.Submarine == sub && !i.Removed).Select(i => i.GetComponent<Reactor>()).Where(r => r is not null))
        {
            // A player who set it himself (switched the automatic off — to run it by hand, or to blow it up) is left alone.
            if (r!.AutoTemp || r.LastUserWasPlayer || Character.CharacterList.Any(c => !c.IsBot && !c.IsDead && c.SelectedItem == r.Item)) continue;
            r.AutoTemp = true;
            if (!r.PowerOn && r.AvailableFuel > 0) r.PowerOn = true;
            print($"инженер: автоматика реактора была выключена — включена (температура {r.Temperature:0}%)", Color.Orange);
        }
    }

    private static IEnumerable<Item> Repairing(Character engineer) =>
        engineer.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<EngineerRepairObjective>().Select(o => o.Target)
            : Enumerable.Empty<Item>();

    /// <summary>Items of the crew's own sub below their repair threshold: pumps first, then the most damaged.</summary>
    /// <summary>
    /// Broken items of the crew's own sub (condition 0 — not merely worn below a percentage) that the game itself would let this bot repair and that his skills
    /// can actually fix (not one he would fail at), minus those he just gave up on: pumps first, then the most damaged.
    /// </summary>
    internal static IEnumerable<Item> Broken(Submarine sub, Character engineer) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine is { } where && (where == sub || sub.IsConnectedTo(where)) && where.Info is { IsPlayer: true }
            && i.Condition <= 0 && !i.IgnoreByAI(engineer) && i.HasAccess(engineer)
            && AIObjectiveRepairItems.IsValidTarget(i, engineer)
            && i.Repairables.Average(r => r.DegreeOfSuccess(engineer)) > 0.4f
            && !(gaveUp.TryGetValue(i, out var until) && Timing.TotalTime < until))
        .OrderBy(i => i.GetComponent<Pump>() is not null ? 0 : 1)
        .ThenBy(i => i.ConditionPercentage);

    /// <summary>Items a repair was abandoned on (out of reach, breaking faster than he repairs, someone better at it): left for 2 minutes.</summary>
    private static readonly Dictionary<Item, double> gaveUp = new();
    internal static void GaveUp(Item item) => gaveUp[item] = Timing.TotalTime + 120;

    /// <summary>
    /// Fuel rods aboard that still have fuel: in the reactor, in cabinets and in the crew's pockets alike (unlike the medicine count,
    /// a rod in the reactor is not "taken" — it is exactly the stock that matters).
    /// </summary>
    internal static int CountFuelRods(Submarine sub) => Item.ItemList.Count(i => i.Condition > 0
        && FuelRods.Contains(i.Prefab.Identifier.Value, StringComparer.OrdinalIgnoreCase) && Shop.Aboard(i, sub));

    /// <summary>
    /// The engineer no longer stands at the reactor: a reactor order the mod gave earlier (no player gave it) is withdrawn, also
    /// from older saves. An order a player gives him stays.
    /// </summary>
    private static void DropReactorOrder(Character engineer)
    {
        if (engineer.CurrentOrders?.FirstOrDefault(o => o.Identifier == "operatereactor" && o.OrderGiver is null) is not { } order) return;
        engineer.SetOrder(order.GetDismissal(), isNewOrder: true, speak: false, force: true);
    }

    /// <summary>
    /// At an outpost: fuel rods up to 5 aboard (counting the ones in the reactor), the cheapest kind on sale. Paid from the bank above
    /// its 3000 mk reserve — or from all of it when no rod is left at all.
    /// </summary>
    internal static string? BuyFuel(CampaignMode campaign)
    {
        if (Bots().FirstOrDefault() is not { } engineer || Submarine.MainSub is not { } sub) return null;
        var have = CountFuelRods(sub);
        // Spent rods are filled up, not thrown away: first what goes into them (much cheaper than a new rod).
        var refill = "";
        foreach (var (rod, core) in new[] { ("fuelrod", "uranium"), ("thoriumfuelrod", "thorium"), ("fulguriumfuelrod", "fulgurium") })
        {
            var spent = Item.ItemList.Count(i => i.Prefab.Identifier == rod && i.ConditionPercentage <= EngineerGear.EmptyBelow && Shop.Aboard(i, sub));
            if (spent == 0) continue;
            var stock = Census.FindOwnUnits([core], engineer).Count();
            var paid = Shop.Buy(campaign, p => p.Identifier == core, Math.Min(spent, 6) - stock, urgent: false,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, engineer.WorldPosition, onSpawned: Census.MarkOwned));
            if (paid is { Count: > 0 } b) refill += $"; на перезарядку {spent} пустых — {b.Name} ×{b.Count} за {b.Paid} мк";
            have += Math.Min(spent, stock + (paid?.Count ?? 0));
        }
        // None with fuel in it now: at least one ready rod, whatever can be filled up later.
        if (CountFuelRods(sub) == 0) have = 0;
        if (have >= MinFuelRods) return $"стоянка, инженер: топливных стержней {have} — хватает{refill}";
        // The kind the reactor runs on, where it is sold; else any (the cheapest) of the three.
        var reactorBox = Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<Reactor>() is not null).Select(i => i.GetComponent<ItemContainer>()).FirstOrDefault(c => c is not null);
        var kind = reactorBox?.Inventory.AllItems.Where(r => FuelRods.Contains(r.Prefab.Identifier.Value, StringComparer.OrdinalIgnoreCase))
            .GroupBy(r => r.Prefab.Identifier.Value).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var bought = (kind is null ? null : Shop.Buy(campaign, p => p.Identifier == kind, MinFuelRods - have, urgent: have == 0,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, engineer.WorldPosition, onSpawned: Census.MarkOwned)))
            ?? Shop.Buy(campaign, p => FuelRods.Contains(p.Identifier.Value, StringComparer.OrdinalIgnoreCase), MinFuelRods - have,
            urgent: have == 0, p => Entity.Spawner?.AddItemToSpawnQueue(p, engineer.WorldPosition, onSpawned: Census.MarkOwned));
        if (bought is null) return $"стоянка, инженер: стержней {have}, но на станции их не продают";
        if (bought.Value.Count == 0) return $"стоянка, инженер: стержней {have}, но в банке нет денег сверх запаса {Budget.BankReserve} мк";
        engineer.Report($"Заявка: топливный стержень — {bought.Value.Count} — энергетика — {(have == 0 ? "критично" : "важно")}. Проведена.", identifier: "ntcslogistics.fuel".ToIdentifier(), minDurationBetweenSimilar: 30);
        return $"стоянка, инженер: куплено {bought.Value.Name} ×{bought.Value.Count} за {bought.Value.Paid} мк из общего банка (было {have}){refill}";
    }
}

/// <summary>
/// Repairs one item with the game's own repair behaviour, at a priority above orders
/// but below emergencies. Done when the item is above its repair threshold again.
/// </summary>
internal sealed class EngineerRepairObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics repair".ToIdentifier();
    internal Item Target { get; }

    private AIObjectiveRepairItem? repair;

    internal EngineerRepairObjective(Character character, AIObjectiveManager manager, Item target)
        : base(character, manager, priorityModifier: 1) => Target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Orders are 60–70; emergencies (fire, flooding, enemies) reach 90+. Pumps a little higher: they keep the sub dry.
        var basePriority = Target.GetComponent<Pump>() is not null ? 78 : 75;
        Priority = Abandon || IsCompleted ? 0 : basePriority;
        return Priority;
    }

    // Done when the game's repair is done — to full condition, not merely back above the threshold: stopping there left the item
    // to sink below it again a minute later and the engineer running back and forth without ever finishing.
    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsFullCondition) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref repair,
            constructor: () => new AIObjectiveRepairItem(character, Target, objectiveManager, isPriority: true),
            onCompleted: () => { RemoveSubObjective(ref repair); IsCompleted = true; },
            onAbandon: () => { RemoveSubObjective(ref repair); Engineer.GaveUp(Target); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        repair = null;
    }
}

/// <summary>
/// The engineer refuels the reactor: spent rods (condition 0) come out — into a cabinet, else onto the floor beside it; he fills them up
/// again in the fabricator later (<see cref="EngineerGear"/>), they are never taken apart — and a fresh rod from the sub's stock goes in. Started when the reactor holds a
/// spent rod, or its fuel is nearly gone.
/// </summary>
internal sealed class RefuelObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics refuel".ToIdentifier();
    private readonly ItemContainer reactor;
    private readonly Queue<(Item Rod, ItemContainer? From, ItemContainer? To)> moves = new();
    private AIObjectiveMoveItem? move;
    private bool planned;
    private float elapsed;

    internal RefuelObjective(Character character, AIObjectiveManager manager, ItemContainer reactor)
        : base(character, manager, priorityModifier: 1) => this.reactor = reactor;

    /// <summary>
    /// Spent rods in the reactor; rods of two kinds in it at once (thorium and fulgurium together ran it hot, «Реактор перегрет»); or the
    /// fuel nearly gone (all rods together below 15%) with a fresh rod of its kind aboard.
    /// </summary>
    internal static bool Needed(ItemContainer reactor, Submarine sub)
    {
        var rods = reactor.Inventory.AllItems.Where(IsRod).ToList();
        if (rods.Any(r => r.Condition <= 0)) return true;
        if (rods.Where(r => r.Condition > 0).Select(r => r.Prefab.Identifier).Distinct().Count() > 1) return true;
        var low = rods.Where(r => r.Condition > 0).Sum(r => r.ConditionPercentage) < 15;
        return low && FreshRod(reactor, sub, Kind(reactor, sub)) is not null;
    }

    private static bool IsRod(Item i) => Engineer.FuelRods.Contains(i.Prefab.Identifier.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The kind the reactor runs on: the kind with the most fuel left in it; empty — the first of uranium, thorium, fulgurium there
    /// is aboard. One kind only, always.
    /// </summary>
    internal static string? Kind(ItemContainer reactor, Submarine sub)
    {
        var inside = reactor.Inventory.AllItems.Where(r => IsRod(r) && r.Condition > 0)
            .GroupBy(r => r.Prefab.Identifier.Value).OrderByDescending(g => g.Sum(r => r.Condition)).Select(g => g.Key).FirstOrDefault();
        return inside ?? Engineer.FuelRods.FirstOrDefault(k => FreshRod(reactor, sub, k) is not null);
    }

    private static Item? FreshRod(ItemContainer reactor, Submarine sub, string? kind) => kind is null ? null : Item.ItemList
        .Where(i => i.Prefab.Identifier.Value.Equals(kind, StringComparison.OrdinalIgnoreCase) && i.Condition > 0
            && i.ParentInventory != reactor.Inventory && Shop.Aboard(i, sub)
            && i.GetRootInventoryOwner() is not Character { IsBot: false })   // not out of a player's pocket
        .OrderByDescending(i => i.Condition).FirstOrDefault();

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Above orders and his repairs of single machines: no fuel means no power for anything.
        Priority = Abandon || IsCompleted ? 0 : 77;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 240) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        if (!planned) Plan();
        if (moves.Count == 0) { Finish(); return; }
        var (rod, from, to) = moves.Peek();
        // A fresh rod going in: the fission comes down first, to what the new fuel needs (ReactorGuard also catches it after).
        if (to == reactor && reactor.Item.GetComponent<Reactor>() is { } core && character.HeldItems.Contains(rod)
            && Vector2.Distance(character.WorldPosition, reactor.Item.WorldPosition) < 250)
            ReactorGuard.BeforeRefuel(reactor.Item, core, reactor.Inventory.AllItems.Where(i => i.Condition > 0).Sum(i => i.Condition) + rod.Condition);
        TryAddSubObjective(ref move,
            constructor: () => new AIObjectiveMoveItem(character, rod, objectiveManager, sourceContainer: from, targetContainer: to) { Equip = false },
            onCompleted: () => { RemoveSubObjective(ref move); moves.Dequeue(); },
            onAbandon: () => { RemoveSubObjective(ref move); moves.Dequeue(); });
    }

    private void Plan()
    {
        planned = true;
        var sub = character.Submarine ?? Submarine.MainSub;
        var spent = reactor.Inventory.AllItems.Where(r => IsRod(r) && r.Condition <= 0).ToList();
        foreach (var rod in spent) moves.Enqueue((rod, reactor, EngineerGear.Home(rod, character)));
        var kind = sub is null ? null : Kind(reactor, sub);
        // Rods of another kind come out (into a cabinet in the reactor room, else his pockets): one kind in the reactor, always.
        var stranger = reactor.Inventory.AllItems.Where(r => IsRod(r) && r.Condition > 0 && !r.Prefab.Identifier.Value.Equals(kind, StringComparison.OrdinalIgnoreCase)).ToList();
        var shelf = Item.ItemList.Where(i => !i.Removed && i.CurrentHull == reactor.Item.CurrentHull && i != reactor.Item && i.GetComponent<Pickable>() is null)
            .Select(i => i.GetComponent<ItemContainer>()).FirstOrDefault(c => c is not null && stranger.FirstOrDefault() is { } r && c.Inventory.CanBePut(r));
        foreach (var rod in stranger) moves.Enqueue((rod, reactor, shelf));
        var live = reactor.Inventory.AllItems.Where(r => IsRod(r) && r.Condition > 0 && !stranger.Contains(r)).Sum(r => r.ConditionPercentage);
        if (sub is not null && live < 15 && FreshRod(reactor, sub, kind) is { } fresh)
            moves.Enqueue((fresh, fresh.ParentInventory?.Owner is Item box ? box.GetComponent<ItemContainer>() : null, reactor));
        character.Report(stranger.Count > 0
                ? $"В реакторе стержни разных типов — оставляю один тип ({Census.DisplayName(kind ?? "")}), остальные вынимаю."
                : spent.Count > 0
                ? $"Перезарядка реактора: выгружаю отработанные стержни ({spent.Count}), потом перезаряжу их в фабрикаторе; ставлю свежий."
                : "Топливо реактора на исходе — ставлю свежий стержень.",
            identifier: "ntcslogistics.refuel".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    private void Finish()
    {
        // No cabinet took them: on the floor here, where any engineer finds them.
        foreach (var rod in character.Inventory?.AllItems.Where(i => IsRod(i) && i.Condition <= 0).ToList() ?? []) rod.Drop(character);
        if (!IsCompleted) Esteem.Deed(character, 1, "refuel", "вовремя перезарядил реактор", everyone: true, cap: 3);
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        move = null;
    }
}
