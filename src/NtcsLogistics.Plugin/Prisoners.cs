using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The mission «Перевозка пленных»: the prisoners we carry sit in the guardhouse (the Legat's «Концлагерь», the morgue) till the end of the
/// trip. On 25 Dec (19:50) they sat about the sub with nobody by them, slipped their handcuffs, took a stun baton and a shotgun and beat the
/// crew; two were killed, and with them the mission was lost.
/// <list type="bullet">
/// <item>From the start officers take each of them there, in handcuffs, two at a time (in an alarm only the guard), and shut the hatch.</item>
/// <item>One who has slipped his cuffs and turned on the crew is not killed by our bots: put to sleep, cuffed, back to the guardhouse. He
/// is no convict either — no arrest record, no medical inventory: he must arrive alive.</item>
/// <item>Behind the shut hatch he does not work at his cuffs. The hatch is opened for a while when the air in there runs low.</item>
/// <item>One badly hurt goes to the medics first. A flooded or burning guardhouse takes nobody.</item>
/// </list>
/// On a sub without a guardhouse they are only cuffed again where they stand.
/// </summary>
internal static class Prisoners
{
    private static Harmony? harmony;
    private static float timer;
    private static bool announced;
    private static readonly Dictionary<ushort, double> tried = new();
    private static readonly HashSet<ushort> arrived = new();
    internal static string Status = "не проверялась";

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.prisoners");
            var valid = AccessTools.Method(typeof(AIObjectiveFightIntruders), "IsValidTarget", [typeof(Character), typeof(Character), typeof(bool)]);
            var combat = AccessTools.GetDeclaredMethods(typeof(HumanAIController)).FirstOrDefault(m => m.Name == "AddCombatObjective");
            if (valid is not null) harmony.Patch(valid, prefix: new HarmonyMethod(typeof(Prisoners), nameof(NoIntruder)));
            if (combat is not null) harmony.Patch(combat, prefix: new HarmonyMethod(typeof(Prisoners), nameof(NoKilling)));
            Status = valid is null || combat is null ? "часть методов игры не найдена" : "пленных берут живыми";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
    }

    internal static void Reset()
    {
        timer = 0;
        announced = false;
        tried.Clear();
        arrived.Clear();
    }

    /// <summary>A prisoner of the escort mission (the game marks those it gives us to bring).</summary>
    internal static bool Is(Character? c) => c is { IsHuman: true, IsEscorted: true } && c.HasJob("prisoner") && !c.IsOurCrew();

    /// <summary>In cuffs, asleep or senseless: harmless, and a patient like any of ours.</summary>
    internal static bool Tame(Character c) => Is(c) && (c.IsHandcuffed || c.IsIncapacitated || Sleep.IsAsleep(c));

    private static bool NoIntruder(Character target, Character character, ref bool __result)
    {
        if (!character.IsBot || !character.IsOurCrew() || !Is(target)) return true;
        __result = false;
        return false;
    }

    private static bool NoKilling(HumanAIController __instance, ref AIObjectiveCombat.CombatMode mode, Character target)
    {
        if (__instance.Character is not { IsBot: true } me || !me.IsOurCrew() || !Is(target)) return true;
        if (me.HasJob("securityofficer")) return false;   // an officer arrests him (below)
        mode = AIObjectiveCombat.CombatMode.Retreat;
        return true;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (Submarine.MainSub is not { } sub || Level.IsLoadedOutpost) return;
        var all = Character.CharacterList.Where(c => Is(c) && !c.IsDead && !c.Removed && c.Submarine == sub).ToList();
        if (all.Count == 0) return;
        var room = Brig.Room();
        var fit = room is not null && room.WaterPercentage < 30 && room.FireSources.Count == 0;
        var officers = Security.Bots();
        if (!announced && officers.Count > 0)
        {
            announced = true;
            print($"пленные: на борту {all.Count} — {string.Join(", ", all.Select(c => c.Name))}; {(room is null ? "гауптвахты на лодке нет" : $"сажаем в «{room.DisplayName}»")}", Color.LightBlue);
            if (room is not null)
                officers[0].Report($"На борту пленные, {all.Count}. Всех — на гауптвахту, под замок. Довезти живыми.", Channel.Guard, identifier: "ntcslogistics.prisoners".ToIdentifier(), minDurationBetweenSimilar: 120);
        }
        var now = Timing.TotalTime;
        var fight = Readiness.Current >= Readiness.Grade.Повышенная;
        foreach (var p in all.OrderBy(c => c.IsHandcuffed ? 1 : 0))
        {
            var inside = room is not null && p.CurrentHull == room;
            if (inside && p.IsHandcuffed)
            {
                // The hatch is shut and the cuffs are checked: he does not get out of them in here.
                if (p.AIController is HumanAIController jailed) jailed.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveEscapeHandcuffs);
                if (arrived.Add(p.ID)) print($"пленные: {p.Name} на гауптвахте ({all.Count(c => c.CurrentHull == room)} из {all.Count})", Color.LightGreen);
                continue;
            }
            if (Sobering.BeingArrested(p)) continue;
            var loose = !p.IsHandcuffed;
            // Badly hurt or senseless: the medics first; only the cuffs are seen to.
            if (!loose && (p.IsIncapacitated && !Sleep.IsAsleep(p) || p.SelectedBy is not null || !fit)) continue;
            if (loose && arrived.Remove(p.ID)) print($"пленные: {p.Name} снял наручники", Color.OrangeRed);
            if (tried.TryGetValue(p.ID, out var at) && now - at < (loose ? 8 : 40)) continue;
            if (officers.Count(b => On(b)) >= (loose ? 3 : 2)) continue;
            var officer = officers.Where(b => b.Submarine == sub && b.HasBothHands && !b.LockHands && !On(b) && (loose || !Engaged(b))
                    && (loose || SecurityTeam.Guards(b, fight)))
                .OrderBy(b => loose ? 0 : SecurityTeam.GuardRank(b)).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, p.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) continue;
            tried[p.ID] = now;
            // A gunner's order would hold him at the periscope (70); the arrest is above it (75).
            ai.ObjectiveManager.AddObjective(new DrunkArrestObjective(officer, ai.ObjectiveManager, p, print,
                loose ? "пленный снял наручники" : "пленный, на гауптвахту", sedate: false, counts: false));
            print($"пленные: {officer.Name} {(loose ? "ловит" : "ведёт на гауптвахту")} {p.Name}", loose ? Color.Orange : Color.LightBlue);
        }
    }

    private static bool On(Character officer) => officer.AIController is HumanAIController a
        && a.ObjectiveManager.Objectives.Any(o => o is DrunkArrestObjective { Abandon: false, IsCompleted: false });

    private static bool Engaged(Character officer) => officer.AIController is HumanAIController a
        && a.ObjectiveManager.Objectives.Any(o => o is CasualtyObjective or ConfiscateObjective or EscortObjective or RescueObjective or DisarmObjective or SweepObjective or ReloadObjective or AIObjectiveCombat);
}
