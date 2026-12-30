using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// NTCS Bot Logistics: the addon «NTCS Hematology» (Workshop 3776908184) — haemoglobin, platelets, clotting factors, fibrinogen, potassium,
/// calcium, lactate, clots, DIC; its seven drugs and four blood products. Every finding and treatment names the addon's own afflictions
/// and items, so without it the catalog's validation drops the whole pack.
/// The addon keeps most readings at 100 when healthy (potassium and calcium too, for all that they are called hyper- and hypo-), and never
/// lets one fall to 0: a reading of 0 means there is none. Only what is dangerous is treated — what is merely low mends by itself, a few
/// points a minute, and the doctor says so at the check-up (<c>NtcsLogistics.Checkup</c>), from the same limits.
/// The heart and the blood: all of it is the reanimator's (<c>MedicTeam</c>).
/// </summary>
public sealed class HematologyPack : IProtocolPack
{
    public const string Hemoglobin = "hemoglobin", RedCells = "hbtarget", Platelets = "platelets", Factors = "coagfactor", Fibrinogen = "fibrinogen";
    public const string Lactate = "lactate", Shock = "shockstage", Dilution = "dilutioncoag", Potassium = "hyperkalemia", Calcium = "hypocalcemia";
    public const string WhiteCells = "wbc", Thrombosis = "thrombosis", Anticoagulant = "nth_anticoag", Tranexamic = "nth_txa", Dic = "dic";
    private const string Embolism = "pulmonary_embolism";

    // From here the doctor treats.
    public const float LowRed = 50, LowPlatelets = 50, LowFactors = 50, LowFibrinogen = 50;
    public const float HighPotassium = 130, LowPotassium = 80, LowCalcium = 60, Clots = 50, Diluted = 25, DicDanger = 10, AcidDanger = 40, AnticoagulantDanger = 50;
    /// <summary>With this much calcium the heart does not fibrillate from potassium.</summary>
    private const float CalciumShield = 120;

    /// <summary>Red cells, platelets of O− and plasma of AB suit everybody: these are what the medics keep.</summary>
    public const string RedPack = "rbcpack", PlasmaPack = "ffppack", PlateletPack = "pltpack", Cryo = "cryopack";

    private static readonly string[] Groups = ["o_negative", "o_positive", "a_negative", "a_positive", "b_negative", "b_positive", "ab_negative", "ab_positive"];
    private static readonly string[] RedPacks = [.. Groups.Select(g => RedPack + g)];
    private static readonly string[] PlasmaPacks = [.. Groups.Select(g => PlasmaPack + g)];
    private static readonly string[] PlateletPacks = [.. Groups.Select(g => PlateletPack + g)];

