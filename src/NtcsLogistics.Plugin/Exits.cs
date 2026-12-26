using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The ways between the sub and the sea. A bot who cannot get through one airlock tries the next, and the next, until all have been
/// tried — both going out and coming home. On 26 Dec «Люк с кнопками» of the medical shuttle's airlock never opened for anyone: a miner
/// and the officer sent for him kept to the exits they knew and choked at the hull.
/// </summary>
internal static class Exits
{
    /// <summary>One way out: the waypoint in the outer door, the waypoint in the sea behind it, the room inside.</summary>
    internal sealed record Exit(WayPoint Door, WayPoint Out, Hull In)
    {
        internal string Name => $"{Door.ConnectedDoor?.Item.Name ?? "проём"} («{In.DisplayName.Value}»)";
    }

    private const float Interval = 2;
    private static readonly Identifier OxygenSource = "oxygensource".ToIdentifier(), Suit = "deepdiving".ToIdentifier();
    /// <summary>Exits a bot has just failed at (bot, outer door's waypoint): the others come first until this time.</summary>
    private static readonly Dictionary<(ushort Bot, ushort Exit), double> failed = new();
    private static readonly Dictionary<ushort, float> adrift = new();
    private static float timer;

    internal static bool HasAir(Character c, float percent) => HumanAIController.HasDivingSuit(c, conditionPercentage: percent);

    /// <summary>The worn suit's container, when the tank in it is below 60%; null when it will do (or no suit is worn).</summary>
    internal static ItemContainer? LowTank(Character c) =>
        HasAir(c, 60) ? null : c.Inventory?.FindEquippedItemByTag(Suit)?.GetComponent<ItemContainer>();

    internal static AIObjectiveContainItem FreshTank(Character c, ItemContainer suit, AIObjectiveManager manager)
    {
        var objective = new AIObjectiveContainItem(c, OxygenSource, suit, manager)
        {
            AllowToFindDivingGear = false,
            ConditionLevel = 60,
            RemoveExistingWhenNecessary = true,
            TargetSlot = suit.FindSuitableSubContainerIndex(OxygenSource),
        };
        objective.RemoveExistingPredicate = i => objective.IsInTargetSlot(i);
        return objective;
    }

    /// <summary>Every way out he may use, nearest first; never the guardhouse's hatch, nor one held shut by the docking circuit.</summary>
    private static List<Exit> All(Character c, Submarine sub)
    {
        var all = WayPoint.WayPointList
            .Where(w => w.Submarine == sub && w.ConnectedGap is { IsRoomToRoom: false }
                && (w.ConnectedDoor is not { } d || !d.IsStuck && !d.Item.IgnoreByAI(c) && !Brig.IsDisposal(d) && d.HasAccess(c)))
            .Select(w => (Door: w, Links: w.linkedTo.OfType<WayPoint>().ToList()))
            .Select(x => (x.Door,
                Out: x.Links.Where(o => o.CurrentHull is null && o.ConnectedGap is null)
                    .OrderByDescending(o => Vector2.DistanceSquared(o.WorldPosition, sub.WorldPosition)).FirstOrDefault(),
                In: x.Links.Select(o => o.CurrentHull).FirstOrDefault(h => h?.Submarine == sub) ?? (x.Door.CurrentHull?.Submarine == sub ? x.Door.CurrentHull : null)))
            .Where(x => x.Out is not null && x.In is not null)
            .Select(x => new Exit(x.Door, x.Out!, x.In!))
            .OrderBy(x => Vector2.DistanceSquared(x.Door.WorldPosition, c.WorldPosition)).ToList();
        // A real airlock where there is one: not a hatch from a dry room straight into the sea.
        static bool Lock(Hull h) => (h.RoomName ?? "").ToLowerInvariant() is var n && (n.Contains("шлюз") || n.Contains("airlock"));
        return all.Any(e => Lock(e.In)) ? all.Where(e => Lock(e.In)).ToList() : all;
    }

