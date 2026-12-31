using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// NTCS Bot Logistics — the addon «NT Cardiology» (formerly NT Chronic): drugs and shocks for its diseases (its operations are in the surgery pack). A chronic disease is seen
/// only at 98% of its course, minutes before it breaks out; what breaks out is seen at once. Without the addon its afflictions do not
/// exist, and the catalog drops all of this by itself.
/// </summary>
public sealed class ChronicPack : IProtocolPack
{
    /// <summary>The share of the course from which the medics notice a chronic disease (the addon's Config.BotSeesAt).</summary>
    internal const float SeenAt = 98;

    /// <summary>A heart block shows itself from here: the man faints every three minutes, and at 100% the heart stops (the addon's Config.Block).</summary>
    internal const float FaintsFrom = 75;

    internal const string Aorta = "chr_aneurysm_aorta", Brain = "chr_aneurysm_brain", Clot = "chr_dvt", Heart = "chr_heart_failure";
    internal const string BrainBleed = "chr_hemorrhagic_stroke", MassiveStroke = "chr_massive_stroke";
    internal const string Varices = "chr_varices_bleeding", Ischemia = "chr_ischemia", Scar = "chr_heart_scar", Block = "chr_heart_block", Pacemaker = "chr_pacemaker";
    internal const string Cardioverter = "chr_cardioverter", TachycardiaId = "chronic_tachycardia";
    private const string Atrial = "chr_atrial_fibrillation", Tachycardia = "chr_ventricular_tachycardia", Amiodarone = "chr_amiodarone";
    internal const string LungsId = "chr_pulmonary_embolism";
    private const string Lungs = LungsId, Coronary = "chr_coronary_embolism", Thrombosis = "chr_coronary_thrombosis", LegVein = "chr_leg_occlusion", AcuteHeart = "chr_acute_heart_failure";
    private const string Liver = "chr_cirrhosis", Coma = "chr_hepatic_coma", Fibrosis = "chr_lung_fibrosis", Breath = "chr_respiratory_failure", Hopeless = "chr_hopeless";
    private const string PressureDrug = "afpressuredrug";

    internal static bool Lost(PatientSnapshot p) => p.Max(Hopeless) > 0;

    /// <summary>A clot in a coronary artery that can still be helped.</summary>
    internal static bool Thrombosed(PatientSnapshot p) => p.Max(Thrombosis) > 0 && !Lost(p);

    /// <summary>A narrowed coronary artery: at the end of its course, or after an infarct (the plaque stays behind and does it again).</summary>
    internal static bool Narrowed(PatientSnapshot p) => p.Max(Ischemia) >= SeenAt || p.Max(Ischemia) >= 1 && p.Max(Scar) >= 1;

    /// <summary>Streptokinase is dissolving the clot, and lets every cut bleed: no knife meanwhile, except into what is already open.</summary>
    internal static bool Dissolving(PatientSnapshot p) => p.Body(NtIds.AfStreptokinase) > 10;

    internal static bool LungClot(PatientSnapshot p) => p.Max(Lungs) >= 1 && !Lost(p);
    internal static bool LegClot(PatientSnapshot p, BodySite s) => p.Get(LegVein, s) >= 1 || p.Get(Clot, s) >= SeenAt;

    // An irregular pulse is met at the end of its course; after an infarct or a stroke it has thrown one clot already, and is grown by half to the next.
    private static bool Fluttering(PatientSnapshot p) =>
        p.Max(Atrial) >= SeenAt || p.Max(Atrial) >= 45 && (p.Max(Scar) >= 1 || p.Max(Coronary) > 0 || p.Max(MassiveStroke) > 0);

    /// <summary>Streptokinase in a head that bleeds, or about to, kills.</summary>
    internal static bool HeadBleeds(PatientSnapshot p) => p.Max(BrainBleed) > 0 || p.Max(Brain) >= SeenAt;

