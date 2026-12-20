namespace NtcsBotAi.Core;

/// <summary>Medic × patient pair: the key of ownership, reservations and failure memory.</summary>
public readonly record struct AssignmentKey(int MedicId, int PatientId);
