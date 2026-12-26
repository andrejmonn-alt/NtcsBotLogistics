using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Hatches that a docking circuit keeps shut while the sub is not docked. The port sends its state ("0" = not docked) every frame, and
/// when that signal reaches the hatch's set_state the hatch is slammed shut again right after a bot opens it: the bot hangs at the
/// hatch forever. While undocked such a hatch is marked "ignored by bots", so their pathfinding takes another exit (an airlock);
/// once docked, or when the hatch is open, the mark is removed. Only marks we set ourselves are ever removed, and a hatch is never
/// marked when it is the only way out.
/// </summary>
internal static class Airlocks
{
    private static readonly HashSet<Door> marked = [];

    /// <summary>Hatches given up on after someone stood at them a minute: ignored until this time.</summary>
    private static readonly Dictionary<Door, double> stuckMarked = new();
    /// <summary>Per bot: the hatch he stands at, since when, and where he stood.</summary>
    private static readonly Dictionary<ushort, (Door Door, double Since, Vector2 At)> waiting = new();
    private const double StuckSeconds = 25;
    private const double GiveUpSeconds = 180;
    private const float AtDoor = 160;

    /// <summary>
    /// Standing 25 s at a closed outer hatch that will not open for him (a broken motor, a circuit holding it, no access): the
    /// hatch is given up for three minutes — the bots' pathfinding takes another exit — and his path is worked out anew.
    /// </summary>
    private static void Stuck(Submarine sub, List<Door> outerDoors, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        foreach (var (door, until) in stuckMarked.ToList())
            if (now > until || door.Item.Removed) { stuckMarked.Remove(door); if (!door.Item.Removed) door.Item.OrderedToBeIgnored = false; }
        foreach (var c in SubCache.GetOurBots())
        {
            if (c.IsIncapacitated || c.Submarine != sub) continue;
            var door = outerDoors.Where(d => d.IsClosed && !stuckMarked.ContainsKey(d) && !marked.Contains(d)
                    && Vector2.Distance(d.Item.WorldPosition, c.WorldPosition) < AtDoor)
                .OrderBy(d => Vector2.DistanceSquared(d.Item.WorldPosition, c.WorldPosition)).FirstOrDefault();
            // Only one whose way leads through that very door: a man at work in the airlock is not waiting for it to open, and a good
            // airlock was struck off for three minutes on his account (Аркадий Козлов, 26 Dec, 18:32). A trip through an exit keeps its own time.
            if (door is null || c.AIController is not HumanAIController ai || ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle
                || ai.ObjectiveManager.CurrentObjective.GetSubObjectivesRecursive(true).Any(o => o is PassExitObjective)
                || ai.PathSteering?.CurrentPath?.Nodes.Any(n => n.ConnectedDoor == door) != true)
            {
                waiting.Remove(c.ID);
                continue;
            }
            if (!waiting.TryGetValue(c.ID, out var w) || w.Door != door || Vector2.Distance(w.At, c.WorldPosition) > 120)
            {
                waiting[c.ID] = (door, now, c.WorldPosition);
                continue;
            }
            if (now - w.Since < StuckSeconds) continue;
            waiting.Remove(c.ID);
            // Another way out that is a real airlock — never a hatch straight into the sea from a dry room (the morgue's floor).
            bool Airlock(Door d) => d.LinkedGap.linkedTo.OfType<Hull>().Any(h => (h.RoomName ?? "").ToLowerInvariant() is var n
                && (n.Contains("шлюз") || n.Contains("airlock")));
            var others = outerDoors.Where(d => d != door && !d.Item.OrderedToBeIgnored && !marked.Contains(d) && !stuckMarked.ContainsKey(d) && !Brig.IsDisposal(d)).ToList();
            if (!(outerDoors.Any(Airlock) ? others.Any(Airlock) : others.Count > 0)) continue;
            door.Item.OrderedToBeIgnored = true;
            stuckMarked[door] = now + GiveUpSeconds;
            (ai.SteeringManager as IndoorsSteeringManager)?.ResetPath();
            c.Speak("Люк не открывается — иду через другой шлюз.", identifier: $"ntcslogistics.hatchstuck.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"люк {door.Item.Name}: {c.Name} простоял у него 25 с — на 3 минуты боты выходят через другие шлюзы", Color.LightBlue);
        }
    }

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        var outerDoors = SubCache.GetOuterDoors(sub);   // shared cache (tester's fix)
        Stuck(sub, outerDoors, print);

        foreach (var port in DockingPort.List.Where(p => p.Item.Submarine == sub && p.Door is not null))
        {
            var door = port.Door!;
            var forcedShut = !port.Docked && door.IsClosed && !door.HasIntegratedButtons
                && door.Item.GetConnectedComponents<DockingPort>(recursive: true).Contains(port);
            if (forcedShut && !marked.Contains(door))
            {
                var otherExit = outerDoors.Any(d => d != door && !d.Item.OrderedToBeIgnored && !marked.Contains(d));
                if (!otherExit || door.Item.OrderedToBeIgnored) continue;
                door.Item.OrderedToBeIgnored = true;
                marked.Add(door);
                print($"люк {door.Item.Name} (у стыковочного узла) держит закрытым схема стыковки — боты выходят через другой шлюз, пока не пристыкуемся", Color.LightBlue);
            }
            else if (!forcedShut && marked.Remove(door))
            {
                door.Item.OrderedToBeIgnored = false;
            }
        }
    }

    /// <summary>Marked by us now.</summary>
    internal static bool Holds(Door d) => marked.Contains(d) || stuckMarked.ContainsKey(d);

    /// <summary>Removes our marks (round end), so they never end up saved with the sub.</summary>
    internal static void Reset()
    {
        foreach (var door in marked.Concat(stuckMarked.Keys)) if (!door.Item.Removed) door.Item.OrderedToBeIgnored = false;
        marked.Clear();
        stuckMarked.Clear();
        waiting.Clear();
    }
}
