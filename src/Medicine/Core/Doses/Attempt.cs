namespace NtcsBotAi.Core;

/// <summary>
/// Execution axis of an attempt (ADR-0007): recorded before applying; confirmed by evidence;
/// failure observed; or uncertain (no evidence within the deadline).
/// </summary>
public enum ExecutionState { Recorded, Triggered, ExecutionFailed, Uncertain }

/// <summary>An application of an intervention on a patient. Time in game seconds.</summary>
public sealed class Attempt
{
    public required long Id { get; init; }
    public required int PatientId { get; init; }
    public required int MedicId { get; init; }
    public required string InterventionId { get; init; }
    public required BodySite Site { get; init; }

    /// <summary>Delivery over time (e.g. saline); 0 = instantaneous.</summary>
    public required float DeliverySeconds { get; init; }

    /// <summary>Update interval of the medical mod; delivery only ends after one more of its cycles.</summary>
    public required float UpdateIntervalSeconds { get; init; }

    public required double RecordedAt { get; init; }
    public ExecutionState State { get; internal set; } = ExecutionState.Recorded;
    public double? TriggeredAt { get; internal set; }
    public double DeliveryEndsAt { get; internal set; }
}
