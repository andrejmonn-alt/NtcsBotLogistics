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
/// The engineer bot: stands at the reactor (the game's "operate reactor" order), and repairs whatever breaks — pumps first — with the
/// game's own repair behaviour, which for that time comes before the reactor order. At an outpost he buys fuel rods when fewer than 5
/// are aboard. Bots only; runs where the game runs the bots' AI.
/// </summary>
internal static class Engineer
{
    private const string Job = "engineer";
    private const float Interval = 5;
    internal const int MinFuelRods = 5;
    internal static readonly string[] FuelRods = ["fuelrod", "thoriumfuelrod", "fulguriumfuelrod", "fulguriumfuelrodvolatile"];

    private static float timer;

    internal static IEnumerable<Character> Bots() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOnPlayerTeam && c.HasJob(Job));

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        Airlocks.Update(sub, print);

        var taken = Bots().SelectMany(Repairing).ToHashSet();
        foreach (var engineer in Bots())
        {
            if (engineer.AIController is not HumanAIController ai) continue;
            KeepReactorOrder(engineer, sub);
            if (ai.ObjectiveManager.Objectives.Any(o => o is EngineerRepairObjective)) continue;

            var broken = Broken(sub, engineer).FirstOrDefault(i => !taken.Contains(i));
            if (broken is null) continue;
            taken.Add(broken);
            ai.ObjectiveManager.AddObjective(new EngineerRepairObjective(engineer, ai.ObjectiveManager, broken));
            print($"{engineer.Name}: иду чинить {broken.Name} ({(int)broken.ConditionPercentage}%)", Color.LightBlue);
        }
    }

    private static IEnumerable<Item> Repairing(Character engineer) =>
        engineer.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<EngineerRepairObjective>().Select(o => o.Target)
            : Enumerable.Empty<Item>();

    /// <summary>Items of the crew's own sub below their repair threshold: pumps first, then the most damaged.</summary>
    /// <summary>
    /// Items of the crew's own sub below their repair threshold that the game itself would let this bot repair and that his skills
    /// can actually fix (not one he would fail at), minus those he just gave up on: pumps first, then the most damaged.
    /// </summary>
    internal static IEnumerable<Item> Broken(Submarine sub, Character engineer) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine is { } where && (where == sub || sub.IsConnectedTo(where)) && where.Info is { IsPlayer: true }
            && i.Repairables.Any(r => r.IsBelowRepairThreshold) && !i.IgnoreByAI(engineer) && i.HasAccess(engineer)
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
    /// The standing order to operate the reactor, given whenever the engineer has no order at all (or was dismissed). An order a
    /// player gives him is left alone.
    /// </summary>
    private static void KeepReactorOrder(Character engineer, Submarine sub)
    {
        if (engineer.CurrentOrders is not { } orders || orders.Any(o => o.Identifier != "dismissed")) return;
        var reactor = Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<Reactor>()).FirstOrDefault(r => r is not null);
        if (reactor is null || !OrderPrefab.Prefabs.TryGet("operatereactor".ToIdentifier(), out var prefab)) return;
        engineer.SetOrder(new Order(prefab, "powerup".ToIdentifier(), reactor.Item, reactor).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
            isNewOrder: true, speak: false, force: true);
    }

    /// <summary>
    /// At an outpost: fuel rods up to 5 aboard (counting the ones in the reactor), the cheapest kind on sale. Paid from the bank above
    /// its 3000 mk reserve — or from all of it when no rod is left at all.
    /// </summary>
    internal static string? BuyFuel(CampaignMode campaign)
    {
        if (Bots().FirstOrDefault() is not { } engineer || Submarine.MainSub is not { } sub) return null;
        var have = CountFuelRods(sub);
        if (have >= MinFuelRods) return $"стоянка, инженер: топливных стержней {have} — хватает";
        var bought = Shop.Buy(campaign, p => FuelRods.Contains(p.Identifier.Value, StringComparer.OrdinalIgnoreCase), MinFuelRods - have,
            urgent: have == 0, p => Entity.Spawner?.AddItemToSpawnQueue(p, engineer.WorldPosition, onSpawned: Census.MarkOwned));
        if (bought is null) return $"стоянка, инженер: стержней {have}, но на станции их не продают";
        if (bought.Value.Count == 0) return $"стоянка, инженер: стержней {have}, но в банке нет денег сверх запаса {Budget.BankReserve} мк";
        engineer.Report($"Заявка: топливный стержень — {bought.Value.Count} — энергетика — {(have == 0 ? "критично" : "важно")}. Проведена.", identifier: "ntcslogistics.fuel".ToIdentifier(), minDurationBetweenSimilar: 30);
        return $"стоянка, инженер: куплено {bought.Value.Name} ×{bought.Value.Count} за {bought.Value.Paid} мк из общего банка (было {have})";
    }
}

/// <summary>
/// Repairs one item with the game's own repair behaviour, at a priority above orders (so the engineer leaves the reactor for it)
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
