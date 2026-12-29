using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Which places outside our guns hold: loaded, powered, the place in the gun's arc and reach, no rock and none of our own hull on the way,
/// and somebody of the guard to shoot. The miners work under the guns with monsters about; where no gun reaches, they do not.
/// </summary>
internal static class Cover
{
    /// <summary>A gun that may work beside our own divers: no torpedoes, no rockets.</summary>
    internal static List<Turret> Guns(Submarine sub) => SubCache.GetTurrets(sub)
        .Where(t => Navigator.Gun(t.Item) && !Guard.Explosive(t.Item) && Navigator.Ready(t.Turret)).Select(t => t.Turret).ToList();

    private static bool Manned() => Security.Bots().Any(Life.Able)
        || Character.CharacterList.Any(c => !c.IsBot && !c.IsDead && c.IsOurCrew() && c.HasJob("securityofficer"));

    internal static float Reach(Turret t) => Math.Min(Math.Max(t.AIRange, 3000), 8000);

    internal static bool Covers(Submarine sub, Vector2 at) => Manned() && Guns(sub).Any(g => Hits(sub, g, at, Vector2.Zero));

    /// <summary>Would the gun hit this place with the sub moved by <paramref name="shift"/>?</summary>
    internal static bool Hits(Submarine sub, Turret gun, Vector2 at, Vector2 shift)
    {
        var from = gun.Item.WorldPosition;
        var to = at - shift;   // the same as moving the sub: the arc turns with nothing
        var way = to - from;
        var length = way.Length();
        if (length > Reach(gun) || length < 1 || !gun.IsWithinAimingRadius(to)) return false;
        way /= length;
        // Through our own rooms (the gun itself may be set into one).
        var outside = false;
        for (var d = 60f; d < length; d += 80)
        {
            var p = from + way * d;
            var within = false;
            foreach (var h in SubCache.GetHulls(sub))
            {
                var r = h.WorldRect;   // Y is the top edge
                if (p.X > r.X && p.X < r.Right && p.Y < r.Y && p.Y > r.Y - r.Height) { within = true; break; }
            }
            if (!within) outside = true;
            else if (outside || d > 800) return false;
        }
        return Open(from + shift, at, 300);
    }

    /// <summary>No rock between the two places, but for the last <paramref name="spare"/> before the second (ore grows on the rock).</summary>
    internal static bool Open(Vector2 from, Vector2 to, float spare) =>
        Submarine.PickBody(ConvertUnits.ToSimUnits(from), ConvertUnits.ToSimUnits(to), collisionCategory: Physics.CollisionLevel) is null
        || Vector2.Distance(ConvertUnits.ToDisplayUnits(Submarine.LastPickedPosition), to) < spare;

    /// <summary>One the guns do not stop in time: of the abyss, or as tough.</summary>
    internal static bool Giant(Character c) => AbyssWatch.Is(c) || c.MaxVitality >= 1500;
}

/// <summary>Things nobody could get at: left alone for two and a half minutes (the sub may stand better by then), after the third time for the round.</summary>
internal sealed class Beyond
{
    private readonly Dictionary<Entity, (double At, int Times)> tried = new();
    internal bool Contains(Entity e) => tried.TryGetValue(e, out var t) && (t.Times >= 3 || Timing.TotalTime - t.At is >= 0 and < 150);
    internal void Add(Entity e) => tried[e] = (Timing.TotalTime, tried.GetValueOrDefault(e).Times + 1);
    internal void Clear() => tried.Clear();
}
