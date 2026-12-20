namespace NtcsBotAi.Core;

public enum FailureKind { UnreachablePatient, UnreachableItem, ExpiredAssignment, NothingActionable, FailedProcedure }

/// <summary>Key of a remembered failure: the kind and the ids (and, if needed, a name) that scope it.</summary>
public readonly record struct FailureKey(FailureKind Kind, int A, int B, string? Tag = null);

/// <summary>
/// Failures remembered for a while, with scope (02 §6.5). Intervention failures are not kept here:
/// their backoff comes from the dose history.
/// </summary>
public sealed class FailureMemory
{
    /// <summary>Validity used for reach and expiry failures.</summary>
    public const double TtlSeconds = 30;

    /// <summary>Validity of a transient veto (patient fleeing or in combat, hostile nearby): worth trying again soon.</summary>
    public const double TransientTtlSeconds = 5;

    /// <summary>Wait before the medic reassesses a patient on whom there was nothing actionable.</summary>
    public const double NothingActionableTtlSeconds = 10;

    /// <summary>A procedure that closed without curing or could not continue: does not restart on the same patient for this long.</summary>
    public const double ProcedureTtlSeconds = 120;

    /// <summary>Until the end of the round (the memory is per round): for what would not change on repeating, such as the mod not curing through a given path.</summary>
    public const double ForTheRound = double.PositiveInfinity;

    private readonly Dictionary<FailureKey, double> expiresAt = new();

    /// <summary>The medic cannot reach the patient: read by the objective's target and by dispatch (excludes the pair).</summary>
    public static FailureKey Unreachable(int medicId, int patientId) => new(FailureKind.UnreachablePatient, medicId, patientId);

    /// <summary>The medic cannot reach the item: the item disappears from the options of that medic only.</summary>
    public static FailureKey UnreachableItem(int medicId, int itemEntityId) => new(FailureKind.UnreachableItem, medicId, itemEntityId);

    /// <summary>The pair expired by "no progress", "grace expired" or "ceiling": dispatch penalizes it.</summary>
    public static FailureKey Expired(int medicId, int patientId) => new(FailureKind.ExpiredAssignment, medicId, patientId);

    /// <summary>
    /// The medic arrived and there was nothing they could do (no item, lockouts): dispatch excludes the pair for a while,
    /// instead of reopening the care every second.
    /// </summary>
    public static FailureKey NothingActionable(int medicId, int patientId) => new(FailureKind.NothingActionable, medicId, patientId);

    /// <summary>The procedure failed on the patient (B), with any surgeon: selection refuses it for a while.</summary>
    public static FailureKey FailedProcedure(int patientId, string procedureId) => new(FailureKind.FailedProcedure, 0, patientId, procedureId);

    public void Remember(FailureKey key, double now, double ttlSeconds) => expiresAt[key] = now + ttlSeconds;

    public bool Has(FailureKey key, double now)
    {
        if (!expiresAt.TryGetValue(key, out var until)) return false;
        if (now < until) return true;
        expiresAt.Remove(key);
        return false;
    }

    public void Forget(FailureKey key) => expiresAt.Remove(key);

    /// <summary>Forgets the failures of a kind for a patient (B), from all medics: the patient changed.</summary>
    public void ForgetPatient(FailureKind kind, int patientId)
    {
        foreach (var key in expiresAt.Keys.Where(k => k.Kind == kind && k.B == patientId).ToList()) expiresAt.Remove(key);
    }
}