    public string Id => "hematology";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        Low("anemia", Hemoglobin, LowRed, 33, 0.85f),
        Low("low_platelets", Platelets, LowPlatelets, 25, 0.7f),
        Low("low_clotting", Factors, LowFactors, 25, 0.7f),
        Low("low_fibrinogen", Fibrinogen, LowFibrinogen, 25, 0.75f),
        // Fibrillation from 150 (sooner with alkalosis), the heart stops from 160 — unless calcium shields it.
        new("high_potassium", Tier.C, [BodySite.Body], [Potassium, Calcium], (ctx, _) => ctx.Patient.Body(Potassium) switch
        {
            >= 145 => ctx.Patient.Body(Calcium) >= CalciumShield ? 0.6f : 0.95f,
            >= HighPotassium => 0.6f,
            _ => 0,
        }),
        // Below 80 fits of fibrillation, below 30 it does not stop.
        new("low_potassium", Tier.C, [BodySite.Body], [Potassium], (ctx, _) => ctx.Patient.Body(Potassium) switch { <= 0 => 0, < 40 => 0.95f, < LowPotassium => 0.6f, _ => 0 }),
        // Below 60 the pressure falls, below 40 come seizures.
        new("low_calcium", Tier.C, [BodySite.Body], [Calcium], (ctx, _) => ctx.Patient.Body(Calcium) switch { <= 0 => 0, < 40 => 0.85f, < LowCalcium => 0.55f, _ => 0 }),
        // Hematology is named here so that without it (and without its bicarbonate) nothing changes.
        new("acidosis", Tier.C, [BodySite.Body], [NtIds.Acidosis, Potassium], (ctx, _) => ctx.Patient.Body(NtIds.Acidosis) switch { >= 65 => 0.8f, >= AcidDanger => 0.5f, _ => 0 }),
        new("diluted_blood", Tier.C, [BodySite.Body], [Dilution], (ctx, _) => ctx.Patient.Body(Dilution) >= Diluted ? 0.5f : 0),
        // Clots reach the lungs from 50, strokes and heart attacks from 75.
        new("thrombosis", Tier.C, [BodySite.Body], [Thrombosis], (ctx, _) => ctx.Patient.Body(Thrombosis) switch { >= 75 => 0.85f, >= Clots => 0.6f, _ => 0 }),
        new("heparin_overdose", Tier.C, [BodySite.Body], [Anticoagulant], (ctx, _) =>
            ctx.Patient.Body(Anticoagulant) is var a && a >= 20 && Bleeding(ctx.Patient) >= 10 ? 0.7f : a >= AnticoagulantDanger ? 0.5f : 0),
        new("dic", Tier.C, [BodySite.Body], [Dic], (ctx, _) => ctx.Patient.Body(Dic) switch { >= 50 => 0.9f, >= 20 => 0.7f, >= DicDanger => 0.55f, _ => 0 }),
        // A great bleed: the clotting doubled for half a minute, while the hands get to the wounds.
        new("great_bleed", Tier.C, [BodySite.Body], [Tranexamic, NtIds.Bleeding, NtIds.InternalBleeding], (ctx, _) => Bleeding(ctx.Patient) >= 60 ? 0.6f : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        Give("red_cells", ["anemia"], RedPacks, 0.9f, 5,
            ctx => ctx.Patient.Body(RedCells) >= 70 ? "the red cells are given already: the haemoglobin is on its way up" : ShieldlessPotassium(ctx) ?? RedMatch(ctx)),
        // Whole blood where there are no red cells: a third of their worth.
        Give("whole_blood_for_anemia", ["anemia"], NtIds.BloodPacks, 0.3f, 10,
            ctx => ctx.Patient.Body(RedCells) >= LowRed ? "the red cells are given already" : ctx.Patient.Body(NtIds.BloodPressure) > 115 ? "the pressure is high as it is" : RedMatch(ctx)),
        Give("platelets", ["low_platelets", "dic", "diluted_blood"], PlateletPacks, 0.85f, 20,
            ctx => CalciumTooLow(ctx) ?? RedMatch(ctx)),
        Give("plasma", ["low_clotting", "dic", "diluted_blood"], PlasmaPacks, 0.8f, 20,
            ctx => CalciumTooLow(ctx) ?? PlasmaMatch(ctx)),
        Give("cryo", ["low_fibrinogen", "dic"], [Cryo], 0.8f, 20, CalciumTooLow),
        Give("vitamin_k", ["low_clotting"], ["vitamink"], 0.3f, 45, _ => null),
        // Two entries of calcium: to make up for the lack of it, and to shield the heart from potassium.
        Give("calcium", ["low_calcium"], ["calciumgluconate"], 0.95f, 15, ctx => ctx.Patient.Body(Calcium) >= 90 ? "enough calcium" : null),
        Give("calcium_shield", ["high_potassium"], ["calciumgluconate"], 0.95f, 15, ctx => ctx.Patient.Body(Calcium) >= CalciumShield + 5 ? "the calcium already shields the heart" : null),
        Give("bicarbonate", ["acidosis"], ["sodiumbicarbonate"], 0.9f, 20, Alkaline),
        // It drives the potassium into the cells; given to blood that is not acid it makes it alkaline, and the heart worse.
        Give("bicarbonate_potassium", ["high_potassium"], ["sodiumbicarbonate"], 0.7f, 20,
            ctx => Alkaline(ctx) ?? (ctx.Patient.Body(NtIds.Acidosis) < 15 && ctx.Patient.Body(Potassium) < 145 ? "the blood is not acid" : null)),
        Give("potassium", ["low_potassium"], ["potassiumchloride"], 0.95f, 20, ctx => ctx.Patient.Body(Potassium) >= 90 ? "enough potassium" : null),
        Give("heparin", ["thrombosis"], ["heparin"], 0.85f, 60, Bleeds),
        Give("heparin_lungs", ["pulmonary_embolism"], ["heparin"], 0.8f, 60, Bleeds, Embolism),
        Give("protamine", ["heparin_overdose"], ["protamine"], 0.9f, 30, ctx => ctx.Patient.Body(Anticoagulant) < 15 ? "no heparin to undo" : null),
        // It feeds clots, and in the early stage of DIC blows them up.
        Give("tranexamic", ["great_bleed"], ["tranexamicacid"], 0.7f, 60, ctx => ctx.Patient.Body(Tranexamic) > 0 ? "still acting"
            : ctx.Patient.Body(Dic) >= DicDanger ? "clots all over the body already" : ctx.Patient.Body(Thrombosis) >= 25 ? "clots as it is" : null),
    ];

