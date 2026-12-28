using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// NTCS Bot Logistics: the addon «NTCS Thermal» (Workshop 3821023763) — body temperature, frostbite and what comes of it. Every finding and
/// treatment names the addon's own afflictions and items, so without it the catalog's validation drops the whole pack.
/// Frostbite, hypothermia, frozen vessels, limb clots and overheating are the traumatologist's; a clot or water in the lungs, the
/// reanimator's (<c>MedicTeam</c>). A limb dead of frost (third degree above 10) gets gangrene 15 from the addon: the surgeon's amputation.
/// The addon keeps temperatures one degree up (38 = a normal 37 °C) and a reading of 0 means there is none.
/// </summary>
public sealed class ThermalPack : IProtocolPack
{
    public const string Temperature = "ntt_temperature";
    public const string WarmRag = "warm_rag";
    public const string WarmBag = "warm_iv_bag";
    public const string Nanites = "aafn";
    /// <summary>The rag and the bag do nothing at this condition or below: they must come warm out of a heating container.</summary>
    public const float ColdCondition = 25;
    /// <summary>What one use takes of the rag and of the nanites.</summary>
    public const float UseCondition = 25;

    private const string Frostnip = "frostnip", First = "d1_frostbite", Second = "d2_frostbite", Third = "d3_frostbite";
    private const string Hypothermia = "hypothermia", Hyperthermia = "hyperthermia", FrozenVessels = "frozen_vessels", Chilblains = "chilblains";
    private const string Warmth = "warmth", CoreWarming = "elevated_core_temperature", Wet = "wet";
    private const string Clot = "bloodclot", Embolism = "pulmonary_embolism", Edema = "pulmonary_edema", Thrombolytics = "thrombolytics", Diuretics = "diuretics";
    private const string Drunk = "drunk";

    // The addon's steps, from its hypothermia level 36: pressure and breath 27.7, unconscious and lungs 18.5, breathing stops 13.8.
    private const float Low = 27.7f, Middle = 18.5f, High = 13.8f;
    /// <summary>From here the body gets warm by itself and the frostbite goes back: no more warming.</summary>
    private const float WarmEnough = 30;
    /// <summary>Overheating from which it is cooled (heat stroke comes at 45).</summary>
    private const float TooHot = 41, HeatStroke = 45;
    /// <summary>Third-degree frostbite above which it no longer heals: the tissue is dead.</summary>
    private const float Dead = 10;
    /// <summary>Third degree × temperature from which the addon damages the limb for having been warmed (300, with a margin).</summary>
    private const float ReperfusionLimit = 240;

