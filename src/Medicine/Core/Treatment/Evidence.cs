namespace NtcsBotAi.Core;

/// <summary>What the evidence says about an application: nothing yet, effect confirmed, or failure observed.</summary>
public enum ExecutionSignal { None, Triggered, Failed }

/// <summary>Readings before and after the application, at the treated site, for the intervention's evidence.</summary>
public readonly record struct EvidenceInput(PatientSnapshot Before, PatientSnapshot After, BodySite Site, bool ItemConsumed, float BatteryDrop);
