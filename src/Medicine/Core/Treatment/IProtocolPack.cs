namespace NtcsBotAi.Core;

/// <summary>A protocol pack for one domain (hemorrhage, circulation...): conditions and interventions.</summary>
public interface IProtocolPack
{
    string Id { get; }
    IReadOnlyList<ConditionDef> Conditions { get; }
    IReadOnlyList<InterventionDef> Interventions { get; }

    /// <summary>Surgeries of the pack (surgery design §7.1).</summary>
    IReadOnlyList<ProcedureDef> Procedures => [];

    /// <summary>Surgical-stage afflictions: a site with any of them is in surgery, and first aid stays away from it.</summary>
    IReadOnlyList<string> SurgicalStageIds => [];

    /// <summary>Self-limiting conditions of the pack (ADR-0022): observed instead of treated while inside their safe envelope.</summary>
    IReadOnlyList<ObservationRule> Observations => [];
}
