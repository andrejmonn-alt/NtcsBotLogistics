using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.MapCreatures.Behavior;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Ballast flora is burned out by the mechanics with a plasma cutter, the root first: with the root dead the rest withers. One mechanic, two
/// when there are no leaks; leaks come first if he is the only one. Not in a full alarm, and not again for three minutes in a place
/// nobody could get to.
/// </summary>
internal static class Flora
{
    private static readonly Dictionary<BallastFloraBehavior, double> seenAt = new(), givenUp = new();

    internal static void Reset()
    {
        seenAt.Clear();
        givenUp.Clear();
        Restore(all: true);
    }

    private static readonly Dictionary<RepairTool, (float Fix, double At)> spared = new();

    /// <summary>The cutter eats the hull behind the plant: while a mechanic burns the plant with it, it does not (<see cref="Restore"/> puts it back).</summary>
    internal static void SpareHull(RepairTool t)
    {
        spared[t] = (spared.TryGetValue(t, out var s) ? s.Fix : t.StructureFixAmount, Timing.TotalTime);
        t.StructureFixAmount = 0;
    }

    /// <summary>Cutters nobody has burned a plant with for 2 s cut walls again (he finished, gave up, was killed).</summary>
    internal static void Restore(bool all = false)
    {
        foreach (var (t, s) in spared.ToList())
            if (all || Timing.TotalTime - s.At > 2) { t.StructureFixAmount = s.Fix; spared.Remove(t); }
    }

    internal static bool Alive(BallastFloraBehavior f) => f.Parent is { Removed: false } && Root(f) is { Health: > 0 };

    internal static BallastFloraBranch? Root(BallastFloraBehavior f) => f.Branches.FirstOrDefault(b => b.IsRoot && !b.Removed);

    internal static Vector2 Where(BallastFloraBehavior f, BallastFloraBranch b) => f.GetWorldPosition() + b.Position;

    internal static void GiveUp(BallastFloraBehavior f) => givenUp[f] = Timing.TotalTime + 180;

    /// <summary>True: this mechanic is on it (his other duties wait).</summary>
    internal static bool Duty(Character mechanic, Submarine sub, Action<string, Color?> print)
    {
        if (mechanic.AIController is not HumanAIController ai) return false;
        if (On(mechanic)) return true;
        if (mechanic.Submarine != sub || mechanic.IsIncapacitated || mechanic.IsHandcuffed || !mechanic.HasBothHands) return false;
        if (Readiness.Current > Readiness.Grade.Повышенная) return false;
        var now = Timing.TotalTime;
        BallastFloraBehavior? target = null;
        foreach (var f in BallastFloraBehavior.EntityList)
        {
            if (f.Parent?.Submarine != sub || !Alive(f)) continue;
            if (!seenAt.TryGetValue(f, out var since))
            {
                seenAt[f] = now;
                print($"флора: выросла в «{f.Parent.DisplayName}»", Color.Orange);
                continue;
            }
            // Noticed: it has broken through, or has been growing for a minute.
            if (!f.HasBrokenThrough && now - since < 60 || givenUp.TryGetValue(f, out var until) && now < until) continue;
            target = f;
            break;
        }
        if (target is null) return false;
        var crew = Mechanic.Bots().Where(b => b.Submarine == sub).ToList();
        var leaks = SubCache.GetOuterGaps(sub).Any(g => Leaks.Real(g, sub));
        if (crew.Count(On) >= (leaks ? crew.Count > 1 ? 1 : 0 : 2)) return false;
        ai.ObjectiveManager.AddObjective(new FloraObjective(mechanic, ai.ObjectiveManager, target, print));
        mechanic.Report($"В «{target.Parent!.DisplayName}» балластная флора. Беру резак, иду выжигать.", Channel.Mechanic, identifier: "ntcslogistics.flora".ToIdentifier(), minDurationBetweenSimilar: 60);
        print($"флора: {mechanic.Name} идёт выжигать в «{target.Parent.DisplayName}» (корень {Root(target)?.Health:0}, веток {target.Branches.Count})", Color.LightBlue);
        return true;
    }

    private static bool On(Character c) => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is FloraObjective { IsCompleted: false, Abandon: false });
}

