using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Reads from the game what the choice and execution of surgery need (surgery design §7.2 and §7.4).</summary>
internal static class SurgeryReader
{
    /// <summary>Player medic able to operate: alive, conscious and with no immediate or urgent finding (§7.2).</summary>
    internal static bool AblePlayerMedic(Character reference, RoundCoordinator round, double now) =>
        Character.CharacterList.Any(c => c.IsPlayer && c.TeamID == reference.TeamID && !c.IsDead && DutyReader.IsMedicByJob(c)
            && !round.RecentlyIncapacitated(c, now) && round.AssessmentOf(c.ID)?.Category is not (TriageCategory.Immediate or TriageCategory.Urgent));

    /// <summary>Who may operate (§7.2), compared with the bots of the same team. Nobody operates on themselves.</summary>
    internal static bool SurgeonAllowed(Character surgeon, Character patient, RoundCoordinator round, double now)
    {
        if (surgeon == patient) return false;
        var crew = Character.CharacterList.Where(c => !c.IsPlayer && c.IsHuman && c.TeamID == surgeon.TeamID && c.AIController is HumanAIController)
            .Select(c => Candidate(c, round, now)).ToList();
        // NTCS Bot Logistics: a player medic aboard no longer keeps the bot from operating (it left surgery undone whenever the player was
        // busy elsewhere). A player treating this patient still pauses or takes over the surgery (SurgeryHold).
        return SurgeonPolicy.CanOperate(Candidate(surgeon, round, now), crew, ablePlayerMedic: false);
    }

    /// <summary>Surgery kit, anesthetics and consumables within the surgeon's reach (hand, inventory and the submarine's world).</summary>
    internal static IReadOnlyList<ItemOption> Items(StepContext ctx) =>
        ItemFinder.Options(ctx.Medic, ctx.Round.SurgeryItemIds, ctx.Round, ctx.Session.Key, ctx.Now);

    internal static SurgeryContext Context(StepContext ctx, Assessment assessment, IReadOnlyList<ItemOption> items, ISurgeryProfile profile)
    {
        var patient = assessment.Snapshot;
        bool Has(string id) => items.Any(o => o.ItemId == id && o.Ready);
        return new SurgeryContext(
            SurgeonAllowed: SurgeonAllowed(ctx.Medic, ctx.Patient, ctx.Round, ctx.Now),
            PortAvailable: Runtime.Surgery?.Available == true,
            // NTCS Bot Logistics: NT's surgery kit, or the basic tools themselves (a scalpel, a hemostat and retractors loose in a cabinet
            // or in a surgical toolbox). Before, only the kit counted, and a cabinet full of loose tools meant "no surgical kit".
            HasKit: Has(profile.KitItemId) || LooseTools.All(Has),
            HasItem: Has,
            Unconscious: Runtime.Profile?.Unconscious(patient) ?? !patient.Vitals.Conscious,
            AnesthesiaSafe: profile.AnesthesiaSafe(patient),
            PropofolAvailable: Has(profile.AnestheticItemId),
            AnalgesiaPossible: profile.CanOperateOn(patient) || Has(profile.AnalgesicItemId),
            PatientIsPlayer: ctx.Patient.IsPlayer,
            RecentlyFailed: id => ctx.Round.Failures.Has(FailureMemory.FailedProcedure(ctx.Patient.ID, id), ctx.Now),
            MayClose: DutyReader.Mandate(ctx.Medic, ctx.Manager) == Mandate.Full,
            AnesthesiaRising: profile.AnesthesiaRising(patient));
    }

    /// <summary>The kit's tools every operation opens with.</summary>
    private static readonly string[] LooseTools = ["advscalpel", "advhemostat", "advretractors"];

    /// <summary>Surgical stages present (strength &gt; 0), at any site.</summary>
    internal static HashSet<(string Id, BodySite Site)> Stages(PatientSnapshot patient, IReadOnlyList<string> stageIds) =>
        patient.Readings.Where(r => r.Strength > 0 && stageIds.Contains(r.Id)).Select(r => (r.Id, r.Site)).ToHashSet();

    /// <summary>A player has the patient selected (treating, looking at or dragging).</summary>
    internal static bool PlayerSelecting(Character patient) => Character.CharacterList.Any(c => c.IsPlayer && c.SelectedCharacter == patient);

    private static SurgeonCandidate Candidate(Character c, RoundCoordinator round, double now) =>
        new(c.ID, DutyReader.IsMedicByJob(c), DutyReader.MedicalSkillOf(c), Available: !c.IsDead && !round.RecentlyIncapacitated(c, now));
}
