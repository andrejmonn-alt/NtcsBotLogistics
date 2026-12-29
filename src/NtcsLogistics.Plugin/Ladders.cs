using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Bots jammed on a ladder. The game's path-following sometimes leaves a bot hanging at the top of a shaft under a hatch, climbing
/// in place: a suit catches on the hatch frame, or the next waypoint flips between the rooms above and below. Others follow him
/// onto the same ladder and hang there too — five men in the shaft under the engine room at 22:45 (Legat-3), two of them dragging
/// the wounded. A bot that has not moved 40 px in 6 s on a ladder while he has something to do gets a fresh path; still hanging
/// at 12 s he lets go of the ladder (he drops to the landing below) and paths again from there.
/// </summary>
internal static class Ladders
{
    private const float Interval = 1;
    private static float timer;
    private static readonly Dictionary<ushort, (Vector2 Pos, double Since, int Stage)> watch = new();
    private static readonly Dictionary<ushort, double> reported = new();

    internal static void Reset()
    {
        watch.Clear();
        reported.Clear();
        wanting.Clear();
        taken.Clear();
        foreach (var d in kept.Keys.ToList()) KeepOpen(d, false);
        kept.Clear();
    }

    // ---- hatches over a man carrying another ----

    /// <summary>Hatches held open for a carrier, and when one was last near.</summary>
    private static readonly Dictionary<Barotrauma.Items.Components.Door, double> kept = new();
    private static readonly System.Reflection.MethodInfo? keepOpenSetter =
        typeof(Barotrauma.Items.Components.Door).GetProperty("BotsShouldKeepOpen")?.GetSetMethod(true);

    private static void KeepOpen(Barotrauma.Items.Components.Door door, bool on)
    {
        try { keepOpenSetter?.Invoke(door, new object[] { on }); }
        catch { /* the game changed: nothing held */ }
    }

