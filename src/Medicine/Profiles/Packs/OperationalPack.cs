using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>Operational: fractures, dislocations, pain, burns and foreign bodies (03 §7–8). Leaves the patient fit to work.</summary>
public sealed class OperationalPack : IProtocolPack
{
    private const float BandagedRise = 10;
    private const float CleanBandageMin = 0.1f;
    private const float RedoseSeconds = 6;

    private static readonly BodySite[] Extremities = [BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];
    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, .. Extremities];
    private static readonly string[] Bandages = [NtIds.AntiBleeding1, NtIds.AntiBleeding2];

    public string Id => "operational";

    /// <summary>Traumatic shock from which the tweezers wait (each extraction adds 5; above 30, respiratory arrest 20%).</summary>
    private const float TweezersShockLimit = 20;

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new("fractured_extremity", Tier.O, Extremities, [NtIds.FracturedExtremity, NtIds.PlasterCast], (ctx, site) =>
            ctx.Patient.Get(NtIds.FracturedExtremity, site) >= 1 && ctx.Patient.Get(NtIds.PlasterCast, site) <= 0
                ? site is BodySite.LeftLeg or BodySite.RightLeg ? 0.5f : 0.35f
                : 0),
        new("dislocation", Tier.O, Extremities, [NtIds.Dislocation], (ctx, site) => ctx.Patient.Get(NtIds.Dislocation, site) >= 1 ? 0.4f : 0),
        new("neck_fracture", Tier.D, [BodySite.Head], [NtIds.FracturedNeck, NtIds.Bandaged], (ctx, _) =>
            ctx.Patient.Max(NtIds.FracturedNeck) >= 1 && ctx.Patient.Get(NtIds.Bandaged, BodySite.Head) < CleanBandageMin ? 0.6f : 0),
        new("rib_fracture", Tier.O, [BodySite.Torso], [NtIds.FracturedRibs, NtIds.Bandaged], (ctx, _) =>
            ctx.Patient.Max(NtIds.FracturedRibs) >= 1 && ctx.Patient.Get(NtIds.Bandaged, BodySite.Torso) < CleanBandageMin ? 0.35f : 0),
        new("severe_pain", Tier.O, [BodySite.Body], [NtIds.SeverePain, NtIds.Analgesia], (ctx, _) =>
            ctx.Patient.Max(NtIds.SeverePain) > 0 && ctx.Patient.Max(NtIds.Analgesia) < 1 ? 0.3f : 0),
        // NTCS Bot Logistics: a heavy bruise (50–100 on a site) heals on its own but slowly, and while it lasts it eats vitality; ice
        // (+0.3/s) and ointment (+0.12/s) speed it up several times. From 100 it no longer heals at all: the surgeon's (crush_injury).
        new("blunt_trauma", Tier.O, Limbs, [NtIds.BluntTrauma, NtIds.Iced, NtIds.Ointmented], (ctx, site) =>
            ctx.Patient.Get(NtIds.BluntTrauma, site) is >= 50 and < 100 ? 0.35f : 0),
        // NTCS Bot Logistics: a severe burn (above 50) is treated as well, and sooner — Neurotrauma has no operation for burns: the
        // ointment is all there is. Above 50 nobody treated it (it was "for the surgeon", who had nothing to do): the steam-burned
        // mechanics of Legat-3 lay 20 minutes with burns untreated (01:06–01:28).
        new("burn", Tier.O, Limbs, [NtIds.Burn], (ctx, site) => ctx.Patient.Get(NtIds.Burn, site) switch { > 50 => 0.5f, >= 1 => 0.3f, _ => 0 }),
        new("foreign_body", Tier.O, Limbs, [NtIds.ForeignBody, NtIds.GunshotWound, NtIds.ExplosionDamage], (ctx, site) =>
            ctx.Patient.Get(NtIds.ForeignBody, site) >= 8 && OpenWound(ctx.Patient, site) ? 0.2f : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            Id = "fracture_bandage", Treats = ["fractured_extremity"], ItemIds = Bandages,
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.3f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = RedoseSeconds,
            RequiredAfflictionIds = [NtIds.Bandaged, NtIds.BandagedDirty], UsesProfileHandler = true,
            Blocker = ctx => CleanBandage(ctx.Patient, ctx.Site) ? "already has a clean bandage" : null,
            Evidence = BandagedRose,
        },
        new()
        {
            Id = "gypsum", Treats = ["fractured_extremity"], ItemIds = [NtIds.Gypsum], Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 40, Benefit = 0.9f, FailureHarm = 0.15f, ApplySeconds = 3,
            RequiredAfflictionIds = [NtIds.PlasterCast, NtIds.Bandaged, NtIds.BandagedDirty], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Get(NtIds.PlasterCast, ctx.Site) > 0 ? "cast already applied"
                : !CleanBandage(ctx.Patient, ctx.Site) ? "needs a clean bandage" : null,
            Evidence = e => e.After.Get(NtIds.PlasterCast, e.Site) >= 90 ? ExecutionSignal.Triggered
                : e.ItemConsumed ? ExecutionSignal.Failed : ExecutionSignal.None,
        },
        Wrench("wrench_analgesic", requiredSkill: 30,
            ctx => ctx.Patient.Max(NtIds.Analgesia) < 0.5f && ctx.Patient.Max(NtIds.AfAdrenaline) < 0.5f ? "no analgesia" : null),
        Wrench("wrench_cold", requiredSkill: 60, _ => null),
        SiteBandage("head_bandage", "neck_fracture", BodySite.Head),
        SiteBandage("torso_bandage", "rib_fracture", BodySite.Torso),
        new()
        {
            // XML only in NT: no mod handler; delivery takes 20 s. Also treats the dislocation: analgesia unlocks reduction with the
            // wrench (wrench_analgesic), which without it requires skill 60. Systemic: a single lockout, whatever the finding.
            Id = "morphine", Treats = ["severe_pain", "dislocation"], ItemIds = [NtIds.Morphine], TargetSite = _ => BodySite.Body, Supply = SupplyClass.Standard,
            Formula = SkillFormula.VanillaXml, RequiredSkill = 50, Benefit = 0.7f, FailureHarm = 0.2f,
            ApplySeconds = 2, DeliverySeconds = 20, RedoseSeconds = 60, NeedsModProcessing = true,
            RequiredAfflictionIds = [NtIds.OpiateOverdose, NtIds.Analgesia],
            Blocker = ctx => ctx.Patient.Max(NtIds.OpiateOverdose) > 20 ? "overdose risk"
                : ctx.Patient.Max(NtIds.Analgesia) > 40 ? "already has analgesia" : null,
            Evidence = e => e.After.Max(NtIds.Analgesia) > e.Before.Max(NtIds.Analgesia) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "ointment", Treats = ["burn", "blunt_trauma"], ItemIds = [NtIds.Ointment], Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.6f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 10,
            RequiredAfflictionIds = [NtIds.Ointmented], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Get(NtIds.Ointmented, ctx.Site) > 10 ? "ointment still acting" : null,
            Evidence = e => e.After.Get(NtIds.Ointmented, e.Site) > e.Before.Get(NtIds.Ointmented, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // NTCS Bot Logistics: NT's gel ice pack, 35 of its condition a use: "iced" on the site triples a bruise's healing.
            Id = "ice_pack", Treats = ["blunt_trauma"], ItemIds = [NtIds.GelIcePack], ReusableItem = true, Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 0, Benefit = 0.7f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 10,
            RequiredAfflictionIds = [NtIds.Iced], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Get(NtIds.Iced, ctx.Site) > 10 ? "already iced" : null,
            Evidence = e => e.After.Get(NtIds.Iced, e.Site) > e.Before.Get(NtIds.Iced, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Reusable, so no stock: the class prices the extraction itself (trauma, shock) for an optional removal.
            Id = "tweezers", Treats = ["foreign_body"], ItemIds = [NtIds.Tweezers], ReusableItem = true, Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 30, Benefit = 0.6f, FailureHarm = 0.3f, ApplySeconds = 3, RedoseSeconds = 10,
            MaxPatientCategory = TriageCategory.Delayed,
            RequiredAfflictionIds = [NtIds.ForeignBody, NtIds.GunshotWound, NtIds.ExplosionDamage, NtIds.InternalDamage, NtIds.TraumaticShock], UsesProfileHandler = true,
            // Each extraction adds 5 traumatic shock, and above 30 respiratory arrest follows: at 20 or more, it waits for the shock to drop.
            Blocker = ctx => !OpenWound(ctx.Patient, ctx.Site) ? "no open wound"
                : ctx.Patient.Body(NtIds.TraumaticShock) >= TweezersShockLimit ? "high traumatic shock" : null,
            Evidence = e => e.After.Get(NtIds.ForeignBody, e.Site) < e.Before.Get(NtIds.ForeignBody, e.Site) ? ExecutionSignal.Triggered
                : e.After.Get(NtIds.InternalDamage, e.Site) - e.Before.Get(NtIds.InternalDamage, e.Site) >= 5 ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
    ];

    private static bool CleanBandage(PatientSnapshot patient, BodySite site) =>
        patient.Get(NtIds.Bandaged, site) >= CleanBandageMin && patient.Get(NtIds.BandagedDirty, site) <= 0;

    private static bool OpenWound(PatientSnapshot patient, BodySite site) =>
        patient.Get(NtIds.GunshotWound, site) >= 1 || patient.Get(NtIds.ExplosionDamage, site) >= 1;

    private static ExecutionSignal BandagedRose(EvidenceInput e) =>
        e.After.Get(NtIds.Bandaged, e.Site) - e.Before.Get(NtIds.Bandaged, e.Site) >= BandagedRise ? ExecutionSignal.Triggered : ExecutionSignal.None;

    private static InterventionDef Wrench(string id, float requiredSkill, Func<BlockerContext, string?> blocker) => new()
    {
        Id = id, Treats = ["dislocation"], ItemIds = NtIds.Wrenches, ReusableItem = true,
        Formula = SkillFormula.Linear, RequiredSkill = requiredSkill, Benefit = 0.9f, FailureHarm = 0.5f, ApplySeconds = 2,
        RequiredAfflictionIds = [NtIds.Dislocation, NtIds.Analgesia, NtIds.AfAdrenaline, NtIds.FracturedExtremity], UsesProfileHandler = true,
        Blocker = blocker,
        Evidence = e => e.Before.Get(NtIds.Dislocation, e.Site) > 0 && e.After.Get(NtIds.Dislocation, e.Site) <= 0 ? ExecutionSignal.Triggered
            : e.After.Get(NtIds.FracturedExtremity, e.Site) - e.Before.Get(NtIds.FracturedExtremity, e.Site) >= 1 ? ExecutionSignal.Failed
            : ExecutionSignal.None,
    };

    private static InterventionDef SiteBandage(string id, string condition, BodySite site) => new()
    {
        Id = id, Treats = [condition], ItemIds = Bandages,
        Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.8f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = RedoseSeconds,
        RequiredAfflictionIds = [NtIds.Bandaged], UsesProfileHandler = true,
        TargetSite = _ => site,
        Evidence = BandagedRose,
    };
}
