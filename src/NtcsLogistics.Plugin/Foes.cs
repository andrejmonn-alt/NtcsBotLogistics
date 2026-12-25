using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// Outsiders aboard (passengers, rescued men) who fight our crew without having changed sides in the game's books. Three of them beat and
/// shot our people on 25 Dec (19:50): the medics gave one five doses while our own lay bleeding, and the captain who shot him «killed an
/// innocent man». A foe: a man not of our crew who has wounded one of ours, or whom one of ours is fighting. He is no patient of our medics
/// until two minutes after the last of it.
/// </summary>
internal static class Foes
{
    private const double Memory = 120;
    private static readonly Dictionary<ushort, double> seen = new();
    private static double next;

    internal static void Reset()
    {
        seen.Clear();
        next = 0;
    }

    internal static bool Is(Character c)
    {
        Look();
        return seen.TryGetValue(c.ID, out var at) && Timing.TotalTime - at < Memory;
    }

    /// <summary>He was one at any time this round.</summary>
    internal static bool Was(Character c)
    {
        Look();
        return seen.ContainsKey(c.ID);
    }

    private static void Look()
    {
        var now = Timing.TotalTime;
        if (now < next && next - now <= 1) return;
        next = now + 1;
        foreach (var o in Character.CharacterList)
        {
            if (!o.IsHuman || o.Removed || o.IsDead || o.IsOurCrew()) continue;
            foreach (var c in Character.CharacterList)
            {
                if (!c.IsOurCrew() || c.Removed) continue;
                // Unconscious he fights nobody: only what he did a moment ago counts, not that somebody still has him for a target.
                if (c.GetDamageDoneByAttacker(o) > 5 || !o.IsIncapacitated && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: AIObjectiveCombat fight } && fight.Enemy == o)
                {
                    seen[o.ID] = now;
                    break;
                }
            }
        }
    }
}
