namespace NtcsBotAi.Core;

/// <summary>Assessment of a patient: findings (by group, then descending threat), maximum threat and triage category.</summary>
public sealed record Assessment(PatientSnapshot Snapshot, IReadOnlyList<Finding> Findings, float MaxThreat, TriageCategory Category, Prognosis? Prognosis = null);
