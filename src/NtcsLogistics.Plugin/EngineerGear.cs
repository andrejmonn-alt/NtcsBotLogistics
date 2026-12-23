using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The engineers keep the air and the suits under way (at the stop the engineer's requisition buys them, <see cref="Captain.Supplies"/>):
/// empty oxygen tanks lying about go back onto a refill shelf or into the oxygen generator; when there are fewer tanks aboard than
/// suits + 2, or fewer suits than divers, an idle engineer makes them in the fabricator from the crew's stock, and puts them away — tanks
/// on a refill shelf, suits in a suit locker. Never under an alert.
/// </summary>
internal static class EngineerGear
{
    private const double Every = 20;
    private static double last = double.MinValue;
    private static readonly Identifier Refiller = "oxygentankrefiller".ToIdentifier();
    private static readonly Identifier Refillable = "refillableoxygensource".ToIdentifier();
    private static readonly Identifier SuitContainer = "divingsuitcontainer".ToIdentifier();
    private static readonly Identifier TankContainer = "oxygentankcontainer".ToIdentifier();

    internal static void Reset() => last = double.MinValue;

    internal static int Divers(Submarine sub) => ModSettings.LegatRoster
        ? Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && c.IsOurCrew())
        : Math.Max(2, Mechanic.Bots().Count() + Security.Bots().Count());

    private static bool InGear(Item i) => i.ParentInventory?.Owner is Item owner && owner.HasTag(Tags.DivingGear);
    private static bool OnRefill(Item i) => i.ParentInventory?.Owner is Item owner && owner.HasTag(Refiller);

    /// <summary>A shelf, generator or locker that refills a tank and has room for this one: the nearest to <paramref name="from"/>.</summary>
    internal static ItemContainer? RefillSpot(Item tank, Vector2 from, Submarine sub) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && i.Condition > 0 && i.HasTag(Refiller))
        .Select(i => i.GetComponent<ItemContainer>())
        .Where(c => c is not null && c.Inventory.CanBePut(tank))
        .OrderBy(c => Vector2.DistanceSquared(c!.Item.WorldPosition, from)).FirstOrDefault();

    private static ItemContainer? Shelf(Item product, Character c, Identifier tag) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == c.Submarine && i.HasTag(tag))
        .Select(i => i.GetComponent<ItemContainer>())
        .Where(k => k is not null && k.Inventory.CanBePut(product))
        .OrderBy(k => Vector2.DistanceSquared(k!.Item.WorldPosition, c.WorldPosition)).FirstOrDefault();

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (now - last < Every) return;
        last = now;
        if (Readiness.Current >= Readiness.Grade.Повышенная || Level.IsLoadedOutpost && Outpost.Docked()) return;
        if (Character.CharacterList.Any(c => c.AIController is HumanAIController a
                && a.ObjectiveManager.Objectives.Any(o => o is RefillObjective || o is FabricateObjective f && f.Job.Recipe.OutputId is "oxygentank" || o is FabricateObjective g && IsSuit(g.Job.Recipe.OutputId))))
            return;
        var engineer = Engineer.Bots().FirstOrDefault(e => e.Submarine == sub && e.AIController is HumanAIController a
            && a.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle
            && !a.ObjectiveManager.Objectives.Any(o => o is EngineerRepairObjective or RefuelObjective or SteamWeldObjective));
        if (engineer?.AIController is not HumanAIController ai) return;

        // 1. Empty tanks back onto the refill shelves.
        var empties = Item.ItemList.Where(i => !i.Removed && i.HasTag(Refillable) && i.ConditionPercentage < 15 && Shop.Aboard(i, sub)
                && !InGear(i) && !OnRefill(i) && i.GetRootInventoryOwner() is not Character { IsBot: false } && !i.IgnoreByAI(engineer))
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, engineer.WorldPosition)).Take(4).ToList();
        var moves = new List<(Item, ItemContainer)>();
        foreach (var tank in empties)
            if (RefillSpot(tank, tank.WorldPosition, sub) is { } spot) moves.Add((tank, spot));
        if (moves.Count > 0)
        {
            ai.ObjectiveManager.AddObjective(new RefillObjective(engineer, ai.ObjectiveManager, moves));
            print($"{engineer.Name} (инженер): пустые баллоны на заправку — {moves.Count}", Color.LightBlue);
            return;
        }

        // 2. Too few tanks or suits aboard: make them.
        var suits = Item.ItemList.Count(i => i.HasTag(Tags.HeavyDivingGear) && i.Condition > 0 && Shop.Aboard(i, sub));
        var tanks = Item.ItemList.Count(i => i.HasTag(Refillable) && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character { IsBot: false });
        if (tanks < suits + 2 && Craft(engineer, ai, "oxygentank", suits + 2 - tanks, (p, c) => RefillSpot(p, c.WorldPosition, sub) ?? Shelf(p, c, TankContainer), print)) return;
        var divers = Divers(sub);
        if (suits < divers && SuitRecipe() is { } suit) Craft(engineer, ai, suit, divers - suits, (p, c) => Shelf(p, c, SuitContainer), print);
    }

    private static bool IsSuit(string id) => ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p) && p.Tags.Contains(Tags.HeavyDivingGear);

    /// <summary>The plain diving suit if it can be made here, else any heavy suit with a recipe.</summary>
    private static string? SuitRecipe()
    {
        var book = GameRecipes.Load();
        if (book.For("divingsuit").Count > 0) return "divingsuit";
        return ItemPrefab.Prefabs.Where(p => p.Tags.Contains(Tags.HeavyDivingGear)).Select(p => p.Identifier.Value).FirstOrDefault(id => book.For(id).Count > 0);
    }

    private static bool Craft(Character engineer, HumanAIController ai, string output, int want, Func<Item, Character, ItemContainer?> destination,
        Action<string, Color?> print)
    {
        if (FabricateObjective.FailedOutputs.Contains(output)) return false;
        foreach (var recipe in GameRecipes.Load().For(output))
        {
            var runs = Math.Min(3, (int)Math.Ceiling(want / (float)Math.Max(1, recipe.OutputAmount)));
            foreach (var ing in recipe.Ingredients)
                runs = Math.Min(runs, Census.FindOwnUnits(ing.Options, engineer).Count() / Math.Max(1, ing.Amount));
            if (runs <= 0) continue;
            if (Logistics.FindFabricator(recipe, engineer) is not { } fabricator || Logistics.FindGameRecipe(recipe, fabricator) is not { } game) continue;
            var job = new CraftJob(recipe, runs);
            ai.ObjectiveManager.AddObjective(new FabricateObjective(engineer, ai.ObjectiveManager, job, fabricator, game, m => print(m, Color.LightBlue), destination));
            engineer.Report($"Делаю {Census.DisplayName(output)} ×{job.Produced} — на борту не хватает.", identifier: $"ntcslogistics.gearcraft.{output}".ToIdentifier(), minDurationBetweenSimilar: 120);
            print($"{engineer.Name} (инженер): иду делать {Census.DisplayName(output)} ×{job.Produced} в {fabricator.Item.Name}", Color.LightBlue);
            return true;
        }
        return false;
    }
}

