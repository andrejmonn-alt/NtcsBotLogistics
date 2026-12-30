using System.Reflection;
using Microsoft.Xna.Framework;
using Barotrauma;
using Barotrauma.Items.Components;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Bot job: carry the ingredients of one recipe into a fabricator, start it, wait, and put the product into a medicine cabinet,
/// repeated for every run. Only items of the crew's own stock (<see cref="Census"/>) are used.
/// Low priority: anything urgent (patients, fire, danger) takes over and the job resumes or is dropped by the game.
/// </summary>
internal sealed class FabricateObjective : AIObjective
{
    /// <summary>
    /// Below NTCS treatment (its moderate cases start at 45) and orders (60+); above idling and most of the game's own small chores.
    /// </summary>
    internal const float JobPriority = 25;

    /// <summary>Extra while the job is what the bot is doing, so small chores do not keep pulling him away mid-task.</summary>
    internal const float StickyBonus = 10;

    /// <summary>The priority of a running medic job: base, plus <see cref="StickyBonus"/> while it is the current objective.</summary>
    internal static float Sticky(AIObjective objective, AIObjectiveManager manager, float basePriority) =>
        manager.CurrentObjective == objective ? basePriority + StickyBonus : basePriority;

    /// <summary>
    /// Store work of a medic who has a patient given to him: below even the light cases (20). Work at the fabricator outranked an
    /// infected wound eight times, and in six minutes the infection grew back to 100 (28 Dec, 15:54–16:00).
    /// </summary>
    internal static float StoreWork(AIObjective objective, AIObjectiveManager manager, Character worker) =>
        NtcsBotAi.DutyReader.IsMedicByJob(worker) && NtcsBotAi.Runtime.Round is { } round && round.Assignments.Values.Contains(worker.ID)
            ? 15 : Sticky(objective, manager, JobPriority);