    /// <summary>A blood product of the addon: its group by the name (cryoprecipitate has none, and suits all).</summary>
    public static string? GroupName(string itemId) =>
        new[] { RedPack, PlasmaPack, PlateletPack }.FirstOrDefault(p => itemId.StartsWith(p, StringComparison.Ordinal)) is { } prefix ? itemId[prefix.Length..] : null;

    /// <summary>One of the products that only some may take: bought and kept only those that suit all.</summary>
    public static bool IsRareProduct(string itemId) => GroupName(itemId) is { } group
        && (itemId.StartsWith(PlasmaPack, StringComparison.Ordinal) ? group != "ab_negative" : group != "o_negative");

    private static ConditionDef Low(string id, string reading, float from, float severe, float threat) => new(id, Tier.C, [BodySite.Body], [reading],
        (ctx, _) => ctx.Patient.Body(reading) is var v && v <= 0 ? 0 : v < severe ? threat : v < from ? 0.5f : 0);

    private static InterventionDef Give(string id, string[] treats, string[] items, float benefit, float redose, Func<BlockerContext, string?> blocker, string? also = null) => new()
    {
        Id = id, Treats = treats, ItemIds = items, TargetSite = _ => BodySite.Body,
        Formula = SkillFormula.None, RequiredSkill = 0, Benefit = benefit, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = redose,
        // Its handler is the addon's: every entry names a reading of it.
        RequiredAfflictionIds = also is null ? [Potassium] : [Potassium, also], UsesProfileHandler = true, Blocker = blocker,
        Evidence = e => e.ItemConsumed ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };

    private static float Bleeding(PatientSnapshot p) => p.Readings.Where(r => r.Id == NtIds.Bleeding).Sum(r => r.Strength) + 3 * p.Max(NtIds.InternalBleeding);

    private static string? Bleeds(BlockerContext ctx) =>
        ctx.Patient.Body(Anticoagulant) >= 35 ? "the heparin is still acting"
        : Bleeding(ctx.Patient) >= 10 || ctx.Patient.Max(NtIds.ArterialCut) > 0 || ctx.Patient.Max(NtIds.AorticRupture) > 0 || ctx.Patient.Max(NtIds.CarotidArterialCut) > 0 ? "he bleeds: heparin would kill him"
        : ctx.Patient.Max(NtIds.SurgeryIncision) > 0 ? "an open incision"
        : ctx.Patient.Body(Dic) > 50 ? "the blood no longer clots as it is"
        : ctx.Patient.Body(Platelets) is > 0 and < 30 ? "too few platelets" : null;

    private static string? Alkaline(BlockerContext ctx) => ctx.Patient.Body(NtIds.Alkalosis) > 20 ? "the blood is alkaline already" : null;

    /// <summary>Stored red cells bring potassium with them.</summary>
    private static string? ShieldlessPotassium(BlockerContext ctx) =>
        ctx.Patient.Body(Potassium) >= HighPotassium && ctx.Patient.Body(Calcium) < CalciumShield ? "the potassium first" : null;

    /// <summary>The citrate in the bag binds calcium.</summary>
    private static string? CalciumTooLow(BlockerContext ctx) => ctx.Patient.Body(Calcium) is > 0 and < 45 ? "the calcium first" : null;

    private static string? RedMatch(BlockerContext ctx) => ctx.Item?.DonorGroup is not { } donor ? null
        : ctx.Patient.BloodGroup is { } recipient ? Blood.CanReceive(recipient, donor) ? null : "incompatible blood"
        : donor == BloodGroup.ONeg ? null : "patient type unknown: O− only";

    /// <summary>Plasma the other way round: it carries what attacks the other's red cells, so AB suits all and O only O.</summary>
    private static string? PlasmaMatch(BlockerContext ctx)
    {
        if (ctx.Item?.DonorGroup is not { } donor) return null;
        static bool A(BloodGroup g) => g is BloodGroup.ANeg or BloodGroup.APos or BloodGroup.ABNeg or BloodGroup.ABPos;
        static bool B(BloodGroup g) => g is BloodGroup.BNeg or BloodGroup.BPos or BloodGroup.ABNeg or BloodGroup.ABPos;
        if (A(donor) && B(donor)) return null;
        if (ctx.Patient.BloodGroup is not { } to) return "patient type unknown: AB plasma only";
        return (!A(to) || A(donor)) && (!B(to) || B(donor)) ? null : "incompatible plasma";
    }
}
