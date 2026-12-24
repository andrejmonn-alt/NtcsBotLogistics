using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Depth charges. The tubes point straight down and fire on a signal (a button on the bridge); bots never pressed it. Now, under an
/// alert («Повышенная» or «Полная»), or at any time with an abyss creature within 150 m, a creature passing below a tube is bombed:
///  · it must be under the tube (within 6 m to the side) and 4–60 m down, and more than 9 m from our hull — the charge bursts on
///    impact with 7 m of blast, so it is not dropped onto a creature at the hull;
///  · none of our people outside within 25 m of the target;
///  · nuclear charges are never dropped by bots (the 15 m blast and the EMP reach the sub), and a tube loaded with a decoy fires only
///    for an abyss creature: a decoy is not wasted on a crawler;
///  · a decoy, if loaded, goes first when an abyss creature comes within 150 m, wherever it is — it lures it away from the hull.
/// One drop every 5 s across the sub; the hydrophone watch (or the navigator) calls it on the radio.
/// </summary>
internal static class DepthCharges
{
    private static float timer;
    private static double lastDrop = double.MinValue, lastDecoy = double.MinValue;
    private static MethodInfo? tryLaunch;
    private static bool looked;

    private static readonly string[] AbyssSpecies = ["charybdis", "endworm", "latcher"];
    private static bool Abyss(Character c) => AbyssSpecies.Any(s => c.SpeciesName.Value.Contains(s, StringComparison.OrdinalIgnoreCase));

    internal static void Reset()
    {
        timer = 0;
        lastDrop = lastDecoy = double.MinValue;
    }

    private static bool Launch(Turret tube, Character? by)
    {
        if (!looked)
        {
            looked = true;
            tryLaunch = typeof(Turret).GetMethod("TryLaunch", BindingFlags.Instance | BindingFlags.NonPublic);
        }
        if (tryLaunch is null) return false;
        try { return tryLaunch.Invoke(tube, [(float)Timing.Step, by, false]) is true; }
        catch { return false; }
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (Submarine.MainSub is not { } sub || Level.Loaded is null || Level.IsLoadedOutpost || Outpost.Docked()) return;
        var now = Timing.TotalTime;
        if (now - lastDrop < 5) return;

        var tubes = SubCache.GetTurrets(sub).Where(t => !t.Item.Removed && t.Item.HasTag("depthchargelauncher".ToIdentifier()) && t.Item.Condition > 0)
            .Select(t => (t.Item, t.Turret, Next: Next(t.Turret))).Where(t => t.Next is not null).ToList();
        if (tubes.Count == 0) return;
        var hostiles = SubCache.GetHostiles().Where(c => !c.IsDead && !c.Removed && c.Submarine is null
            && !c.SpeciesName.Value.Contains("mine", StringComparison.OrdinalIgnoreCase)).ToList();
        if (hostiles.Count == 0) return;
        var abyss = hostiles.Where(c => Abyss(c) && Mechanic.DistanceToHull(sub, c.WorldPosition) < 15000)
            .OrderBy(c => Mechanic.DistanceToHull(sub, c.WorldPosition)).FirstOrDefault();
        var caller = Caller(sub);

        // A decoy for an abyss creature, wherever it is (at most every 30 s).
        if (abyss is not null && now - lastDecoy > 30 && tubes.FirstOrDefault(t => Decoy(t.Next!)) is { Item: not null } decoyTube
            && Launch(decoyTube.Turret, caller))
        {
            lastDrop = lastDecoy = now;
            Say(caller, sub, $"Сброс ложной цели! {Ustav.ContactName(abyss)} на {Hydrophone.Hour(abyss.WorldPosition - sub.WorldPosition)} ч., {(int)(Mechanic.DistanceToHull(sub, abyss.WorldPosition) / 100)} м — уводим от корпуса.", print);
            return;
        }

        if (Readiness.Current < Readiness.Grade.Повышенная && abyss is null) return;
        var divers = Character.CharacterList.Where(c => !c.IsDead && c.IsOurCrew() && c.Submarine is null).ToList();
        foreach (var (item, turret, next) in tubes)
        {
            if (Decoy(next!)) continue;
            var target = hostiles
                .Where(c => Math.Abs(c.WorldPosition.X - item.WorldPosition.X) < 600 + Size(c)
                    && item.WorldPosition.Y - c.WorldPosition.Y is > 400 and < 6000
                    && Mechanic.DistanceToHull(sub, c.WorldPosition) > 900
                    && !divers.Any(d => Vector2.Distance(d.WorldPosition, c.WorldPosition) < 2500))
                .OrderBy(c => Abyss(c) ? 0 : 1).ThenBy(c => item.WorldPosition.Y - c.WorldPosition.Y).FirstOrDefault();
            if (target is null || !Launch(turret, caller)) continue;
            lastDrop = now;
            var depth = (int)((item.WorldPosition.Y - target.WorldPosition.Y) / 100);
            Say(caller, sub, $"Сброс глубинной бомбы! {Ustav.ContactName(target)} под нами, {depth} м.", print);
            return;
        }
    }

    /// <summary>The next charge in the tube's loader, if bots may drop it (no nuclear ones).</summary>
    private static Projectile? Next(Turret t)
    {
        try
        {
            var p = t.GetLoadedProjectiles().FirstOrDefault();
            if (p is null || p.Item.HasTag("nuclearexplosive".ToIdentifier()) || Blasts.Nuclear(p.Item.Prefab)) return null;
            if (p.Item.HasTag("boardingammo".ToIdentifier())) return null;
            return p;
        }
        catch { return null; }
    }

    private static bool Decoy(Projectile p) => p.Item.HasTag("decoy".ToIdentifier());

    private static float Size(Character c) => c.AnimController?.MainLimb?.body is { } b ? Math.Max(b.Width, b.Height) * 50 : 200;

    /// <summary>Who calls the drop: the hydrophone watch at the sonar, else the navigator, else the captain.</summary>
    private static Character? Caller(Submarine sub) => Hydrophone.Listener(sub) ?? Navigator.Bot();

    private static void Say(Character? who, Submarine sub, string line, Action<string, Color?> print)
    {
        if (who is not null)
            Ustav.Report(who, line, Channel.Emergency, identifier: "ntcslogistics.depthcharge".ToIdentifier(), minDurationBetweenSimilar: 4);
        print($"глубинные бомбы: {(who is null ? "" : who.Name + ": ")}{line}", Color.Orange);
    }
}