    private static readonly MethodInfo? StartFabricating =
        typeof(Fabricator).GetMethod("StartFabricating", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? AmountRemaining =
        typeof(Fabricator).GetField("amountRemaining", BindingFlags.Instance | BindingFlags.NonPublic);

    private enum Phase { Load, Start, Wait, Unload }

    public override Identifier Identifier { get; set; } = "ntcs logistics fabricate".ToIdentifier();
    protected override bool RequireOneHandAvailable => true;

    internal CraftJob Job { get; }
    internal string? LastProblem { get; private set; }

    private readonly Fabricator fabricator;
    private readonly FabricationRecipe gameRecipe;
    private readonly Action<string> report;
    private Phase phase = Phase.Load;
    private int runsDone;
    private float waited;
    private float retry;
    private int misses;
    private readonly HashSet<Item> stuck = new();
    internal Fabricator Machine => fabricator;
    private AIObjectiveMoveItem? moveObjective;
    private AIObjectiveGoTo? gotoObjective;

    /// <summary>Where the products go (null: a medicine cabinet) — the engineer's oxygen tanks to a refill shelf, suits to a locker.</summary>
    private readonly Func<Item, Character, ItemContainer?>? destination;

    internal FabricateObjective(Character character, AIObjectiveManager manager, CraftJob job, Fabricator fabricator,
        FabricationRecipe gameRecipe, Action<string> report, Func<Item, Character, ItemContainer?>? destination = null)
        : base(character, manager, priorityModifier: 1)
    {
        this.destination = destination;
        Job = job;
        this.fabricator = fabricator;
        this.gameRecipe = gameRecipe;
        this.report = report;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : StoreWork(this, objectiveManager, character);
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (fabricator.Item.Removed || fabricator.Item.IgnoreByAI(character)) Fail("фабрикатор недоступен");
        return !Abandon && IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        switch (phase)
        {
            case Phase.Load: Load(deltaTime); break;
            case Phase.Start: Start(); break;
            case Phase.Wait: Wait(deltaTime); break;
            case Phase.Unload: Unload(); break;
        }
    }

    /// <summary>Brings one missing ingredient unit per call; moves on when the input holds everything one run needs.</summary>
    private void Load(float deltaTime)
    {
        // A running fabricator keeps its input locked: nothing goes in until it is done. A second medic, sent to the same machine in the
        // same second, had the medicine in his hands, could not put it in, dropped the antidote — and the product was struck off for the round.
        if (fabricator.IsActive)
        {
            waited += deltaTime;
            if (waited > 300) Fail("фабрикатор занят уже 5 минут");
            return;
        }
        waited = 0;
        retry -= deltaTime;
        if (retry > 0) return;
        foreach (var ingredient in Job.Recipe.Ingredients)
        {
            // An empty one of the very thing being made (a fuel tank, a fuel rod) is filled up: only empties go in, never a full one.
            var empty = IsRecharge(ingredient);
            var inside = fabricator.InputContainer.Inventory.AllItems.Count(i => Matches(i, ingredient) && (!empty || i.ConditionPercentage <= EngineerGear.EmptyBelow));
            if (inside >= ingredient.Amount) continue;

            var unit = (empty ? EngineerGear.Empties(Job.Recipe.OutputId, character) : Census.FindOwnUnits(ingredient.Options, character))
                .OrderBy(i => stuck.Contains(i) ? 1 : 0).ThenBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition))
                .FirstOrDefault();
            if (unit is null)
            {
                Fail($"не хватает: {Census.DisplayName(ingredient.ItemId)}");
                return;
            }

            // The input is stuffed with things this recipe does not take: out with them first. On the Legat-3 it is filled up by design (three
            // stacks of chemicals), the leftovers of dropped jobs took the rest, and the machine made nothing for a whole campaign (26 Dec).
            if (!fabricator.InputContainer.Inventory.CanBePut(unit) && ClearInput(deltaTime)) return;

            TryAddSubObjective(ref moveObjective,
                constructor: () => new AIObjectiveMoveItem(character, unit, objectiveManager,
                    sourceContainer: unit.Container?.GetComponent<ItemContainer>(), targetContainer: fabricator.InputContainer)
                {
                    Equip = false,
                },
                onCompleted: () => RemoveSubObjective(ref moveObjective),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref moveObjective);
                    // Twice more, another unit of it first: the machine started under his hand, somebody took the box before him.
                    stuck.Add(unit);
                    retry = 3;
                    if (++misses >= 3) Fail($"не смог донести: {Census.DisplayName(ingredient.ItemId)}{(fabricator.IsActive ? " (фабрикатор занят)" : "")}");
                });
            return;
        }
        phase = Phase.Start;
    }

    private float clearing;
    private int cleared;

    /// <summary>
    /// At the machine, takes out what the recipe does not use, a stack a second: into a cabinet with room, else on the floor (the tidying
    /// picks it up). False when there is nothing foreign inside.
    /// </summary>
    private bool ClearInput(float deltaTime)
    {
        var foreign = fabricator.InputContainer.Inventory.AllItems.Where(i => !Job.Recipe.Ingredients.Any(g => Matches(i, g))).ToList();
        if (foreign.Count == 0) return false;
        if (!character.CanInteractWith(fabricator.Item))
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(fabricator.Item, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => Fail("не могу подойти к фабрикатору"));
            return true;
        }
        if ((clearing += deltaTime) < 1) return true;
        clearing = 0;
        var kind = foreign[0].Prefab;
        var stack = foreign.Where(i => i.Prefab == kind).Take(8).ToList();
        foreach (var item in stack)
        {
            if (Census.FindCabinet(item, character) is { } box && box.Inventory.TryPutItem(item, character)) { cleared++; continue; }
            item.Drop(character);
            cleared++;
        }
        if (foreign.Count == stack.Count) report($"{character.Name}: освободил вход фабрикатора — вынул лишнего {cleared} шт.");
        return true;
    }

    private int emptied;

    /// <summary>Everything out of the machine's output, once a job; false when nothing lay there.</summary>
    private bool ClearOutput()
    {
        if (fabricator.OutputContainer.Inventory.Locked || emptied >= 3) return false;
        var lying = fabricator.OutputContainer.Inventory.AllItems.ToList();
        if (lying.Count == 0) return false;
        emptied++;
        var floor = 0;
        foreach (var item in lying)
        {
            if ((destination?.Invoke(item, character) ?? Census.FindCabinet(item, character) ?? Census.AnyBox(item, character)) is { } box && box.Inventory.TryPutItem(item, character)) continue;
            item.Drop(character);
            floor++;
        }
        report($"{character.Name}: освободил выход фабрикатора — {string.Join(", ", lying.GroupBy(i => i.Name).Select(g => $"{g.Key} ×{g.Count()}"))}{(floor > 0 ? $"; на пол {floor}" : "")}");
        return true;
    }

    private bool IsRecharge(Ingredient ingredient) => ingredient.ItemId.Equals(Job.Recipe.OutputId, StringComparison.OrdinalIgnoreCase);

    private void Start()
    {
        if (!character.CanInteractWith(fabricator.Item))
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(fabricator.Item, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => Fail("не могу подойти к фабрикатору"));
            return;
        }
        if (fabricator.IsActive) return; // someone else's batch is running: wait for it
        if (!fabricator.HasPower)
        {
            Fail("у фабрикатора нет питания");
            return;
        }
        if (StartFabricating is null || AmountRemaining is null)
        {
            Fail("эта версия игры не даёт запустить фабрикатор из мода");
            return;
        }

        fabricator.AmountToFabricate = 1;
        AmountRemaining.SetValue(fabricator, 1);
        StartFabricating.Invoke(fabricator, [gameRecipe, character, true]);
        if (!fabricator.IsActive)
        {
            // The output full of what somebody made before him: into the cabinets with it, or on the floor (30 Dec: 48 jobs dropped in an hour and a half).
            if (ClearOutput()) return;
            Fail("фабрикатор не запустился: выход свободен, рецепт не идёт");
            return;
        }
        if (runsDone == 0)
            character.Report($"{(Job.Recipe.Ingredients.Any(IsRecharge) ? "Заправляю" : "Делаю")}: {Census.DisplayName(Job.Recipe.OutputId)} ×{Job.Produced}", identifier: "ntcslogistics.craft".ToIdentifier(), minDurationBetweenSimilar: 30);
        waited = 0;
        phase = Phase.Wait;
    }

    private void Wait(float deltaTime)
    {
        waited += deltaTime;
        if (fabricator.IsActive)
        {
            // Generous: the skill can slow fabrication down a lot. A stuck machine (power cut) ends the job.
            if (waited > Job.Recipe.Seconds * 10 + 60) Fail("крафт завис (питание?)");
            return;
        }
        phase = Phase.Unload;
    }

    /// <summary>Moves the products one by one into the nearest medicine cabinet with room; without one they stay in the output.</summary>
    private void Unload()
    {
        var product = fabricator.OutputContainer.Inventory.AllItems
            .FirstOrDefault(i => i.Prefab.Identifier.Value.Equals(Job.Recipe.OutputId, StringComparison.OrdinalIgnoreCase));
        var cabinet = product is null ? null : (destination ?? Census.FindCabinet)(product, character);
        if (product is not null && cabinet is not null)
        {
            TryAddSubObjective(ref moveObjective,
                constructor: () => new AIObjectiveMoveItem(character, product, objectiveManager,
                    sourceContainer: fabricator.OutputContainer, targetContainer: cabinet) { Equip = false },
                onCompleted: () => RemoveSubObjective(ref moveObjective),
                onAbandon: () => Fail(destination is null ? "не смог отнести в медшкаф" : "не смог отнести на место"));
            return;
        }

        runsDone++;
        if (runsDone < Job.Runs)
        {
            phase = Phase.Load;
            return;
        }
        report($"{character.Name}: готово — {Census.DisplayName(Job.Recipe.OutputId)} ×{Job.Produced}");
        IsCompleted = true;
    }

    private static bool Matches(Item item, Ingredient ingredient) =>
        ingredient.Options.Any(o => item.Prefab.Identifier.Value.Equals(o, StringComparison.OrdinalIgnoreCase));

    /// <summary>Products whose fabrication failed: left alone for a minute and a half, after the third time — until the next round.</summary>
    internal static readonly Strikes FailedOutputs = new();

    internal sealed class Strikes
    {
        private const double Pause = 240;
        private readonly Dictionary<string, (int Count, double At)> items = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string id) => items[id] = (items.GetValueOrDefault(id).Count + 1, Timing.TotalTime);
        internal void Clear() => items.Clear();
        internal bool Contains(string id) => items.TryGetValue(id, out var s) && (s.Count >= 3 || Timing.TotalTime - s.At < Pause);
        internal IEnumerable<string> Now => items.Keys.Where(Contains);
        /// <summary>A patient is dying for want of it: it is tried again at once.</summary>
        internal void Forgive(string id) => items.Remove(id);
    }

    private void Fail(string why)
    {
        if (Abandon) return;
        FailedOutputs.Add(Job.Recipe.OutputId);
        LastProblem = why;
        report($"{character.Name}: бросил крафт {Census.DisplayName(Job.Recipe.OutputId)} — {why}");
        Abandon = true;
    }

    public override void Reset()
    {
        base.Reset();
        moveObjective = null;
        gotoObjective = null;
    }
}
