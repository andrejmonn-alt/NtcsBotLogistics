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
