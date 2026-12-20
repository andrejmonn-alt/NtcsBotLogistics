namespace NtcsBotAi.Core;

/// <summary>What a condition's assessment can see: the patient and when the last cardiac arrest was.</summary>
public readonly record struct ClinicalContext(PatientSnapshot Patient, double? LastArrestAt);

/// <summary>
/// Clinical condition of a profile: where it occurs, which of the mod's afflictions it reads, and the threat at a site (0 = absent, up to 1).
/// </summary>
public sealed record ConditionDef(string Id, Tier Tier, BodySite[] Sites, string[] RequiredAfflictionIds, Func<ClinicalContext, BodySite, float> Threat)
{
    /// <summary>
    /// Focus (03 §4): while there is a finding of this condition, only the interventions that treat it and those for immediate
    /// massive hemorrhage compete; the rest wait (e.g. arrest, where only reversing the circulation changes the outcome).
    /// </summary>
    public bool Focus { get; init; }
}
