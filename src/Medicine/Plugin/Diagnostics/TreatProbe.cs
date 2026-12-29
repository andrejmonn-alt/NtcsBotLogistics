using System.Globalization;
using Barotrauma;
using HarmonyLib;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// NTCS Bot Logistics: every item a medic applies is measured on the spot — how many times the game's treatment ran for that one use, and
/// what it changed on the patient. Another mod that treats once more over a bot's treatment («NT Casualties») has to call the game's
/// treatment again from inside it, so two runs of one use mean a double dose. One line per use in the medic log.
/// </summary>
internal static class TreatProbe
{
    private static Harmony? harmony;
    private static Item? watched;
    private static int runs;

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.treatprobe");
            if (AccessTools.Method(typeof(Item), nameof(Item.ApplyTreatment)) is { } treat)
                harmony.Patch(treat, prefix: new HarmonyMethod(typeof(TreatProbe), nameof(Count)) { priority = Priority.First });
            else harmony = null;
        }
        catch { harmony = null; }   // no count then; the measurements stay
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        watched = null;
    }

    private static void Count(Item __instance) { if (__instance == watched) runs++; }

    /// <summary>Applies the item as the game does, and writes what came of it.</summary>
    internal static void Apply(Item item, Character medic, Character patient, Limb? limb, RoundCoordinator round, string what)
    {
        var before = PatientReader.Read(patient, RoundCoordinator.Now);
        var name = item.Prefab.Identifier.Value;
        watched = item;
        runs = 0;
        NtcsLogistics.Awards.Treated(medic, patient);
        try { item.ApplyTreatment(medic, patient, limb); }
        finally { watched = null; }
        var after = PatientReader.Read(patient, RoundCoordinator.Now);
        var changes = before.Readings.Concat(after.Readings).Select(r => (r.Id, r.Site)).Distinct()
            .Select(k => (k.Id, k.Site, Was: before.Get(k.Id, k.Site), Now: after.Get(k.Id, k.Site)))
            .Where(c => Math.Abs(c.Was - c.Now) >= 0.1f)
            .OrderByDescending(c => Math.Abs(c.Was - c.Now)).Take(8)
            .Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Id}@{c.Site} {c.Was:0.#}→{c.Now:0.#}")).ToList();
        var count = harmony is null ? "не посчитано" : runs > 1 ? $"{runs} РАЗА — ДВОЙНОЕ ЛЕЧЕНИЕ" : $"{runs} раз";
        round.Trace.Add(medic.ID, patient.ID, $"замер: {what} ({name}) сработало {count}; {(changes.Count > 0 ? string.Join(", ", changes) : "сразу ничего не изменилось")}");
    }
}
