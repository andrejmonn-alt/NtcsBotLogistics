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
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        var now = Timing.TotalTime;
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
            if (w.Stage == 0 && stuck > 6)
            {
                ai.PathSteering?.ResetPath();
                ai.SteeringManager.Reset();
                watch[c.ID] = (w.Pos, w.Since, 1);
            }
            else if (w.Stage == 1 && stuck > 12)
            {
                // Holding someone: let him go first, or both hang.
                if (c.SelectedCharacter is not null) c.DeselectCharacter();
                c.AnimController.StopClimbing();
                ai.PathSteering?.ResetPath();
                watch[c.ID] = (c.WorldPosition, now, 0);
                if (!reported.TryGetValue(c.ID, out var at) || now - at > 60)
                {
                    reported[c.ID] = now;
                    print($"трап: {c.Name} завис на трапе ({c.CurrentHull?.DisplayName.Value ?? "?"}) 12 с — отпустил трап, ищет путь заново ({ai.ObjectiveManager.CurrentObjective?.DebugTag})", Color.Orange);
                }
            }
        }
    }
}
