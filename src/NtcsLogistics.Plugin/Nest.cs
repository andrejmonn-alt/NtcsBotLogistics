using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Clearing a monster nest (the game's nest missions): once the sub stands within 150 m of the nest, two free security officers
/// with suits go out armed, kill the creatures around it and deal with the clutch — carried aboard when the mission wants it
/// delivered, smashed on the spot otherwise. Then they come back.
/// </summary>
internal static class Nest
{
    internal const int Raiders = 2;
    private const float Reach = 15000;

    // The game's NestMission class is internal: found by type name, its clutch and delivery flag read by reflection.
    private const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    internal static bool IsNest(Mission m) => m.GetType().Name == "NestMission";

    /// <summary>The clutch still to deal with: not destroyed, not already aboard one of the crew's subs.</summary>
    internal static List<Item> Clutch(Mission mission) =>
        (mission.GetType().GetField("items", Private)?.GetValue(mission) as List<Item> ?? new List<Item>())
        .Where(i => !i.Removed && i.Condition > 0 && (i.CurrentHull?.Submarine ?? i.GetRootInventoryOwner()?.Submarine) is not { Info.Type: SubmarineType.Player })
        .ToList();

    internal static bool Delivery(Mission mission) => mission.GetType().GetField("requireDelivery", Private)?.GetValue(mission) is true;

    internal static Vector2? Position(Mission mission) => mission.SonarLabels.Select(l => (Vector2?)l.Position).FirstOrDefault();

    internal static void Update(List<Character> bots, Submarine sub, Func<Character, bool> busy, Action<string, Color?> print)
    {
        if (Outpost.Docked() || Level.IsLoadedOutpost) return;
        var mission = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
            .FirstOrDefault(m => IsNest(m) && !m.Completed && m.State == 0 && Clutch(m).Count > 0);
        if (mission is null || Position(mission) is not { } nest) return;
        if (Mechanic.DistanceToHull(sub, nest) > Reach || sub.Velocity.Length() > 1f) return;
        var out_ = bots.Count(b => b.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Any(o => o is NestObjective));
        var freeSuit = Item.ItemList.Any(i => i.Submarine == sub && i.HasTag("diving".ToIdentifier()) && i.GetRootInventoryOwner() is not Character);
        foreach (var bot in bots.Where(b => !busy(b) && (freeSuit || HumanAIController.HasDivingSuit(b, requireSuitablePressureProtection: false))))
        {
            if (out_ >= Raiders) break;
            if (bot.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is NestObjective)) continue;
            ai.ObjectiveManager.AddObjective(new NestObjective(bot, ai.ObjectiveManager, mission, sub));
            out_++;
            bot.Report($"Выхожу на зачистку гнезда ({(int)(Mechanic.DistanceToHull(sub, nest) / 100)} м). Шлюз — на выход.",
                channel: Channel.Guard, identifier: $"ntcslogistics.nest.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"СБ: {bot.Name} идёт зачищать гнездо", Color.LightBlue);
        }
    }
}

/// <summary>One officer's raid on a nest: a gun from the sub, the creatures near the nest, the clutch, then home.</summary>
internal sealed class NestObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics nest".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    private readonly Mission mission;
    private readonly Submarine home;
    private AIObjectiveGetItem? getGun;
    private AIObjectiveGoTo? gotoObjective;
    private AIObjectiveCombat? combat;
    private AIObjectiveFindDivingGear? getSuit;
    private bool armed, returning;
    private float elapsed;

    internal NestObjective(Character character, AIObjectiveManager manager, Mission mission, Submarine home)
        : base(character, manager, priorityModifier: 1)
    {
        this.mission = mission;
        this.home = home;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Outside, above the game's own "back to safety" while the suit keeps him safe (as on the mechanics' trips).
        Priority = Abandon || IsCompleted ? 0 : character.CurrentHull is null && Mechanic.SafeOutside(character) ? Mechanic.OutsidePriority : 74;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    private void Return(string why)
    {
        if (returning) return;
        returning = true;
        character.Report($"Возвращаюсь на борт: {why}.", channel: Channel.Guard, identifier: "ntcslogistics.nestback".ToIdentifier(), minDurationBetweenSimilar: 20);
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;

        if (!returning)
        {
            if (elapsed > 600) Return("вышло время");
            else if (home.Velocity.Length() * 3.6f > MiningObjective.LeaveSpeedKmh) Return("лодка уходит");
            else if (character.CurrentHull is null && !character.IsProtectedFromPressure) Return("скафандр не держит давление");
        }
        if (returning)
        {
            if (character.Submarine == home) { IsCompleted = true; return; }
            var hull = Hull.HullList.Where(h => h.Submarine == home).OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault();
            if (hull is null) { Abandon = true; return; }
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager) { AllowGoingOutside = true },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => { RemoveSubObjective(ref gotoObjective); Abandon = true; });
            return;
        }

        if (!armed)
        {
            armed = true;
            if (Psychosis.Gun(character) is null)
            {
                TryAddSubObjective(ref getGun,
                    constructor: () => new AIObjectiveGetItem(character, new[] { "gun".ToIdentifier(), "weapon".ToIdentifier() }, objectiveManager, equip: true),
                    onCompleted: () => RemoveSubObjective(ref getGun),
                    onAbandon: () => RemoveSubObjective(ref getGun));
                return;
            }
        }

        if (!Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                onCompleted: () => RemoveSubObjective(ref getSuit),
                onAbandon: () => { RemoveSubObjective(ref getSuit); Abandon = true; character.Report("Скафандра на эту глубину нет — на зачистку не иду.", channel: Channel.Guard); }))) return;

        var nest = Nest.Position(mission) ?? character.WorldPosition;
        // The creatures first: anything hostile within 30 m of the nest or 15 m of him.
        var foe = Character.CharacterList.Where(c => c.IsHostile() && !c.IsHuman
                && (Vector2.Distance(c.WorldPosition, nest) < 3000 || Vector2.Distance(c.WorldPosition, character.WorldPosition) < 1500))
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (foe is not null)
        {
            var target = foe;
            TryAddSubObjective(ref combat,
                constructor: () => new AIObjectiveCombat(character, target, AIObjectiveCombat.CombatMode.Offensive, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref combat),
                onAbandon: () => RemoveSubObjective(ref combat));
            return;
        }

        var clutch = Nest.Clutch(mission).Where(i => i.GetRootInventoryOwner() != character).ToList();
        var carried = Nest.Clutch(mission).Where(i => i.GetRootInventoryOwner() == character).ToList();
        if (clutch.Count == 0)
        {
            Return(carried.Count > 0 ? $"кладка у меня ({carried.Count}), несу на борт" : "гнездо зачищено");
            return;
        }
        var egg = clutch.OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition)).First();
        if (Vector2.Distance(egg.WorldPosition, character.WorldPosition) > 150)
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(egg, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => { RemoveSubObjective(ref gotoObjective); Return("до гнезда не добраться"); });
            return;
        }
        // At the clutch: aboard if the mission wants it delivered (and it fits a pocket), smashed otherwise.
        if (Nest.Delivery(mission))
        {
            if (!character.Inventory.TryPutItem(egg, character, CharacterInventory.AnySlot)) Return("карманы полны, несу что взял");
        }
        else
        {
            egg.Condition = 0;
            character.Report($"Кладка уничтожена, осталось {clutch.Count - 1}.", channel: Channel.Guard,
                identifier: "ntcslogistics.nestsmash".ToIdentifier(), minDurationBetweenSimilar: 5);
        }
    }

    public override void Reset()
    {
        base.Reset();
        getGun = null;
        gotoObjective = null;
        combat = null;
        getSuit = null;
    }
}
