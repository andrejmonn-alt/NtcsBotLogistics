namespace NtcsBotAi.Core;

/// <summary>Clinical group of a condition; gives the threat weight in selection (03 §3).</summary>
public enum Tier { M, A, R, C, D, O, K, X }

/// <summary>Triage category of the patient, from mildest to most severe.</summary>
public enum TriageCategory { None, Minor, Delayed, Urgent, Immediate }
