using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Toxicology (03 §7–8, affliction audit): husk infection, poisons, radiation and sepsis. Base-game items (calyxanide,
/// antidotes, antirad) and NT's systemic antibiotic; without this pack, no bot treated these afflictions (the base-game AI does not
/// act under NT). Skill requirements from each item's XML.
/// </summary>
public sealed class ToxicologyPack : IProtocolPack
{
    public string Id => "toxicology";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        // At 100 the husk wins and the patient becomes one; calyxanide cures it outright.
        new("husk_infection", Tier.C, [BodySite.Body], [NtIds.HuskInfection], (ctx, _) => ctx.Patient.Body(NtIds.HuskInfection) switch
        {
            >= 80 => 0.85f,
            >= 50 => 0.6f,
            >= 5 => 0.3f,
            _ => 0,
        }),
        // NT makes cyanide, sufforin and morbusine stop the breathing and the heart.
        Poison("cyanide_poisoning", NtIds.CyanidePoisoning, lethal: true),
        Poison("sufforin_poisoning", NtIds.SufforinPoisoning, lethal: true),
        Poison("morbusine_poisoning", NtIds.MorbusinePoisoning, lethal: true),
        Poison("deliriumine_poisoning", NtIds.DeliriuminePoisoning, lethal: false),
        new("radiation_sickness", Tier.O, [BodySite.Body], [NtIds.RadiationSickness], (ctx, _) => ctx.Patient.Body(NtIds.RadiationSickness) switch
        {
            >= 100 => 0.6f,
            >= 25 => 0.3f,
            _ => 0,
        }),
        // NTCS Bot Logistics: heart attack (NT damages the heart while it lasts). Only streptokinase removes it (−100, also the transfusion shock).
        new("heart_attack", Tier.C, [BodySite.Body], [NtIds.HeartAttack], (ctx, _) => ctx.Patient.Body(NtIds.HeartAttack) >= 1 ? 0.85f : 0),
        new("transfusion_shock", Tier.C, [BodySite.Body], [NtIds.HemotransfusionShock], (ctx, _) => ctx.Patient.Body(NtIds.HemotransfusionShock) >= 5 ? 0.6f : 0),
        // Grows on its own (+0.05/s) and leads to gangrene, neurological and organ damage.
        new("sepsis", Tier.C, [BodySite.Body], [NtIds.Sepsis], (ctx, _) => ctx.Patient.Body(NtIds.Sepsis) switch
        {
            >= 40 => 0.6f,
            >= 10 => 0.4f,
            _ => 0,
        }),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        // Success: husk −100; failure: −60. On a patient without husk it damages organs: the condition only exists with the infection.
        Cure("calyxanide", "husk_infection", NtIds.Calyxanide, NtIds.HuskInfection, requiredSkill: 22, failureHarm: 0.1f, redose: 30),
        // Success and failure reduce the poison equally: no failure harm.
        Cure("cyanide_antidote", "cyanide_poisoning", NtIds.CyanideAntidote, NtIds.CyanidePoisoning, requiredSkill: 26, failureHarm: 0, redose: 15),
        Cure("sufforin_antidote", "sufforin_poisoning", NtIds.SufforinAntidote, NtIds.SufforinPoisoning, requiredSkill: 24, failureHarm: 0, redose: 15),
        Cure("morbusine_antidote", "morbusine_poisoning", NtIds.MorbusineAntidote, NtIds.MorbusinePoisoning, requiredSkill: 20, failureHarm: 0, redose: 15),
        Cure("deliriumine_antidote", "deliriumine_poisoning", NtIds.DeliriumineAntidote, NtIds.DeliriuminePoisoning, requiredSkill: 25, failureHarm: 0, redose: 15),
        // Success: radiation −100; failure: −25.
        Cure("antirad", "radiation_sickness", NtIds.AntiRad, NtIds.RadiationSickness, requiredSkill: 35, failureHarm: 0.05f, redose: 30),
        new()
        {
            // NT: heartattack −100 and hemotransfusionshock −100, afstreptokinase +50 (blood stops clotting); with a stroke present it worsens
            // the stroke (+5) and the brain (+10), so never then; nor with heavy bleeding it would keep open.
            Id = "streptokinase", Treats = ["heart_attack", "transfusion_shock"], ItemIds = [NtIds.Streptokinase],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 30, Benefit = 0.9f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = 60,
            RequiredAfflictionIds = [NtIds.HeartAttack, NtIds.HemotransfusionShock, NtIds.AfStreptokinase, NtIds.Stroke, NtIds.InternalBleeding, NtIds.ArterialCut],
            // «NT Cardiology»: a bleeding head; and an infarct it calls irreversible, where the dose is only wasted.
            Blocker = ctx => ChronicPack.HeadBleeds(ctx.Patient) ? "bleeding in the head: streptokinase would kill"
                : ChronicPack.Lost(ctx.Patient) && ctx.Patient.Max(NtIds.HemotransfusionShock) < 5 ? "irreversible: only a new heart helps"
                : ctx.Patient.Max(NtIds.Stroke) > 0 ? "stroke: streptokinase would worsen it"
                : ctx.Patient.Max(NtIds.InternalBleeding) >= 10 || ctx.Patient.Max(NtIds.ArterialCut) > 0 ? "heavy bleeding: streptokinase stops clotting"
                : ctx.Patient.Body(NtIds.AfStreptokinase) > 10 ? "streptokinase still acting" : null,
            Evidence = e => e.After.Body(NtIds.AfStreptokinase) > e.Before.Body(NtIds.AfStreptokinase) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // XML only in NT: afantibiotics +5/s for 10 s (+3 on failure); with it present, sepsis drops 1/s, but kidney and liver suffer
            // (+0.175/s): one dose at a time, never with the previous one acting.
            Id = "antibiotics", Treats = ["sepsis"], ItemIds = [NtIds.Antibiotics],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 25, Benefit = 0.8f, FailureHarm = 0,
            ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 60, NeedsModProcessing = true,
            RequiredAfflictionIds = [NtIds.Sepsis, NtIds.AfAntibiotics],
            Blocker = ctx => ctx.Patient.Body(NtIds.AfAntibiotics) > 10 ? "antibiotic still acting" : null,
            Evidence = e => e.After.Body(NtIds.AfAntibiotics) > e.Before.Body(NtIds.AfAntibiotics) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];

    private static ConditionDef Poison(string id, string affliction, bool lethal) =>
        new(id, Tier.C, [BodySite.Body], [affliction], (ctx, _) => ctx.Patient.Body(affliction) switch
        {
            >= 50 => lethal ? 0.9f : 0.6f,
            >= 5 => lethal ? 0.6f : 0.4f,
            _ => 0,
        });

    // XML only: the item reduces the affliction directly, with no mod handler.
    private static InterventionDef Cure(string id, string treats, string item, string affliction, float requiredSkill, float failureHarm, float redose) => new()
    {
        Id = id, Treats = [treats], ItemIds = [item],
        Formula = SkillFormula.VanillaXml, RequiredSkill = requiredSkill, Benefit = 0.9f, FailureHarm = failureHarm, ApplySeconds = 2, RedoseSeconds = redose,
        RequiredAfflictionIds = [affliction],
        Evidence = e => e.After.Body(affliction) < e.Before.Body(affliction) ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };
}
