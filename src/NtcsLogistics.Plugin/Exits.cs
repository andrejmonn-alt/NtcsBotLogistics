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
    /// <summary>What the crew has learned this round about each exit: how often someone got through, how often not.</summary>
    private static readonly Dictionary<ushort, (int Passed, int Failed)> known = new();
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
        bool Dead(Exit e) => known.GetValueOrDefault(e.Door.ID) is { Passed: 0, Failed: >= 2 };
        // All() gives them nearest first, and the sorting keeps that order among equals.
        return All(c, sub).OrderBy(e => Dead(e) ? 1 : 0).ThenBy(Until).FirstOrDefault();
    }

    internal static void Passed(Character c, Exit e)
    {
        failed.Remove((c.ID, e.Door.ID));
        var k = known.GetValueOrDefault(e.Door.ID);
        known[e.Door.ID] = (k.Passed + 1, k.Failed);
        Mechanic.Log($"шлюз: {c.Name} прошёл через {e.Name}", Color.LightGreen);
    }

    internal static int Count(Character c, Submarine sub) => All(c, sub).Count;

    internal static void Fail(Character c, Exit e)
    {
        failed[(c.ID, e.Door.ID)] = Timing.TotalTime + 120;
        var k = known.GetValueOrDefault(e.Door.ID);
        known[e.Door.ID] = (k.Passed, k.Failed + 1);
        // What held it, for the log: the next round shows why.
        var d = e.Door.ConnectedDoor;
        var state = d is null ? "без двери" : $"{(d.IsOpen ? "открыт" : "закрыт")}{(d.IsStuck ? ", заварен" : "")}{(d.IsJammed ? ", заклинен" : "")}, доступ {(d.HasAccess(c) ? "есть" : "нет")}, прочность {d.Item.ConditionPercentage:0}%";
        Mechanic.Log($"шлюз: {c.Name} не прошёл через {e.Name} — {state}, до него {Vector2.Distance(c.WorldPosition, e.Door.WorldPosition) / 100:0.#} м ({c.CurrentHull?.DisplayName.Value ?? "за бортом"}{(c.IsClimbing ? ", на трапе" : "")}); пробует другой", Color.Orange);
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
        known.Clear();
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

    /// <summary>
    /// Seconds beside a door that stays shut; beside an open one (the lock fills, the stream pushes him back); on the way in all.
    /// Then the next exit.
    /// </summary>
    private const float AtShut = 12, AtOpen = 45, OnTheWay = 90, PushAfter = 2;

    private readonly Submarine sub;
    private readonly bool home;
    private AIObjectiveGoTo? walk;
    private float shut, open, total, pushed;
    private int lost;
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
        if (Passed)
        {
            if (Current is { } way) Exits.Passed(character, way);
            IsCompleted = true;
            return true;
        }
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
        if (Current is not { } exit || Abandon || hopeless) return;
        // While a walk is on, the game neither asks whether he is through nor lets him do anything else: it is ended here, once he is
        // through or in the open doorway (the rest is swum by hand).
        var inDoorway = Doorway(exit, out _, out var along, out _);
        if (Passed || inDoorway) RemoveSubObjective(ref walk);
        if (Passed) return;
        total += passed;
        var near = Vector2.Distance(character.WorldPosition, exit.Door.WorldPosition);
        var closed = !(inDoorway && along > 40) && exit.Door.ConnectedDoor is { IsOpen: false, IsBroken: false };
        if (near < 300) { if (closed) shut += passed; else open += passed; }
        if (closed && near < 200 && (shut > PushAfter || open > 0) && (pushed -= passed) <= 0)
        {
            pushed = 0.5f;
            Exits.Push(character, exit);
        }
        if (shut > AtShut || open > AtOpen || total > OnTheWay) Give();
    }

    private void Give()
    {
        if (Current is not { } exit) return;
        Exits.Fail(character, exit);
        RemoveSubObjective(ref walk);
        PathSteering?.ResetPath();
        Current = null;
        through = false;
        shut = open = total = 0;
        lost = 0;
        // Going out: every exit once. Home: round and round, there is nowhere else to go.
        // Said through the check, not here: this may run while the task above goes through its steps, and it must not lose one meanwhile.
        if (++tries >= Math.Max(1, Exits.Count(character, sub)) && !home) { hopeless = true; return; }
        character.Report("Здесь не пройти — иду к другому шлюзу.", identifier: $"ntcslogistics.nextexit.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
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
        var exit = Current;
        if (Swim(deltaTime, exit)) return;
        if (subObjectives.Any()) return;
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
        // Lost his way far from the door (the suit just put on, a door on the way closing): not the airlock's fault, twice more.
        onAbandon: () =>
        {
            RemoveSubObjective(ref walk);
            if (Current is { } exit && Vector2.Distance(character.WorldPosition, exit.Door.WorldPosition) > 300 && ++lost < 3)
            {
                PathSteering?.ResetPath();
                through = false;
                return;
            }
            Give();
        });

    /// <summary>
    /// In the open doorway he swims straight through, and on. The game counts him as aboard until he is 1.5 m from every opening of the
    /// hull, while the way it gives him ends 1.1 m behind the door: before, he reached that point in the sea, was still «aboard», waited
    /// out his time, turned round and said the airlock did not work (26 Dec, 18:21–18:28, seven times).
    /// </summary>
    private bool Swim(float deltaTime, Exits.Exit exit)
    {
        if (!Doorway(exit, out var dir, out var along, out var off)) return false;
        RemoveSubObjective(ref walk);
        if (character.IsClimbing && dir.Y < 0) character.AnimController.StopClimbing();
        var steer = dir;
        if (along < 40) steer -= off / 60;
        SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(steer) * 2);
        return true;
    }

    /// <summary>In or just beside the open doorway: the way through it, how far along it he is, how far to the side.</summary>
    private bool Doorway(Exits.Exit exit, out Vector2 dir, out float along, out Vector2 off)
    {
        dir = off = Vector2.Zero;
        along = 0;
        var door = exit.Door.WorldPosition;
        // Along the door's own axis, not towards the waypoint, which may lie to one side.
        var gap = exit.Door.ConnectedGap;
        var side = exit.Out.WorldPosition - door;
        var outward = gap is { IsHorizontal: true } ? new Vector2(Math.Sign(side.X), 0) : new Vector2(0, Math.Sign(side.Y));
        if (outward == Vector2.Zero) return false;
        dir = home ? -outward : outward;
        var from = character.WorldPosition - door;
        along = Vector2.Dot(from, dir);
        off = from - dir * along;
        // Shut: nothing to do before it; behind it (the airlock's own circuit shuts it after him) he just goes on.
        if (along <= 40 && exit.Door.ConnectedDoor is { IsOpen: false, IsBroken: false }) return false;
        // From beside the doorway on his own side, till he is counted as through.
        if (along < -130 || along > 400 || off.Length() > (along > 40 ? 300 : 90)) return false;
        // Up through a hatch out of a dry room: the ladder first.
        return !(dir.Y > 0 && !character.AnimController.InWater);
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
        Current = null;
        through = false;
    }
}
