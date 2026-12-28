using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The engineers keep the air and the suits under way (at the stop the engineer's requisition buys them, <see cref="Captain.Supplies"/>):
/// empty oxygen tanks lying about go back onto a refill shelf or into the oxygen generator; when there are fewer tanks aboard than
/// suits + 2, or fewer suits than divers, an idle engineer makes them in the fabricator from the crew's stock, and puts them away — tanks
/// on a refill shelf, suits in a suit locker. Empty welding fuel tanks and spent reactor rods are filled up again in the fabricator, by the
/// game's own «recycle» recipes (a tank: 1 ethanol; a rod: 1 uranium, thorium or fulgurium of its kind). Never under an alert.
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
                && a.ObjectiveManager.Objectives.Any(o => o is RefillObjective || o is FabricateObjective f && (f.Job.Recipe.OutputId is "oxygentank" || Refills.Contains(f.Job.Recipe.OutputId)) || o is FabricateObjective g && IsSuit(g.Job.Recipe.OutputId))))
            return;
        var engineer = Engineer.Bots().FirstOrDefault(e => e.Submarine == sub && e.AIController is HumanAIController a
            && a.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle
            && !a.ObjectiveManager.Objectives.Any(o => o is EngineerRepairObjective or RefuelObjective or SteamWeldObjective));
        if (engineer?.AIController is not HumanAIController ai) return;

        // 1. Empty tanks back onto the refill shelves.
        var empties = Item.ItemList.Where(i => !i.Removed && i.HasTag(Refillable) && i.ConditionPercentage < 15 && Shop.Aboard(i, sub)
                && !InGear(i) && !OnRefill(i) && !(RefillObjective.Failed.TryGetValue(i.ID, out var no) && now - no is >= 0 and < 180) && i.GetRootInventoryOwner() is not Character { IsBot: false } && !i.IgnoreByAI(engineer))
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

        // 2. Spent rods and empty fuel tanks: filled up again.
        foreach (var id in Refills)
            if (Refill(engineer, ai, id, print)) return;

        // 3. Too few tanks or suits aboard: make them.
        var suits = Item.ItemList.Count(i => i.HasTag(Tags.HeavyDivingGear) && i.Condition > 0 && Shop.Aboard(i, sub));
        var tanks = Item.ItemList.Count(i => i.HasTag(Refillable) && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character { IsBot: false });
        if (tanks < suits + 2 && Craft(engineer, ai, "oxygentank", suits + 2 - tanks, (p, c) => RefillSpot(p, c.WorldPosition, sub) ?? Shelf(p, c, TankContainer), print)) return;
        var divers = Divers(sub);
        if (suits < divers && SuitRecipe() is { } suit) Craft(engineer, ai, suit, divers - suits, (p, c) => Shelf(p, c, SuitContainer), print);
    }

    // ---------------------------------------------------------------- filling up what is empty

    /// <summary>What is filled up again, in this order: no rods — no power.</summary>
    private static readonly string[] Refills = ["fuelrod", "thoriumfuelrod", "fulguriumfuelrod", "weldingfueltank", "incendiumfueltank"];
    /// <summary>The game's recipes take a thing with 10% or less left in it.</summary>
    internal const float EmptyBelow = 10;

    /// <summary>
    /// Empty ones to fill up: lying about, in a container or in his own pockets — not in the reactor (the refuelling takes them out), not
    /// in a tool or suit someone carries, not already in a machine.
    /// </summary>
    internal static IEnumerable<Item> Empties(string id, Character who) => Submarine.MainSub is not { } sub ? [] : Item.ItemList
        .Where(i => i.Prefab.Identifier.Value.Equals(id, StringComparison.OrdinalIgnoreCase) && i.ConditionPercentage <= EmptyBelow && Shop.Aboard(i, sub)
            && (i.GetRootInventoryOwner() is not Character owner || owner == who && i.ParentInventory == who.Inventory)
            && !(i.Container is { } box && (box.GetComponent<Reactor>() is not null || box.GetComponent<Fabricator>() is not null || box.GetComponent<Deconstructor>() is not null))
            && !i.IgnoreByAI(who)).ToList();

    /// <summary>Where such a thing belongs by the game's own rules (a cabinet, a holder): the nearest with room; not the reactor, a machine or a hand tool.</summary>
    internal static ItemContainer? Home(Item thing, Character who) => Submarine.MainSub is not { } sub ? null : Item.ItemList
        .Where(i => !i.Removed && i.Submarine is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where)) && i.GetComponent<Pickable>() is null
            && i.GetComponent<Reactor>() is null && i.GetComponent<Fabricator>() is null && i.GetComponent<Deconstructor>() is null && i.HasAccess(who) && !i.IgnoreByAI(who))
        .Select(i => i.GetComponent<ItemContainer>())
        .Where(c => c is not null && c.Inventory.CanBePut(thing) && thing.IsContainerPreferred(c, out var defined, out _) && defined)
        .OrderBy(c => Vector2.DistanceSquared(c!.Item.WorldPosition, thing.WorldPosition)).FirstOrDefault();

    private static bool Refill(Character engineer, HumanAIController ai, string id, Action<string, Color?> print)
    {
        if (FabricateObjective.FailedOutputs.Contains(id)) return false;
        var empties = Empties(id, engineer).Count();
        if (empties == 0) return false;
        if (GameRecipes.Load().For(id).FirstOrDefault(r => r.Ingredients.Any(g => g.ItemId.Equals(id, StringComparison.OrdinalIgnoreCase))) is not { } recipe) return false;
        var runs = Math.Min(4, empties);
        foreach (var ing in recipe.Ingredients.Where(g => !g.ItemId.Equals(id, StringComparison.OrdinalIgnoreCase)))
            runs = Math.Min(runs, Census.FindOwnUnits(ing.Options, engineer).Count() / Math.Max(1, ing.Amount));
        if (runs <= 0 || Logistics.FindFabricator(recipe, engineer) is not { } fabricator || Logistics.FindGameRecipe(recipe, fabricator) is not { } game) return false;
        ai.ObjectiveManager.AddObjective(new FabricateObjective(engineer, ai.ObjectiveManager, new CraftJob(recipe, runs), fabricator, game, m => print(m, Color.LightBlue), Home));
        print($"{engineer.Name} (инженер): заправляю {Census.DisplayName(id)} ×{runs} (пустых {empties}) в {fabricator.Item.Name}", Color.LightBlue);
        return true;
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
    /// <summary>Tanks he could not bring: left alone for three minutes (the same two were ordered carried every 20 s, for ten minutes).</summary>
    internal static readonly Dictionary<ushort, double> Failed = new();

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
            onAbandon: () => { Failed[tank.ID] = Timing.TotalTime; RemoveSubObjective(ref move); moves.Dequeue(); });
    }

    public override void Reset()
    {
        base.Reset();
        move = null;
    }
}