    /// <summary>
    /// A bot carrying someone up or down a ladder: the hatches within 3 m of him stay open until he is through. The game's bots shut a
    /// hatch behind them as soon as their own body is past it — on the patient's legs, and both hang under it (Corinne Suarez,
    /// Legat-3, twice in a minute at the trauma room's hatch). Given back 3 s after the last carrier leaves.
    /// </summary>
    private static void Carriers(double now)
    {
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsBot || c.IsDead || c.SelectedCharacter is null || !c.IsClimbing || c.Submarine is null) continue;
            foreach (var item in Item.ItemList)
            {
                if (item.Submarine != c.Submarine || item.GetComponent<Barotrauma.Items.Components.Door>() is not { LinkedGap: { IsHorizontal: false } } door) continue;
                if (Math.Abs(item.WorldPosition.X - c.WorldPosition.X) > 150 || Math.Abs(item.WorldPosition.Y - c.WorldPosition.Y) > 300) continue;
                if (!kept.ContainsKey(door)) KeepOpen(door, true);
                kept[door] = now;
                if (!door.IsOpen && !door.IsBroken && !door.IsStuck) door.TrySetState(true, isNetworkMessage: false, sendNetworkMessage: true);
            }
        }
        foreach (var (door, at) in kept.ToList())
            if (now - at > 3 || door.Item.Removed) { KeepOpen(door, false); kept.Remove(door); }
    }

    // ---- a hatch he goes round and round ----

    /// <summary>Who wants through which hatch, up or down: since when he has been about it, and when his path last led there.</summary>
    private static readonly Dictionary<ushort, (Barotrauma.Items.Components.Door Hatch, int Dir, Vector2 At, double Since, double Seen)> wanting = new();
    private static readonly Dictionary<ushort, double> taken = new();

    /// <summary>
    /// He has to go through a hatch with a ladder and for 8 s gets no further: on the Legat the two waypoints of a hatch lie one on the other in
    /// the wrong order, and he steps to and fro on it, on and off the ladder. A miner and her escort spent three minutes so, one over the
    /// other, before they came to the airlock (29 Dec, 18:31–18:34). He is then taken through by hand (<see cref="LadderObjective"/>).
    /// </summary>
    private static void Hatchways(double now, Action<string, Color?> print)
    {
        foreach (var c in SubCache.GetOurBots())
        {
            if (c.IsDead || c.IsIncapacitated || c.LockHands || c.CurrentHull is null || c.Submarine is null || c.AIController is not HumanAIController ai
                || ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle or LadderObjective)
            {
                wanting.Remove(c.ID);
                continue;
            }
            Barotrauma.Items.Components.Door? hatch = null;
            var dir = 0;
            if (ai.PathSteering?.CurrentPath is { Unreachable: false } path)
                for (var i = Math.Max(0, path.CurrentIndex); i < path.Nodes.Count && i < path.CurrentIndex + 4; i++)
                {
                    if (path.Nodes[i].ConnectedDoor is not { LinkedGap: { IsHorizontal: false, IsRoomToRoom: true } } d) continue;
                    var y = d.Item.WorldPosition.Y;
                    if (Math.Abs(d.Item.WorldPosition.X - c.WorldPosition.X) > 200 || Math.Abs(y - c.WorldPosition.Y) > 260) break;
                    var beyond = path.Nodes.Skip(i + 1).FirstOrDefault(n => Math.Abs(n.WorldPosition.Y - y) > 60);
                    dir = Math.Sign(beyond is not null ? beyond.WorldPosition.Y - y : y - c.WorldPosition.Y);
                    // Through already.
                    if (dir != 0 && (c.WorldPosition.Y - y) * dir < Beyond(d, dir)) hatch = d;
                    break;
                }
            if (!wanting.TryGetValue(c.ID, out var w))
            {
                if (hatch is not null) wanting[c.ID] = (hatch, dir, c.WorldPosition, now, now);
                continue;
            }
            if (hatch is null)
            {
                if (now - w.Seen > 4 || Vector2.Distance(w.At, c.WorldPosition) > 250) wanting.Remove(c.ID);
                continue;
            }
            if (hatch != w.Hatch || dir != w.Dir || Vector2.Distance(w.At, c.WorldPosition) > 250) { wanting[c.ID] = (hatch, dir, c.WorldPosition, now, now); continue; }
            wanting[c.ID] = w with { Seen = now };
            if (now - w.Since < 8 || taken.TryGetValue(c.ID, out var last) && now - last is >= 0 and < 15) continue;
            // One at a time through a hatch.
            if (SubCache.GetOurBots().Any(o => o != c && o.AIController is HumanAIController oa && oa.ObjectiveManager.Objectives.Any(x => x is LadderObjective l && l.Hatch == hatch))) continue;
            var ladder = Item.ItemList.Where(i => i.Submarine == c.Submarine && Math.Abs(i.WorldPosition.X - hatch.Item.WorldPosition.X) < 90)
                .Select(i => i.GetComponent<Barotrauma.Items.Components.Ladder>()).OfType<Barotrauma.Items.Components.Ladder>()
                .FirstOrDefault(l => l.Item.WorldRect is var r && r.Y > hatch.Item.WorldPosition.Y && r.Y - r.Height < hatch.Item.WorldPosition.Y);
            if (ladder is null || !hatch.IsOpen && (hatch.IsStuck || !hatch.HasAccess(c)) || hatch.LinkedGap.linkedTo.OfType<Hull>().Any(h => h.FireSources.Count > 0)) continue;
            taken[c.ID] = now;
            wanting.Remove(c.ID);
            ai.ObjectiveManager.AddObjective(new LadderObjective(c, ai.ObjectiveManager, hatch, ladder, dir));
            print($"трап: {c.Name} топчется у люка «{hatch.Item.Name}» ({c.CurrentHull.DisplayName.Value}) — проводим {(dir > 0 ? "вверх" : "вниз")}", Color.LightBlue);
        }
    }

    /// <summary>How far past the hatch the middle of his body is once he stands in the next room (a low ballast lets nobody 1.3 m down).</summary>
    internal static float Beyond(Barotrauma.Items.Components.Door hatch, int dir)
    {
        if (dir > 0) return 90;
        var below = hatch.LinkedGap.linkedTo.OfType<Hull>().OrderBy(h => h.WorldPosition.Y).FirstOrDefault();
        return below is null ? 130 : Math.Clamp(below.Rect.Height - 125, 50, 130);
    }

    /// <summary>Held open while somebody is being taken through.</summary>
    internal static void Hold(Barotrauma.Items.Components.Door d)
    {
        if (!kept.ContainsKey(d)) KeepOpen(d, true);
        kept[d] = Timing.TotalTime;
        if (!d.IsOpen && !d.IsBroken && !d.IsStuck) d.TrySetState(true, isNetworkMessage: false, sendNetworkMessage: true);
    }

    private static IEnumerable<Barotrauma.Items.Components.Door> Hatches(Character c) => c.Submarine is null ? [] : Item.ItemList
        .Where(i => i.Submarine == c.Submarine && Math.Abs(i.WorldPosition.X - c.WorldPosition.X) < 150 && Math.Abs(i.WorldPosition.Y - c.WorldPosition.Y) < 250)
        .Select(i => i.GetComponent<Barotrauma.Items.Components.Door>()).OfType<Barotrauma.Items.Components.Door>().Where(d => d.LinkedGap is { IsHorizontal: false, IsRoomToRoom: true });

    /// <summary>An inner hatch with no flood behind it, that he may open.</summary>
    private static void Unshut(Character c, double now)
    {
        foreach (var d in Hatches(c).Where(d => !d.IsOpen && !d.IsBroken && !d.IsStuck && d.Item.HasAccess(c) && d.HasAccess(c)
                     && !d.LinkedGap.linkedTo.OfType<Hull>().Any(h => h.WaterPercentage > 60 || h.FireSources.Count > 0)).ToList())
        {
            if (!kept.ContainsKey(d)) KeepOpen(d, true);
            kept[d] = now;
            d.TrySetState(true, isNetworkMessage: false, sendNetworkMessage: true);
        }
    }

    /// <summary>What was round him, for the log: hatches, water, others on the ladder, where the path leads.</summary>
    private static string Around(Character c, HumanAIController ai)
    {
        var hatches = Hatches(c).Select(d => d.IsOpen ? "люк открыт" : d.IsStuck ? "люк заварен" : "люк закрыт").ToList();
        var others = Character.CharacterList.Count(o => o != c && !o.IsDead && o.IsClimbing && Vector2.Distance(o.WorldPosition, c.WorldPosition) < 250);
        var node = ai.PathSteering?.CurrentPath?.CurrentNode;
        var way = node is null ? "пути нет" : $"до точки {node.ID}: {node.WorldPosition.X - c.WorldPosition.X:0}, {node.WorldPosition.Y - c.WorldPosition.Y:0}";
        return $"{(hatches.Count == 0 ? "люка рядом нет" : string.Join(", ", hatches))}, вода {c.CurrentHull?.WaterPercentage ?? 0:0}%, на трапе ещё {others}, {way}";
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        var now = Timing.TotalTime;
        Carriers(now);
        Hatchways(now, print);
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsBot || c.IsDead || c.IsIncapacitated || !c.IsOurCrew() || !c.IsClimbing || c.AIController is not HumanAIController ai
                || ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle)
            {
                watch.Remove(c.ID);
                continue;
            }
            if (!watch.TryGetValue(c.ID, out var w) || Vector2.Distance(w.Pos, c.WorldPosition) > 40)
            {
                watch[c.ID] = (c.WorldPosition, now, 0);
                continue;
            }
            var stuck = now - w.Since;
            // A closed hatch by him: opened, and held for 3 s.
            if (stuck > 3) Unshut(c, now);
            if (w.Stage == 0 && stuck > 6)
            {
                ai.PathSteering?.ResetPath();
                ai.SteeringManager.Reset();
                watch[c.ID] = (w.Pos, w.Since, 1);
            }
            // Two hanging on one ladder do not let go in the same second, or they take hold of it again together.
            else if (w.Stage == 1 && stuck > 10 + c.ID % 3 * 2)
            {
                // Holding someone: let him go first, or both hang.
                if (c.SelectedCharacter is not null) c.DeselectCharacter();
                c.AnimController.StopClimbing();
                ai.PathSteering?.ResetPath();
                watch[c.ID] = (c.WorldPosition, now, 0);
                if (!reported.TryGetValue(c.ID, out var at) || now - at > 60)
                {
                    reported[c.ID] = now;
                    print($"трап: {c.Name} завис на трапе ({c.CurrentHull?.DisplayName.Value ?? "?"}) {stuck:0} с — отпустил трап, ищет путь заново ({ai.ObjectiveManager.CurrentObjective?.DebugTag}; {Around(c, ai)})", Color.Orange);
                }
            }
        }
    }
}