    private static readonly BodySite[] Extremities = [BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];
    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, .. Extremities];

    public string Id => "thermal";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new("hypothermia", Tier.D, [BodySite.Torso], [Hypothermia, Temperature], (ctx, _) => Temp(ctx.Patient, BodySite.Torso) switch
        {
            <= 0 => 0,
            < High => 0.9f,
            < Middle => 0.75f,
            < Low => 0.45f,
            < WarmEnough => 0.2f,
            _ => 0,
        }),
        new("frostbite", Tier.O, Extremities, [Frostnip, First, Second, Third, Temperature], (ctx, site) => Frost(ctx.Patient, site)),
        // Ice in the vessels: a coma, and dying organs once he thaws.
        new("frozen_vessels", Tier.C, [BodySite.Torso], [FrozenVessels], (ctx, _) => ctx.Patient.Max(FrozenVessels) >= 10 ? 0.95f : 0),
        new("chilblains", Tier.O, Extremities, [Chilblains], (ctx, site) =>
            ctx.Patient.Get(Chilblains, site) >= 1 && ctx.Patient.Get(NtIds.Bandaged, site) < 1 ? 0.3f : 0),
        // Wet skin matters under a dressing (it gets dirty) and on a frozen limb; a man merely wet dries by himself.
        new("wet_skin", Tier.K, Limbs, [Wet, Temperature], (ctx, site) =>
            ctx.Patient.Get(Wet, site) > 1.1f && !ctx.Patient.Vitals.OutsideSub && !ctx.Patient.Vitals.InUnsafeHull
            && (ctx.Patient.Get(NtIds.Bandaged, site) >= 1 || ctx.Patient.Get(Chilblains, site) >= 1 || Frost(ctx.Patient, site) > 0) ? 0.15f : 0),
        // From 16 a clot swells the limb and starts sending clots to the lungs.
        new("limb_clot", Tier.O, Extremities, [Clot], (ctx, site) => ctx.Patient.Get(Clot, site) >= 16 ? 0.45f : 0),
        // Breathing stops at 75 of either.
        new("pulmonary_embolism", Tier.R, [BodySite.Torso], [Embolism], (ctx, _) => Lungs(ctx.Patient.Max(Embolism))),
        new("pulmonary_edema", Tier.R, [BodySite.Torso], [Edema], (ctx, _) => Lungs(ctx.Patient.Max(Edema))),
        new("overheated", Tier.D, Limbs, [Hyperthermia, Temperature, NtIds.Iced], (ctx, site) =>
            Temp(ctx.Patient, site) switch { >= HeatStroke => site == BodySite.Torso ? 0.85f : 0.5f, >= TooHot => 0.35f, _ => 0 }),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            // The strongest warming: 30 of raised core temperature, which warms every limb. From above 30 the pressure climbs, above 40
            // come seizures: never a second bag over the first.
            Id = "warm_iv", Treats = ["hypothermia"], ItemIds = [WarmBag], Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 40, Benefit = 0.95f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 45,
            RequiredAfflictionIds = [CoreWarming, Temperature], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Max(CoreWarming) > 1 ? "the warm drip is still acting"
                : Temp(ctx.Patient, BodySite.Torso) >= Low ? "he will get warm by himself" : Outside(ctx),
            Evidence = e => e.After.Max(CoreWarming) > e.Before.Max(CoreWarming) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Four uses to a warm rag, a minute of warmth each.
            Id = "warm_rag", Treats = ["hypothermia", "frostbite"], ItemIds = [WarmRag], ReusableItem = true, Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 20, Benefit = 0.8f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 20,
            RequiredAfflictionIds = [Warmth, Temperature], UsesProfileHandler = true,
            Blocker = CannotWarm, Evidence = Warmed,
        },
        new()
        {
            // The addon's XML only. A quarter of the rag's warmth and used up at once: kept for deep frostbite and a cold body.
            Id = "heatpad", Treats = ["hypothermia", "frostbite"], ItemIds = ["heatpads"], Supply = SupplyClass.Standard,
            Formula = SkillFormula.VanillaXml, RequiredSkill = 10, Benefit = 0.5f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 15,
            RequiredAfflictionIds = [Warmth, Temperature],
            Blocker = ctx => CannotWarm(ctx) ?? (Temp(ctx.Patient, BodySite.Torso) >= Low && ctx.Patient.Get(Second, ctx.Site) <= 0
                && ctx.Patient.Get(Third, ctx.Site) <= 0 ? "a light case: a rag or a warm room is enough" : null),
            Evidence = Warmed,
        },
        new()
        {
            // The nanites blow up in a drunk man; above 80 of them, an overdose.
            Id = "nanites", Treats = ["frozen_vessels"], ItemIds = [Nanites], ReusableItem = true,
            Formula = SkillFormula.Linear, RequiredSkill = 60, Benefit = 0.9f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 15,
            RequiredAfflictionIds = [Nanites], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Max(Drunk) > 15 ? "he is drunk: the nanites would explode" : ctx.Patient.Max(Nanites) > 15 ? "the nanites are still working" : null,
            Evidence = e => e.After.Max(Nanites) > e.Before.Max(Nanites) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "towel", Treats = ["wet_skin"], ItemIds = ["towel"], ReusableItem = true, Supply = SupplyClass.Standard,
            Formula = SkillFormula.VanillaXml, RequiredSkill = 5, Benefit = 0.6f, FailureHarm = 0, ApplySeconds = 1, RedoseSeconds = 30,
            RequiredAfflictionIds = [Wet],
            Evidence = e => e.After.Get(Wet, e.Site) < e.Before.Get(Wet, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "chilblain_bandage", Treats = ["chilblains"], ItemIds = [NtIds.AntiBleeding1, NtIds.AntiBleeding2],
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.7f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 6,
            RequiredAfflictionIds = [NtIds.Bandaged, Chilblains], UsesProfileHandler = true,
            Evidence = e => e.After.Get(NtIds.Bandaged, e.Site) - e.Before.Get(NtIds.Bandaged, e.Site) >= 10 ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        // Two entries, so that the limb is the traumatologist's and the lungs the reanimator's.
        Alteplase("alteplase_limb", "limb_clot"),
        Alteplase("alteplase_lungs", "pulmonary_embolism"),
        new()
        {
            Id = "furosemide", Treats = ["pulmonary_edema"], ItemIds = ["furosemide"], TargetSite = _ => BodySite.Torso,
            Formula = SkillFormula.VanillaXml, RequiredSkill = 45, Benefit = 0.85f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 20,
            RequiredAfflictionIds = [Diuretics],
            Blocker = ctx => ctx.Patient.Max(Diuretics) > 15 ? "the diuretic is still acting" : null,
            Evidence = e => e.After.Max(Diuretics) > e.Before.Max(Diuretics) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "cool_ice", Treats = ["overheated"], ItemIds = [NtIds.GelIcePack], ReusableItem = true, Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 0, Benefit = 0.8f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 10,
            RequiredAfflictionIds = [NtIds.Iced, Temperature], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Get(NtIds.Iced, ctx.Site) > 10 ? "already iced" : null,
            Evidence = e => e.After.Get(NtIds.Iced, e.Site) > e.Before.Get(NtIds.Iced, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];

    /// <summary>The limb is known to be cold: ice on it would bring the frostbite (without the addon there is no reading, and ice is free).</summary>
    internal static bool Cold(PatientSnapshot p, BodySite site) => Temp(p, site) is > 0 and < 36;

    private static float Temp(PatientSnapshot p, BodySite site) => p.Get(Temperature, site);

    /// <summary>
    /// Frostbite that warming can still turn back, while the limb is cold; dead tissue is the surgeon's (the addon's gangrene) and a
    /// limb already warm heals by itself.
    /// </summary>
    private static float Frost(PatientSnapshot p, BodySite site) =>
        Temp(p, site) is var t && t is <= 0 or >= WarmEnough || p.Get(Third, site) > Dead ? 0
        : p.Get(Third, site) > 0 ? 0.55f
        : p.Get(Second, site) > 0 ? 0.4f
        : p.Get(First, site) > 0 ? 0.25f
        : p.Get(Frostnip, site) >= 10 ? 0.15f : 0;

    private static float Lungs(float v) => v switch { >= 40 => 0.85f, >= 10 => 0.5f, _ => 0 };

    private static string? Outside(BlockerContext ctx) => ctx.Patient.Vitals.OutsideSub ? "in the water he would only cool down again" : null;

    private static string? CannotWarm(BlockerContext ctx) =>
        ctx.Patient.Get(Warmth, ctx.Site) > 10 ? "still warm"
        : ctx.Site == BodySite.Torso && ctx.Patient.Max(NtIds.InternalBleeding) > 0 ? "warmth on the torso feeds the internal bleeding"
        : ctx.Patient.Get(Third, ctx.Site) * Temp(ctx.Patient, ctx.Site) > ReperfusionLimit ? "warming that fast would damage the limb"
        : Outside(ctx);

    private static ExecutionSignal Warmed(EvidenceInput e) => e.After.Get(Warmth, e.Site) > e.Before.Get(Warmth, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None;

    private static InterventionDef Alteplase(string id, string treats) => new()
    {
        Id = id, Treats = [treats], ItemIds = ["alteplase"], TargetSite = _ => BodySite.Torso,
        Formula = SkillFormula.VanillaXml, RequiredSkill = 45, Benefit = 0.85f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = 30,
        RequiredAfflictionIds = [Thrombolytics],
        Blocker = ctx => ctx.Patient.Max(Thrombolytics) > 15 ? "the thrombolytic is still acting" : null,
        Evidence = e => e.After.Max(Thrombolytics) > e.Before.Max(Thrombolytics) ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };
}
