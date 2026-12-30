using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Torpedoes and swarm rockets in bots' hands. The game's gunner turns to whatever is closest (also an ice spire by the side); here he is
/// given the nearest target far enough from the hull (a torpedo 30 m, a swarm rocket 5 m) that his gun can turn to, and the last word before the shot:
/// not nearer, no creature by the muzzle for the rocket to burst on, none of ours swimming beside the target. A gun loaded with a hand weapon (the syringe gun in the Legat's surgery) is no gun for bots at all.
/// Players shoot as they please; depth charges have rules of their own (<see cref="DepthCharges"/>).
/// </summary>
internal static class FarFire
{
    private static Harmony? harmony;
    private static AccessTools.FieldRef<Turret, ISpatialEntity>? targetOf;
    private static AccessTools.FieldRef<Turret, float>? searchTimer, reload;
    private static readonly Dictionary<ushort, double> told = new();
    private static readonly Dictionary<ushort, (Character? Target, double At)> chosen = new();
    internal static string Status = "не проверялась";

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.farfire");
            targetOf = AccessTools.FieldRefAccess<Turret, ISpatialEntity>("currentTarget");
            var launch = AccessTools.Method(typeof(Turret), "TryLaunch");
            if (launch is null) { Status = "метод игры не найден — только закрытие орудий"; return; }
            searchTimer = AccessTools.FieldRefAccess<Turret, float>("aiFindTargetTimer");
            reload = AccessTools.FieldRefAccess<Turret, float>("reload");
            harmony.Patch(launch, prefix: new HarmonyMethod(typeof(FarFire), nameof(BeforeLaunch)), postfix: new HarmonyMethod(typeof(FarFire), nameof(AfterLaunch)));
            var operate = AccessTools.Method(typeof(Turret), nameof(Turret.CrewAIOperate));
            if (operate is not null) harmony.Patch(operate, prefix: new HarmonyMethod(typeof(FarFire), nameof(BeforeOperate)));
            Status = "торпеды и ракеты — только вдали от корпуса";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        told.Clear();
        chosen.Clear();
        way.Clear();
    }

    /// <summary>Torpedo tubes and rocket launchers (not depth charges).</summary>
    internal static bool Far(Item turret) => Guard.Explosive(turret) && !turret.Prefab.Identifier.Value.Contains("depthcharge");

    /// <summary>A hand weapon lies in the gun's loader: a thing of the players' own, not for bots.</summary>
    internal static bool HandWeaponIn(ItemContainer loader) => loader.Inventory.AllItems.Any(i => i.GetComponent<RangedWeapon>() is not null);

    private static bool Swarm(Item gun) => gun.Prefab.Identifier.Value.Contains("swarm");

    /// <summary>How near the hull it may burst: a swarm rocket (blast 1–3 m) 5 m off, a torpedo <see cref="Guard.FarFrom"/>.</summary>
    internal static float Nearest(Item gun) => Swarm(gun) ? 500 : Guard.FarFrom;

    /// <summary>What such a gun may be fired at: in the water (or a hostile submarine's man), far enough from the hull (<see cref="Nearest"/>), up to 95 m, in the gun's arc, none of ours by it.</summary>
    private static bool Good(Character c, Turret gun, Submarine sub)
    {
        if (c.IsDead || c.Removed || c.Submarine == sub) return false;
        if (c.IsHuman ? c.Submarine is not { Info.Type: SubmarineType.Player or SubmarineType.AIControlled } : c.CurrentHull is not null) return false;
        return Mechanic.DistanceToHull(sub, c.WorldPosition) >= Nearest(gun.Item)
            && Vector2.Distance(c.WorldPosition, gun.Item.WorldPosition) < Guard.FarReach
            && gun.IsWithinAimingRadius(c.WorldPosition) && !OursBy(gun.Item, c.WorldPosition);
    }

    private static bool OursBy(Item gun, Vector2 at) => Character.CharacterList.Any(c => !c.IsDead && c.Submarine is null && c.IsHuman && c.IsOurCrew()
        && Vector2.Distance(c.WorldPosition, at) < (Swarm(gun) ? 1000 : 2500));

    /// <summary>A creature by the muzzle, on the first metres of the way: the rocket would burst on it, by our own hull.</summary>
    private static bool Blocked(Item gun, ISpatialEntity aim)
    {
        var target = aim.WorldPosition;
        var torpedo = !Swarm(gun);
        float run = torpedo ? 2000 : 1000, wide = torpedo ? 800 : 300;
        var dir = target - gun.WorldPosition;
        if (dir.LengthSquared() < 1) return true;
        dir = Vector2.Normalize(dir);
        return SubCache.GetHostiles().Any(c =>
        {
            if (c == aim || c.IsDead || c.Submarine is not null) return false;
            var to = c.WorldPosition - gun.WorldPosition;
            var along = Math.Clamp(Vector2.Dot(to, dir), 0, run);
            return Vector2.Distance(to, dir * along) < wide;
        });
    }

    private static readonly Dictionary<ushort, (double At, bool Bad)> way = new();

    /// <summary>
    /// The shell's way, and three metres past the target, runs through our own rooms: on 27 Dec a gunner fired the coilgun at a Pentalith
    /// that had got inside, tore five holes in our walls herself and hit two of ours. What is aboard is for the guard's small arms.
    /// </summary>
    private static bool IntoOurs(Item gun, Submarine sub, ISpatialEntity aim)
    {
        var target = aim.WorldPosition;
        if (Mechanic.DistanceToHull(sub, target) > 800) return false;
        var now = Timing.TotalTime;
        if (way.TryGetValue(gun.ID, out var w) && now - w.At is >= 0 and < 0.2) return w.Bad;
        var bad = aim is Character { CurrentHull: { } inside } && inside.Submarine == sub;
        var dir = target - gun.WorldPosition;
        var length = dir.Length();
        if (!bad && length > 1)
        {
            dir /= length;
            // The gun may be set into a room's outline: the way counts from where it first comes out (8 m at the most).
            var outside = false;
            for (var at = 60f; at <= length + 300 && !bad; at += 60)
            {
                var p = gun.WorldPosition + dir * at;
                var within = false;
                foreach (var h in SubCache.GetHulls(sub))
                {
                    var r = h.WorldRect;   // Y is the top edge
                    if (p.X > r.X && p.X < r.Right && p.Y < r.Y && p.Y > r.Y - r.Height) { within = true; break; }
                }
                if (!within) outside = true;
                else if (outside || at > 800) bad = true;
            }
        }
        way[gun.ID] = (now, bad);
        return bad;
    }

    /// <summary>The target is ours to choose: the game's own search is put off for as long as he is at this gun.</summary>
    private static void BeforeOperate(Turret __instance, Character character)
    {
        if (targetOf is null || searchTimer is null || character is not { IsBot: true } || !character.IsOurCrew()) return;
        var gun = __instance.Item;
        var nuke = RailNuke.On && RailNuke.Next(__instance);
        if (!Far(gun) && !nuke || gun.Submarine is not { } sub) return;
        bool Good(Character h, Turret g, Submarine s) => nuke ? RailNuke.Target(h, g, s) : FarFire.Good(h, g, s);
        var now = Timing.TotalTime;
        var known = chosen.TryGetValue(gun.ID, out var c) && now - c.At is >= 0 and < 0.5;
        if (!known || c.Target is { } t && (t.IsDead || t.Removed))
        {
            // The one he aims at stays the target while it is good: no swinging from one to another.
            var best = c.Target is { } same && Good(same, __instance, sub) ? same
                : SubCache.GetHostiles().Where(h => Good(h, __instance, sub)).OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, gun.WorldPosition)).FirstOrDefault();
            chosen[gun.ID] = c = (best, now);
        }
        targetOf(__instance) = c.Target!;
        searchTimer(__instance) = 1;
    }

    private static bool BeforeLaunch(Turret __instance, Character character, ref bool __result)
    {
        if (character is not { IsBot: true }) return true;
        // The visitors' gunners too: on 30 Dec one of the Komarik's fired an armour-piercing torpedo point-blank, and in three seconds half his sub was under water.
        if (!character.IsOurCrew() && Rkkf.VisitOf(character) is null) return true;
        var gun = __instance.Item;
        string? why = null;
        if (character.IsOurCrew() && RailNuke.Next(__instance) && gun.Submarine is { } mine)
        {
            if (targetOf?.Invoke(__instance) is not Character beast || !RailNuke.On || !RailNuke.Target(beast, __instance, mine) || IntoOurs(gun, mine, beast))
            {
                Tell(gun, character, "ядерный снаряд — только по твари бездны при плане «Бездна», не ближе 50 м");
                __result = false;
                return false;
            }
            RailNuke.About(character);
            return true;
        }
        if (gun.linkedTo.OfType<Item>().Any(l => l.GetComponent<ItemContainer>() is { } c && HandWeaponIn(c))) why = "в заряднике ручное оружие";
        else if (Far(gun) && gun.Submarine is { } sub && targetOf is not null)
        {
            var target = targetOf(__instance);
            if (target is null) why = "цели нет";
            else if (Mechanic.DistanceToHull(sub, target.WorldPosition) is var d && d < Nearest(gun)) why = $"цель в {(int)(d / 100)} м от корпуса";
            else if (OursBy(gun, target.WorldPosition)) why = "у цели свои";
            else if (Blocked(gun, target)) why = "тварь у самого орудия";
        }
        else if (gun.Submarine is { } home && targetOf?.Invoke(__instance) is { } aim && IntoOurs(gun, home, aim)) why = "снаряд уйдёт в свою лодку";
        if (why is null) return true;
        Tell(gun, character, why);
        __result = false;
        return false;
    }

    /// <summary>Allowed, and still no shot: why, for the log.</summary>
    private static void AfterLaunch(Turret __instance, Character character, bool __result)
    {
        RailNuke.Fired(__result);
        if (__result || character is not { IsBot: true } || !Far(__instance.Item) || !character.IsOurCrew()) return;
        if (GameMain.NetworkMember is { IsClient: true } || reload is not null && reload(__instance) > 0) return;
        var target = targetOf is null ? null : targetOf(__instance);
        if (target is null || __instance.Item.Submarine is not { } sub || Mechanic.DistanceToHull(sub, target.WorldPosition) < Nearest(__instance.Item)) return;
        if (!__instance.HasPowerToShoot()) Tell(__instance.Item, character, "нет заряда в конденсаторе");
        else if (!__instance.GetLoadedProjectiles().Any() && __instance.Item.linkedTo.OfType<Item>().All(l => l.GetComponent<ItemContainer>() is not { } box || box.Inventory.AllItems.All(Ammo.Spent)))
            Tell(__instance.Item, character, "нечем: зарядник пуст");
    }

    private static void Tell(Item gun, Character who, string why)
    {
        if (why == "цели нет") return;   // the usual thing, not news: a line every half a minute
        if (told.TryGetValue(gun.ID, out var at) && Timing.TotalTime - at is >= 0 and <= 30) return;
        told[gun.ID] = Timing.TotalTime;
        Rkkf.Log($"СБ: {who.Name} не стреляет из «{gun.Name}» — {why}", null);
    }
}