/// <summary>By the ladder through one hatch: to the ladder, takes hold, up or down till he is well through. Ten seconds at the most.</summary>
internal sealed class LadderObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics ladder".ToIdentifier();
    protected override bool AllowInAnySub => true;
    protected override bool AllowOutsideSubmarine => true;
    public override bool KeepDivingGearOn => true;
    internal Barotrauma.Items.Components.Door Hatch { get; }
    private readonly Barotrauma.Items.Components.Ladder ladder;
    private readonly int dir;
    private readonly double since = Timing.TotalTime;
    private double grab;

    internal LadderObjective(Character c, AIObjectiveManager manager, Barotrauma.Items.Components.Door hatch, Barotrauma.Items.Components.Ladder ladder, int dir) : base(c, manager, priorityModifier: 1)
    {
        Hatch = hatch;
        this.ladder = ladder;
        this.dir = dir;
    }

    protected override float GetPriority() => Priority = Abandon || IsCompleted ? 0 : AIObjectiveManager.MaxObjectivePriority + 2;

    private bool Through => (character.WorldPosition.Y - Hatch.Item.WorldPosition.Y) * dir > Ladders.Beyond(Hatch, dir);

    protected override bool CheckObjectiveState()
    {
        if (!Through) return false;
        PathSteering?.ResetPath();
        return IsCompleted = true;
    }

    public override void Update(float deltaTime)
    {
        // Counted here: with something above it in priority the work step does not run.
        if (!IsCompleted && !Abandon && (Timing.TotalTime - since is < 0 or > 10 || character.IsIncapacitated || Hatch.Item.Removed || ladder.Item.Removed))
        {
            PathSteering?.ResetPath();
            Abandon = true;
        }
        base.Update(deltaTime);
    }

    protected override void Act(float deltaTime)
    {
        Ladders.Hold(Hatch);
        var aside = ladder.Item.WorldPosition.X - character.WorldPosition.X;
        if (!character.IsClimbing && character.AnimController.InWater)
        {
            SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(new Vector2(aside / 50, dir * 2)) * 2);
            return;
        }
        if (!character.IsClimbing)
        {
            if (Math.Abs(aside) > 25) { SteeringManager.SteeringManual(deltaTime, new Vector2(Math.Sign(aside), 0)); }
            else SteeringManager.Reset();
            if (Math.Abs(aside) < 60 && Timing.TotalTime >= grab)
            {
                grab = Timing.TotalTime + 0.4;
                ladder.Item.TryInteract(character, forceSelectKey: true);
            }
            return;
        }
        SteeringManager.SteeringManual(deltaTime, new Vector2(0, dir * 2));
    }
}