/// <summary>Carries empty oxygen tanks one by one onto refill shelves / into the oxygen generator.</summary>
internal sealed class RefillObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics refill".ToIdentifier();
    private readonly Queue<(Item Tank, ItemContainer To)> moves;
    private AIObjectiveMoveItem? move;
    private float elapsed;

    internal RefillObjective(Character character, AIObjectiveManager manager, IEnumerable<(Item, ItemContainer)> moves)
        : base(character, manager, priorityModifier: 1) => this.moves = new Queue<(Item, ItemContainer)>(moves);

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.Sticky(this, objectiveManager, FabricateObjective.JobPriority);
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 180) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        while (moves.Count > 0 && (moves.Peek().Tank.Removed || !moves.Peek().To.Inventory.CanBePut(moves.Peek().Tank))) moves.Dequeue();
        if (moves.Count == 0) { IsCompleted = true; return; }
        var (tank, to) = moves.Peek();
        TryAddSubObjective(ref move,
            constructor: () => new AIObjectiveMoveItem(character, tank, objectiveManager, sourceContainer: tank.ParentInventory?.Owner is Item box ? box.GetComponent<ItemContainer>() : null,
                targetContainer: to) { Equip = false },
            onCompleted: () => { RemoveSubObjective(ref move); moves.Dequeue(); },
            onAbandon: () => { RemoveSubObjective(ref move); moves.Dequeue(); });
    }

    public override void Reset()
    {
        base.Reset();
        move = null;
    }
}
