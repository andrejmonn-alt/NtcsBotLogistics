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
            // XML only in NT: afantibiotics +5/s for 10 s (+3 on failure); with it present, sepsis drops 1/s, but kidney and liver suffer
            // (+0.175/s): one dose at a time, never with the previous one acting.
            // NTCS Bot Logistics: also the infected abdominal cavity up to 20% — NT lets it recede (0.8/s) only under antibiotics and only that far.
            Id = "antibiotics", Treats = ["sepsis", "infected_cavity_mild"], ItemIds = [NtIds.Antibiotics],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 25, Benefit = 0.8f, FailureHarm = 0,
            ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 60, NeedsModProcessing = true,
            RequiredAfflictionIds = [NtIds.Sepsis, NtIds.AfAntibiotics, NtIds.InfectedCavity],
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
