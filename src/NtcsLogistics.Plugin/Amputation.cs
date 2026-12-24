using Barotrauma;
using HarmonyLib;

namespace NtcsLogistics;

/// <summary>
/// The game's own amputation (without Neurotrauma): a bone saw applied to a limb in the health window. The game deals it as wounds
/// ("so the AI counts the treatment as an attack", says its file), so our security arrested the surgeon for beating the patient.
/// While a crewmate saws a crewmate that way it is treatment: no blow (<see cref="Ustav.Hurt"/>), no entry in the game's list of
/// attackers (<see cref="Ledger"/> reads it), and the game's bots do not fight back. The wound itself stays as in the game.
/// A swing with the saw in hand is still a blow, and an outpost's people sawed up are still the game's crime.
/// </summary>
internal static class Amputation
{
    private static Harmony? harmony;
    private static Character? surgeon, patient;
    internal static string Status = "не проверялась";

    /// <summary>He is sawing a crewmate right now (this very call of the game).</summary>
    internal static bool By(Character attacker) => surgeon is not null && attacker == surgeon;

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.amputation");
            var treat = AccessTools.Method(typeof(Item), nameof(Item.ApplyTreatment));
            var add = AccessTools.Method(typeof(Character), nameof(Character.AddAttacker));
            var react = AccessTools.Method(typeof(HumanAIController), nameof(HumanAIController.OnAttacked));
            if (treat is null || add is null || react is null) { Status = "методы игры не найдены — ампутация как в игре"; return; }
            harmony.Patch(treat, prefix: new HarmonyMethod(typeof(Amputation), nameof(Begin)), finalizer: new HarmonyMethod(typeof(Amputation), nameof(End)));
            harmony.Patch(add, prefix: new HarmonyMethod(typeof(Amputation), nameof(NoAttacker)));
            harmony.Patch(react, prefix: new HarmonyMethod(typeof(Amputation), nameof(NoReaction)));
            Status = "ампутация — лечение";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        surgeon = patient = null;
    }

    private static void Begin(Item __instance, Character user, Character character)
    {
        surgeon = patient = null;
        if (!__instance.Prefab.RequireAmputableLimb || user is null || character is null || user == character) return;
        if (!user.IsHuman || !character.IsHuman || !user.IsOurCrew() || !character.IsOurCrew()) return;
        surgeon = user;
        patient = character;
    }

    /// <summary>A finalizer: also when the treatment threw.</summary>
    private static void End() => surgeon = patient = null;

    private static bool NoAttacker(Character __instance, Character character) => surgeon is null || __instance != patient || character != surgeon;

    private static bool NoReaction(HumanAIController __instance, Character attacker) => surgeon is null || __instance.Character != patient || attacker != surgeon;
}