    /// <summary>
    /// Only a donor's organ helps: cirrhosis or fibrosis of the lungs at the end of its course and what it breaks into; the heart once the
    /// addon calls the case irreversible. Read without requiring the afflictions, so the transplants stay with and without the addon.
    /// </summary>
    internal static bool NeedsOrgan(PatientSnapshot p, string organ) => organ switch
    {
        "liver" => p.Max(Liver) >= SeenAt || p.Max(Coma) > 0,
        "lungs" => p.Max(Fibrosis) >= SeenAt || p.Max(Breath) > 0,
        "heart" => p.Max(Hopeless) > 0 && (p.Max(AcuteHeart) > 0 || p.Max(Coronary) > 0 || p.Max(Thrombosis) > 0),
        _ => false,
    };

    public string Id => "chronic";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        // A clot anywhere but the brain (where streptokinase would kill): in the lungs or the heart it kills in minutes.
        new("chronic_clot", Tier.C, [BodySite.Body], [Clot, Lungs, Coronary, Thrombosis, LegVein], (ctx, _) =>
            !Lost(ctx.Patient) && (ctx.Patient.Max(Lungs) > 0 || ctx.Patient.Max(Coronary) > 0 || ctx.Patient.Max(Thrombosis) > 0) ? 0.9f
            : ctx.Patient.Max(LegVein) > 0 || ctx.Patient.Max(Clot) >= SeenAt ? 0.6f : 0),
        new("chronic_heart", Tier.C, [BodySite.Body], [Heart, AcuteHeart], (ctx, _) =>
            ctx.Patient.Max(AcuteHeart) > 0 && !Lost(ctx.Patient) ? 0.9f : ctx.Patient.Max(Heart) >= SeenAt ? 0.6f : 0),
        new("chronic_coma", Tier.C, [BodySite.Body], [Coma], (ctx, _) => ctx.Patient.Max(Coma) > 0 && !Lost(ctx.Patient) ? 0.8f : 0),
        // Seen on any monitor: it turns into fibrillation in ten minutes, in one during an infarct.
        new(TachycardiaId, Tier.C, [BodySite.Body], [Tachycardia], (ctx, _) => ctx.Patient.Max(Tachycardia) > 0 && ctx.Patient.Body(NtIds.CardiacArrest) <= 0.1f ? 0.85f : 0),
        new("chronic_atrial", Tier.C, [BodySite.Body], [Atrial], (ctx, _) => Fluttering(ctx.Patient) ? 0.6f : 0),
        // An aneurysm minutes before it bursts: the pressure drug stops it growing for as long as it acts, and the operation is in time. Before the knife.
        new("chronic_aneurysm", Tier.C, [BodySite.Body], [Aorta, Brain], (ctx, _) =>
            (ctx.Patient.Max(Aorta) >= SeenAt || ctx.Patient.Max(Brain) >= SeenAt) && ctx.Patient.Body(PressureDrug) <= 5 ? 0.88f : 0),
        // Above 150 Neurotrauma deals strokes, and the addon wears the vessels out several times faster.
        new("chronic_pressure", Tier.C, [BodySite.Body], [NtIds.BloodPressure, Heart], (ctx, _) => ctx.Patient.Body(NtIds.BloodPressure) >= 150 ? 0.3f : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            // While it is in the blood (50 at 0.25/s: 200 s) the addon dissolves the clot: 0.5/s in the leg, 2/s and more elsewhere.
            Id = "streptokinase_clot", Treats = ["chronic_clot"], ItemIds = [NtIds.Streptokinase],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 30, Benefit = 0.95f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = 60,
            RequiredAfflictionIds = [Clot, Lungs, Coronary, Thrombosis, LegVein, NtIds.AfStreptokinase, NtIds.Stroke, NtIds.InternalBleeding, NtIds.ArterialCut],
            Blocker = ctx => HeadBleeds(ctx.Patient) ? "bleeding in the head: streptokinase would kill"
                : ctx.Patient.Max(NtIds.Stroke) > 0 ? "stroke: streptokinase would worsen it"
                : ctx.Patient.Max(NtIds.InternalBleeding) >= 10 || ctx.Patient.Max(NtIds.ArterialCut) > 0 ? "heavy bleeding: streptokinase stops clotting"
                : ctx.Patient.Body(NtIds.AfStreptokinase) > 10 ? "streptokinase still acting" : null,
            Evidence = e => e.After.Body(NtIds.AfStreptokinase) > e.Before.Body(NtIds.AfStreptokinase) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // While they act the hepatic coma lifts 0.5/s, unless the case is irreversible.
            Id = "antibiotics_coma", Treats = ["chronic_coma"], ItemIds = [NtIds.Antibiotics],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 25, Benefit = 0.8f, FailureHarm = 0, ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 60,
            RequiredAfflictionIds = [Coma, NtIds.AfAntibiotics],
            Blocker = ctx => ctx.Patient.Max(Hopeless) > 0 ? "irreversible: only a new liver helps"
                : ctx.Patient.Body(NtIds.AfAntibiotics) > 10 ? "antibiotic still acting" : null,
            Evidence = e => e.After.Body(NtIds.AfAntibiotics) > e.Before.Body(NtIds.AfAntibiotics) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Sodium nitroprusside, or nitroglycerin: ends the acute attack (2/s) and sets the chronic disease back.
            // Nitroglycerin is an explosive: it is fetched only for this.
            Id = "pressure_drug_heart", Treats = ["chronic_heart"], ItemIds = ["pressuremeds", "nitroglycerin"],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 10, Benefit = 0.9f, FailureHarm = 0.05f, ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 60,
            RequiredAfflictionIds = [Heart, AcuteHeart, PressureDrug],
            Blocker = ctx => ctx.Patient.Body(PressureDrug) > 5 ? "the pressure drug is still acting" : null,
            Evidence = e => e.After.Body(PressureDrug) > e.Before.Body(PressureDrug) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "pressure_drug", Treats = ["chronic_aneurysm", "chronic_pressure"], ItemIds = ["pressuremeds"],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 10, Benefit = 0.9f, FailureHarm = 0.05f, ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 60,
            RequiredAfflictionIds = [Heart, PressureDrug, NtIds.BloodPressure],
            Blocker = ctx => ctx.Patient.Body(PressureDrug) > 5 ? "the pressure drug is still acting"
                : ctx.Patient.Body(NtIds.BloodPressure) < 90 ? "blood pressure too low for it" : null,
            Evidence = e => e.After.Body(PressureDrug) > e.Before.Body(PressureDrug) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Holds the rhythm for three minutes: a tachycardia dies down by 2 a second, the atria need half a minute of it. In an infarct it keeps
            // the rhythm from breaking while the clot dissolves.
            Id = "amiodarone", Treats = [TachycardiaId, "chronic_atrial"], ItemIds = [Amiodarone],
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 0.8f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 60,
            RequiredAfflictionIds = [Amiodarone, Tachycardia, Atrial], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Body(Amiodarone) > 10 ? "amiodarone still acting"
                : ctx.Patient.Body(NtIds.BloodPressure) < 70 ? "blood pressure too low for amiodarone" : null,
            Evidence = e => e.After.Body(Amiodarone) > e.Before.Body(Amiodarone) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // The shock timed to the beat: the plain defibrillator throws fluttering atria into ventricular fibrillation.
            Id = "cardioversion", Treats = [TachycardiaId, "chronic_atrial"], ItemIds = [Cardioverter], ReusableItem = true,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 0.85f, FailureHarm = 0, ApplySeconds = 1, RedoseSeconds = 6,
            RequiredContent = new Dictionary<string, string[]> { [Cardioverter] = NtIds.Batteries },
            RequiredAfflictionIds = [Tachycardia, Atrial], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Body(NtIds.CardiacArrest) > 0 || ctx.Patient.Body(NtIds.Fibrillation) > 0 ? "no beat of its own to time the shock to" : null,
            Evidence = e => e.BatteryDrop > 0 ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];
}
