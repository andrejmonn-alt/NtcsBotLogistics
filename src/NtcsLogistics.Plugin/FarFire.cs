using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The last word before a bot's shot. A torpedo or a swarm rocket leaves only at a creature <see cref="Guard.FarFrom"/> or more from the
/// hull (the game's gunner also fires at an ice spire by the side, or turns to whatever has swum closest), and never with one of ours
/// swimming beside the target. A gun loaded with a hand weapon (the syringe gun in the Legat's surgery) is no gun for bots at all.
/// Players shoot as they please; depth charges have rules of their own (<see cref="DepthCharges"/>).
/// </summary>
internal static class FarFire
{
    private static Harmony? harmony;
    private static AccessTools.FieldRef<Turret, ISpatialEntity>? targetOf;
    private static readonly Dictionary<ushort, double> told = new();
    internal static string Status = "не проверялась";

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.farfire");
            targetOf = AccessTools.FieldRefAccess<Turret, ISpatialEntity>("currentTarget");
            var launch = AccessTools.Method(typeof(Turret), "TryLaunch");
            if (launch is null) { Status = "метод игры не найден — только закрытие орудий"; return; }
            harmony.Patch(launch, prefix: new HarmonyMethod(typeof(FarFire), nameof(BeforeLaunch)));
            Status = "торпеды и ракеты — только вдали от корпуса";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        told.Clear();
    }

    /// <summary>Torpedo tubes and rocket launchers (not depth charges).</summary>
    internal static bool Far(Item turret) => Guard.Explosive(turret) && !turret.Prefab.Identifier.Value.Contains("depthcharge");

    /// <summary>A hand weapon lies in the gun's loader: a thing of the players' own, not for bots.</summary>
    internal static bool HandWeaponIn(ItemContainer loader) => loader.Inventory.AllItems.Any(i => i.GetComponent<RangedWeapon>() is not null);

    private static bool BeforeLaunch(Turret __instance, Character character, ref bool __result)
    {
        if (character is not { IsBot: true } || !character.IsOurCrew()) return true;
        var gun = __instance.Item;
        string? why = null;
        if (gun.linkedTo.OfType<Item>().Any(l => l.GetComponent<ItemContainer>() is { } c && HandWeaponIn(c))) why = "в заряднике ручное оружие";
        else if (Far(gun) && gun.Submarine is { } sub)
        {
            var target = targetOf?.Invoke(__instance);
            if (targetOf is null) return true;
            if (target is null) why = "цели нет";
            else if (Mechanic.DistanceToHull(sub, target.WorldPosition) is var d && d < Guard.FarFrom) why = $"цель в {(int)(d / 100)} м от корпуса";
            else if (Character.CharacterList.Any(c => !c.IsDead && c.Submarine is null && c.IsHuman && c.IsOurCrew() && Vector2.Distance(c.WorldPosition, target.WorldPosition) < 2500))
                why = "у цели свои";
        }
        if (why is null) return true;
        if (!told.TryGetValue(gun.ID, out var at) || Timing.TotalTime - at is > 30 or < 0)
        {
            told[gun.ID] = Timing.TotalTime;
            Rkkf.Log($"СБ: {character.Name} не стреляет из «{gun.Name}» — {why}", null);
        }
        __result = false;
        return false;
    }
}
