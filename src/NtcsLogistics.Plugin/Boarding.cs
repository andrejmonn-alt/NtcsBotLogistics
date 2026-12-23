using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>Helpers for a visiting shuttle docked on our top hatch: where the hatch is on each side, who is our security.</summary>
internal static class Boarding
{
    /// <summary>The room right under (our side) or right over (their side) a docking port: where people stand "at the hatch".</summary>
    internal static Hull? HullAt(DockingPort port, bool below)
    {
        var sub = port.Item.Submarine;
        var sign = below ? -1 : 1;
        foreach (var dy in new[] { 60, 120, 200, 300, 420 })
            if (Hull.FindHull(port.Item.WorldPosition + new Vector2(0, sign * dy), null, useWorldCoordinates: true) is { } h && h.Submarine == sub)
                return h;
        return Hull.HullList.Where(h => h.Submarine == sub)
            .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, port.Item.WorldPosition)).FirstOrDefault();
    }

    private static readonly HashSet<Door> opened = new();

    /// <summary>
    /// Makes sure bots can walk through a docked pair of ports. The game joins the two subs' paths only through a waypoint sitting
    /// on each hatch's gap; a sub built without one (common in custom subs) leaves no path at all between them — every guest gives
    /// each room up in seconds. Missing that, the nearest path waypoints on each side are joined, and the hatches are opened for the
    /// crossing (shut again by <see cref="Seal"/> before undocking).
    /// </summary>
    internal static void Bridge(DockingPort port, Action<string, Color?> print)
    {
        if (port.DockingTarget is not { } other) return;
        WayPoint? DoorPoint(DockingPort p) => p.Door is { LinkedGap: { } gap } ? WayPoint.WayPointList.FirstOrDefault(wp => wp.ConnectedGap == gap) : null;
        WayPoint? Near(DockingPort p) => WayPoint.WayPointList
            .Where(wp => wp.Submarine == p.Item.Submarine && wp.SpawnType == SpawnType.Path && wp.CurrentHull is not null)
            .OrderBy(wp => Vector2.DistanceSquared(wp.WorldPosition, p.Item.WorldPosition)).FirstOrDefault();
        var a = DoorPoint(port);
        var b = DoorPoint(other);
        var ga = a ?? Near(port);
        var gb = b ?? Near(other);
        if (ga is null || gb is null) { print($"люк: нет точек пути у {(ga is null ? port.Item.Submarine.Info.Name : other.Item.Submarine.Info.Name)} — гости не пройдут", Color.Orange); return; }
        var linked = ga.linkedTo.Contains(gb) || gb.linkedTo.Contains(ga);
        if (!linked) ga.ConnectTo(gb);
        if (a is null || b is null)
            foreach (var d in new[] { port.Door, other.Door })
                if (d is not null && !d.IsOpen) { d.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: true); opened.Add(d); }
        print($"люк: {port.Item.Submarine.Info.Name} ↔ {other.Item.Submarine.Info.Name} — точка у люка {(a is null ? "нет (взята ближайшая)" : "есть")} / {(b is null ? "нет (взята ближайшая)" : "есть")}, "
            + (linked ? "путь был" : "путь проложен модом") + (a is null || b is null ? ", люки открыты на время" : ""), null);
    }

    /// <summary>Shuts hatches <see cref="Bridge"/> opened (before undocking: an open top hatch at sea floods the sub).</summary>
    internal static void Seal(DockingPort port)
    {
        foreach (var d in new[] { port.Door, port.DockingTarget?.Door })
            if (d is not null && opened.Remove(d) && d.IsOpen) d.TrySetState(open: false, isNetworkMessage: false, sendNetworkMessage: true);
    }

    /// <summary>Near the hatch: in that room, or within a few steps of the port.</summary>
    internal static bool AtHatch(Character c, DockingPort port, Hull? hull) =>
        c.CurrentHull == hull || Vector2.Distance(c.WorldPosition, port.Item.WorldPosition) < 300;

    /// <summary>Puts <paramref name="c"/> on a post at <paramref name="hull"/> (replacing any older post of his).</summary>
    internal static PostObjective? Post(Character c, Hull hull, bool armed, Func<bool> stillOn)
    {
        if (c.AIController is not HumanAIController ai) return null;
        foreach (var old in ai.ObjectiveManager.Objectives.OfType<PostObjective>().ToList()) old.Abandon = true;
        var post = new PostObjective(c, ai.ObjectiveManager, hull, armed, stillOn);
        ai.ObjectiveManager.AddObjective(post);
        return post;
    }
}