    /// <summary>The nearest exit he has not just failed at; when he has failed at all of them, the one he tried longest ago.</summary>
    internal static Exit? Next(Character c, Submarine sub)
    {
        double Until(Exit e) => failed.TryGetValue((c.ID, e.Door.ID), out var until) && until > Timing.TotalTime ? until : 0;
        return All(c, sub).OrderBy(Until).FirstOrDefault();
    }

    internal static int Count(Character c, Submarine sub) => All(c, sub).Count;

    internal static void Fail(Character c, Exit e)
    {
        failed[(c.ID, e.Door.ID)] = Timing.TotalTime + 120;
        // What held it, for the log: the next round shows why.
        var d = e.Door.ConnectedDoor;
        var state = d is null ? "без двери" : $"{(d.IsOpen ? "открыт" : "закрыт")}{(d.IsStuck ? ", заварен" : "")}{(d.IsJammed ? ", заклинен" : "")}, доступ {(d.HasAccess(c) ? "есть" : "нет")}, прочность {d.Item.ConditionPercentage:0}%";
        Mechanic.Log($"шлюз: {c.Name} не прошёл через {e.Name} — {state}, до него {Vector2.Distance(c.WorldPosition, e.Door.WorldPosition) / 100:0.#} м; пробует другой", Color.Orange);
    }

    /// <summary>
    /// At an outer door that stays shut: he pushes its button himself. The game's pathfinding presses it only while the path runs
    /// straight through, and a path worked out anew on the ladder never gets that far.
    /// </summary>
    internal static void Push(Character c, Exit e)
    {
        if (e.Door.ConnectedDoor is not { IsClosed: true, IsStuck: false, IsJammed: false } d || c.LockHands || !d.HasAccess(c)) return;
        if (Vector2.Distance(c.WorldPosition, e.Door.WorldPosition) > 200) return;
        d.TrySetState(true, isNetworkMessage: false, sendNetworkMessage: true);
    }

    /// <summary>Our bots in open water with no business there (their trip was called off, a rescue ended): home, trying every airlock.</summary>
    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        foreach (var key in failed.Where(f => f.Value <= Timing.TotalTime).Select(f => f.Key).ToList()) failed.Remove(key);
        if (Submarine.MainSub is not { } sub) return;
        foreach (var c in SubCache.GetOurBots())
        {
            if (c.Submarine is not null || c.CurrentHull is not null || c.IsDead || c.IsIncapacitated || c.AIController is not HumanAIController ai
                || Mechanic.DistanceToHull(sub, c.WorldPosition) > 15000)
            {
                adrift.Remove(c.ID);
                continue;
            }
            var jobs = ai.ObjectiveManager.Objectives;
            // Short of air: an escort or a rescue that has not reached its man yet is called off.
            if (!HasAir(c, 25)) jobs.RemoveAll(o => o is EscortObjective || o is RescueObjective r && c.SelectedCharacter != r.Target);
            if (jobs.Any(o => o is MiningObjective or EscortObjective or RescueObjective or PassExitObjective)
                || jobs.Any(o => o is PsychosisObjective)
                || HasAir(c, 25) && ai.ObjectiveManager.CurrentObjective is { } now && (now is AIObjectiveFixLeaks or AIObjectiveCombat
                    || ai.ObjectiveManager.IsOrder(now) || now.GetType().Assembly == typeof(Exits).Assembly))
            {
                adrift.Remove(c.ID);
                continue;
            }
            if ((adrift[c.ID] = adrift.GetValueOrDefault(c.ID) + Interval) < 4) continue;
            adrift.Remove(c.ID);
            ai.ObjectiveManager.AddObjective(new PassExitObjective(c, ai.ObjectiveManager, sub, home: true));
            print($"шлюз: {c.Name} за бортом без дела{(HasAir(c, 25) ? "" : ", воздух кончается")} — возвращается", Color.Orange);
        }
    }

    internal static void Reset()
    {
        failed.Clear();
        adrift.Clear();
    }
}

