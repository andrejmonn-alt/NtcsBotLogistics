using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// Whether a bot's ID card lets him through to a room. The Legat's arsenal door on the way to the morgue and the navigation
/// hatch open only for security, the captain and the medics: a mechanic sent with a body to the morgue walked to the door,
/// stood, and the body stayed in the corridor.
/// </summary>
internal static class Access
{
    /// <summary>
    /// From his room to that one through gaps, every closed door on the way one he may open (or broken). Only rooms joined by
    /// gaps count: an opening without a gap (a platform between two rooms) is not seen, and then the answer is «no».
    /// </summary>
    internal static bool CanReach(Character c, Hull? to)
    {
        if (to is null || c.CurrentHull is not { } from || from == to) return true;
        var seen = new HashSet<Hull> { from };
        var queue = new Queue<Hull>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var hull = queue.Dequeue();
            foreach (var gap in hull.ConnectedGaps)
            {
                if (gap.ConnectedDoor is { } door && !door.IsBroken)
                {
                    bool may;
                    try { may = door.HasAccess(c); }
                    catch { may = true; }
                    if (!may) continue;
                }
                foreach (var next in gap.linkedTo.OfType<Hull>())
                {
                    if (next == to) return true;
                    if (seen.Add(next)) queue.Enqueue(next);
                }
            }
        }
        return false;
    }
}