/// <summary>Takes a plasma cutter with a tank in it, puts a suit on if the room is flooded, comes up to the root and burns it.</summary>
internal sealed class FloraObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics flora".ToIdentifier();
    protected override bool AllowInAnySub => false;

    /// <summary>The cutter's reach (150), with the barrel and the arm.</summary>
    private const float Reach = 190;
    private const float MaxSeconds = 300;

    private readonly BallastFloraBehavior flora;
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? walk;
    private AIObjectiveGetItem? getCutter;
    private AIObjectiveContainItem? load;
    private AIObjectiveFindDivingGear? getSuit;
    private float elapsed, burning, lastHealth = -1;
    private int walkFails;
    private float lost;
    private bool suitTried;

    internal FloraObjective(Character character, AIObjectiveManager manager, BallastFloraBehavior flora, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        this.flora = flora;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 72;   // above the standing orders (70)
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (!IsCompleted && !Flora.Alive(flora))
        {
            character.Report($"Флора в «{flora.Parent?.DisplayName.Value ?? "отсеке"}» выжжена до корня.", Channel.Mechanic, identifier: "ntcslogistics.floradone".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"флора: корень выжжен ({character.Name}, {elapsed:0} с)", Color.LightGreen);
            if (burning > 5) Esteem.Deed(character, 3, "flora", "выжег балластную флору", cap: 6);
            IsCompleted = true;
        }
        return IsCompleted;
    }

    private void Quit(string why)
    {
        Flora.GiveUp(flora);
        log($"флора: {character.Name} бросил — {why}", Color.Orange);
        Abandon = true;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        if (elapsed > MaxSeconds) { Quit("вышло время"); return; }
        if (Flora.Root(flora) is not { } root || flora.Parent is not { } hull) return;

        var cutter = character.Inventory.FindItemByIdentifier(MiningObjective.Cutter, recursive: true);
        if (cutter?.GetComponent<RepairTool>() is not { } torch)
        {
            TryAddSubObjective(ref getCutter,
                constructor: () => new AIObjectiveGetItem(character, MiningObjective.Cutter, objectiveManager, equip: false),
                onCompleted: () => RemoveSubObjective(ref getCutter),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref getCutter);
                    character.Report("Не нашёл плазменный резак: флору жечь нечем.", Channel.Mechanic, identifier: "ntcslogistics.nocutter".ToIdentifier(), minDurationBetweenSimilar: 60);
                    Quit("нет плазменного резака");
                });
            return;
        }
        if (!(cutter.OwnInventory?.AllItems.Any(i => i.Condition > 0) ?? false))
        {
            if (cutter.GetComponent<ItemContainer>() is not { } tank) { Quit("резак без баллона"); return; }
            TryAddSubObjective(ref load,
                constructor: () => new AIObjectiveContainItem(character, "oxygentank".ToIdentifier(), tank, objectiveManager) { RemoveExisting = true },
                onCompleted: () => RemoveSubObjective(ref load),
                onAbandon: () => { RemoveSubObjective(ref load); Quit("нет кислородного баллона для резака"); });
            return;
        }
        // The ballast fills up at any moment.
        if (!suitTried && (hull.IsWetRoom || hull.WaterPercentage > 30) && !HumanAIController.HasDivingSuit(character) && !HumanAIController.HasDivingMask(character))
        {
            TryAddSubObjective(ref getSuit,
                constructor: () => new AIObjectiveFindDivingGear(character, needsDivingSuit: true, objectiveManager),
                onCompleted: () => { RemoveSubObjective(ref getSuit); suitTried = true; },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref getSuit);
                    suitTried = true;
                    if (hull.WaterPercentage > 60) Quit("отсек затоплен, скафандра нет");
                });
            return;
        }

        // The root; if a branch hides it, the branch nearest to him first.
        var target = root;
        var at = Flora.Where(flora, root);
        var distance = Vector2.Distance(character.WorldPosition, at);
        if (distance > Reach)
        {
            if (character.CurrentHull == hull && walkFails > 0)
            {
                // Inside, but the way points end short of it: straight at it.
                SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(at - character.WorldPosition));
                if ((lost += deltaTime) > 20) Quit("к корню не подойти");
                return;
            }
            ISpatialEntity goal = WayPoint.WayPointList.Where(w => w.CurrentHull == hull && w.Submarine == hull.Submarine)
                .OrderBy(w => Vector2.DistanceSquared(w.WorldPosition, at)).FirstOrDefault() is { } near ? near : hull;
            TryAddSubObjective(ref walk,
                constructor: () => new AIObjectiveGoTo(goal, character, objectiveManager) { CloseEnough = 60 },
                onCompleted: () => { RemoveSubObjective(ref walk); walkFails++; },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref walk);
                    if (character.CurrentHull == hull) walkFails++; else Quit("в отсек не пройти");
                });
            return;
        }

        // Burning: both hands, aimed, the trigger held.
        SteeringManager.Reset();
        if (!character.HeldItems.Contains(cutter)
            && !character.Inventory.TryPutItem(cutter, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }))
        {
            foreach (var held in character.HeldItems.ToList()) if (held != cutter) character.Inventory.TryPutItem(held, character, CharacterInventory.AnySlot);
            return;
        }
        Flora.SpareHull(torch);
        character.CursorPosition = at;
        if (character.Submarine is not null) character.CursorPosition -= character.Submarine.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        burning += deltaTime;
        if (lastHealth < 0) lastHealth = target.Health;
        // Every 2 s: if the flame reached only the growth in front of the root, the root gets what it was meant to (the same 10 a second).
        if (burning % 2 < deltaTime)
        {
            if (lastHealth - target.Health < 4 && burning > 2)
                flora.DamageBranch(target, torch.FireDamage * 2, BallastFloraBehavior.AttackType.Fire, character);
            lastHealth = target.Health;
        }
    }
}