/// <summary>Through an airlock, home or out, the nearest first; one that does not let him through in time is left for the next.</summary>
internal sealed class PassExitObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics pass exit".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    public override bool KeepDivingGearOn => true;
    public override bool ForceRun => home;

    /// <summary>Seconds beside the door, and on the way in all, before the next exit is tried.</summary>
    private const float AtDoor = 12, OnTheWay = 45, PushAfter = 2;

    private readonly Submarine sub;
    private readonly bool home;
    private AIObjectiveGoTo? walk;
    private float beside, total, pushed;
    private bool through, hopeless;
    private int tries;
    /// <summary>The exit he is at, or came through.</summary>
    internal Exits.Exit? Current { get; private set; }

    internal PassExitObjective(Character character, AIObjectiveManager manager, Submarine sub, bool home)
        : base(character, manager, priorityModifier: 1)
    {
        this.sub = sub;
        this.home = home;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // On its own it brings a man home: before anything else out there.
        Priority = Abandon || IsCompleted ? 0 : AIObjectiveManager.MaxObjectivePriority + 1;
        return Priority;
    }

    private bool Passed => home ? character.Submarine == sub && character.CurrentHull is not null : character.Submarine is null && character.CurrentHull is null;

    protected override bool CheckObjectiveState()
    {
        if (Passed) { IsCompleted = true; return true; }
        if (hopeless && !Abandon) Abandon = true;
        return false;
    }

    /// <summary>The clock runs while he swims too (the work step below does not).</summary>
    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        Clock(deltaTime);
    }

    private double last;

    private void Clock(float deltaTime)
    {
        // As a step of another task the game may not call Update on it, or call it as well as the work step: counted once by the clock.
        var now = Timing.TotalTime;
        var passed = last <= 0 ? 0 : (float)Math.Min(now - last, 1);
        last = now;
        if (Current is not { } exit || Abandon || hopeless || Passed) return;
        total += passed;
        if (Vector2.Distance(character.WorldPosition, exit.Door.WorldPosition) < 300) beside += passed;
        if (beside > PushAfter && (pushed -= passed) <= 0)
        {
            pushed = 0.5f;
            Exits.Push(character, exit);
        }
        if (beside > AtDoor || total > OnTheWay) Give();
    }

    private void Give()
    {
        if (Current is not { } exit) return;
        Exits.Fail(character, exit);
        RemoveSubObjective(ref walk);
        PathSteering?.ResetPath();
        Current = null;
        through = false;
        beside = total = 0;
        // Going out: every exit once. Home: round and round, there is nowhere else to go.
        // Said through the check, not here: this may run while the task above goes through its steps, and it must not lose one meanwhile.
        if (++tries >= Math.Max(1, Exits.Count(character, sub)) && !home) { hopeless = true; return; }
        character.Report("Шлюз не открывается — иду к другому.", identifier: $"ntcslogistics.nextexit.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
    }

    protected override void Act(float deltaTime)
    {
        if (hopeless) return;
        if (Current is null)
        {
            Current = Exits.Next(character, sub);
            if (Current is null) { Abandon = true; return; }
            Mechanic.Log($"{character.Name}: {(home ? "возвращаюсь" : "выхожу")} через {Current.Name}", Color.LightBlue);
        }
        if (subObjectives.Any()) return;
        var exit = Current;
        // First up to the door on his own side, then through it.
        if (!through)
        {
            through = true;
            if (home && Vector2.Distance(character.WorldPosition, exit.Out.WorldPosition) > 150)
            {
                Walk(exit.Out, 100);
                return;
            }
        }
        if (home) Walk(exit.In, 0); else Walk(exit.Out, 40);
    }

    private void Walk(ISpatialEntity to, float close) => TryAddSubObjective(ref walk,
        constructor: () => close > 0
            ? new AIObjectiveGoTo(to, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = close }
            : new AIObjectiveGoTo(to, character, objectiveManager) { AllowGoingOutside = true },
        onCompleted: () => RemoveSubObjective(ref walk),
        onAbandon: () => { RemoveSubObjective(ref walk); Give(); });

    public override void Reset()
    {
        base.Reset();
        walk = null;
        Current = null;
        through = false;
    }
}
