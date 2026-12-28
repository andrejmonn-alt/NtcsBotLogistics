using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// NTCS Bot Logistics: rules of the RKKF medical service (Семинар медицинской службы — Нейротравма) that the original engine lacks.
/// Mannitol: halves the growth of neurotrauma and heals it, but works only with blood pressure above 70% and costs the organs —
/// so only for a brain already badly hurt (neurotrauma above 50%), never while the heart stands, and not while a dose still acts.
/// </summary>
public sealed class RkkfPack : IProtocolPack
{
    public const string Mannitol = "mannitol";
    public const string AfMannitol = "afmannitol";
    private const float NeurotraumaFrom = 50;
    private const float PressureFrom = 70;

    public string Id => "rkkf";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new("brain_injury", Tier.D, [BodySite.Body], [NtIds.Neurotrauma, NtIds.BloodPressure, AfMannitol],
            (ctx, _) => ctx.Patient.Body(NtIds.Neurotrauma) is var n && n > NeurotraumaFrom
                && ctx.Patient.Body(NtIds.BloodPressure) > PressureFrom && ctx.Patient.Body(NtIds.CardiacArrest) < 0.1f
                && ctx.Patient.Body(AfMannitol) <= 0.5f
                    ? Math.Clamp(n / 200, 0.3f, 0.7f) : 0),
        // The anaesthesia outlives the operation by some four minutes, and all that time Neurotrauma deals its side effects at random, a
        // fibrillation of up to 35 among them. Of 13 hearts that stopped in the campaign of 28 Dec twelve did so one to five minutes after
        // the propofol, sewn up and left lying alone. Under 10 it is only beginning; an open site is still being worked on.
        new("anesthesia_left", Tier.C, [BodySite.Body], [NtIds.Anesthesia, .. OpenSite],
            (ctx, _) => ctx.Patient.Body(NtIds.Anesthesia) >= 10 && !OpenSite.Any(id => ctx.Patient.Max(id) > 0)
                && ctx.Patient.Max("stasis") <= 0 && !OpiateFear.KeptAsleep(ctx.Patient.PatientId) ? 0.35f : 0),
    ];

    private static readonly string[] OpenSite = ["surgeryincision", "retractedskin", "clampedbleeding", "drilledbones"];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            Id = "mannitol", Treats = ["brain_injury"], ItemIds = [Mannitol],
            Formula = SkillFormula.Linear, RequiredSkill = 40, Benefit = 0.6f, FailureHarm = 0.2f, ApplySeconds = 2, RedoseSeconds = 90,
            RequiredAfflictionIds = [AfMannitol], UsesProfileHandler = true, Supply = SupplyClass.Lifesaving,
            Blocker = ctx => ctx.Patient.Body(AfMannitol) > 0.5f ? "mannitol still acting"
                : ctx.Patient.Body(NtIds.BloodPressure) <= PressureFrom ? "blood pressure too low for mannitol" : null,
            Evidence = e => e.After.Body(AfMannitol) > e.Before.Body(AfMannitol) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Anaparalyzant takes 200 off the anaesthesia at once (medical 64 and up), or 180 over a minute.
            Id = "wake_up", Treats = ["anesthesia_left"], ItemIds = [NtIds.Antiparalysis], Supply = SupplyClass.Standard,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 0.9f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 75,
            RequiredAfflictionIds = [NtIds.Anesthesia], UsesProfileHandler = true,
            Evidence = e => e.After.Body(NtIds.Anesthesia) < e.Before.Body(NtIds.Anesthesia) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];
}