/// <summary>
/// Stands at a room and waits there (the hatch watch of our security, the landing party waiting for its shuttle); armed, with his
/// gun in hand. Lasts while <see cref="stillOn"/> holds.
/// </summary>
internal sealed class PostObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics post".ToIdentifier();
    public override bool IgnoreUnsafeHulls => true;
    protected override bool AllowInAnySub => true;

    internal Hull Hull { get; }
    private readonly bool armed;
    private readonly Func<bool> stillOn;
    private AIObjectiveGoTo? walk;
    private bool drawn;

    internal PostObjective(Character character, AIObjectiveManager manager, Hull hull, bool armed, Func<bool> stillOn)
        : base(character, manager, priorityModifier: 1)
    {
        Hull = hull;
        this.armed = armed;
        this.stillOn = stillOn;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Above routine orders (a turret, a patrol: about 70), below an arrest (85) and a fight. Our own crew under an alert with
        // monsters at the hull: below the guns — the post waits.
        Priority = Abandon || IsCompleted ? 0
            : character.IsOurCrew() && Readiness.Current >= Readiness.Grade.Повышенная && !Outpost.Docked() ? 30
            : 80;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (!stillOn()) IsCompleted = true;
        return IsCompleted;
    }

    internal bool There => character.CurrentHull == Hull;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (!There)
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(Hull, character, objectiveManager) { CloseEnough = 100 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => RemoveSubObjective(ref walk));
            return;
        }
        character.AIController.SteeringManager.Reset();
        if (armed && !drawn)
        {
            drawn = true;
            var gun = character.Inventory?.FindItem(i => i.GetComponent<RangedWeapon>() is not null, recursive: true);
            if (gun is not null && !character.HeldItems.Contains(gun))
                character.Inventory!.TryPutItem(gun, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand });
        }
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}

/// <summary>
/// Faction enemies aboard our sub: a visiting crew shoots, on sight, the people of the factions it is at war with — the Coalition
/// separatists and the Church of the Husk, the separatists the Coalition, the RKKF the Coalition and the Church of the Husk. Passengers included
/// (an escorted separatist civilian is a separatist).
/// </summary>
internal static class Executions
{
    private static readonly Dictionary<string, string[]> Enemies = new()
    {
        ["coalition"] = ["separatists", "huskcult"],
        ["separatists"] = ["coalition"],
        ["rkkf"] = ["coalition", "huskcult"],
    };
    private static readonly HashSet<(ushort Shooter, ushort Victim)> ordered = new();
    private static float timer;

    internal static void Reset() => ordered.Clear();

    /// <summary>Whose people a person is: his own faction, else (an escorted passenger) the faction of the escort mission.</summary>
    internal static string? FactionOf(Character c)
    {
        if (!c.Faction.IsEmpty) return c.Faction.Value.ToLowerInvariant();
        if (!c.IsEscorted) return null;
        return GameMain.GameSession?.Missions
            .Where(m => m.GetType().Name == "EscortMission")
            .SelectMany(m => m.Prefab.ReputationRewards).FirstOrDefault(r => r.Amount > 0)?.FactionIdentifier.Value.ToLowerInvariant();
    }

    /// <summary>An execution under way: our security does not take the shooter for an attacker.</summary>
    internal static bool Lawful(Character shooter, Character victim) => ordered.Contains((shooter.ID, victim.ID));

    internal static void Update(float deltaTime, RkkfVisit visit, string faction, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1.5f;
        if (Submarine.MainSub is not { } us || !Enemies.TryGetValue(faction, out var foes)) return;
        var shooters = visit.Crew.Where(c => !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed && c.Submarine == us
            && c.AIController is HumanAIController && c.TeamID != CharacterTeamType.Team2).ToList();
        if (shooters.Count == 0) return;
        foreach (var victim in Character.CharacterList.Where(v => !v.IsDead && v.IsHuman && v.Submarine == us && !visit.Crew.Contains(v)
                     && FactionOf(v) is { } f && foes.Contains(f)).ToList())
        {
            foreach (var s in shooters.Where(s => (s.CurrentHull == victim.CurrentHull || Vector2.Distance(s.WorldPosition, victim.WorldPosition) < 800)
                         && s.CanSeeTarget(victim)))
            {
                if (!ordered.Add((s.ID, victim.ID)) || s.AIController is not HumanAIController ai) continue;
                ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(s, victim, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
                s.Speak($"{victim.Name} — {Wanted.FactionName(FactionOf(victim)!)}! Огонь!", identifier: $"ntcslogistics.exec.{victim.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
                print($"расстрел: {s.Name} ({Wanted.FactionName(faction)}) открыл огонь по {victim.Name} ({Wanted.FactionName(FactionOf(victim)!)}) у нас на борту", Color.OrangeRed);
            }
        }
    }
}
