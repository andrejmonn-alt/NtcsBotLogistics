namespace NtcsBotAi.Core;

/// <summary>
/// Ownership of patients: at most one medic per patient, with a mandate that expires (02 §6.1).
/// Time in game seconds, always passed as a parameter.
/// </summary>
public sealed class Ownership
{
    /// <summary>Active with no new milestone for longer than this → "no progress".</summary>
    public const double ProgressTimeoutSeconds = 20;

    /// <summary>Suspended for longer than this → "grace expired" (absolute deadline).</summary>
    public const double SuspendGraceSeconds = 10;

    /// <summary>Mandate with no <c>Triggered</c> attempt for longer than this → "ceiling".</summary>
    public const double TenureWithoutTriggerSeconds = 60;

    private sealed class Mandate(AssignmentKey key, double now)
    {
        public AssignmentKey Key { get; } = key;
        public bool Suspended;
        public double LastProgress = now;
        public double SuspendedAt;
        public double TenureStart = now;
        public readonly HashSet<string> Milestones = [];
    }

    private readonly Dictionary<int, Mandate> byPatient = new();

    /// <summary>
    /// Fails if another medic is the owner. If the pair already owns (objective rebuild), returns true
    /// and preserves the mandate and the milestones.
    /// </summary>
    public bool TryAcquire(AssignmentKey key, double now)
    {
        if (byPatient.TryGetValue(key.PatientId, out var mandate)) return mandate.Key == key;
        byPatient[key.PatientId] = new Mandate(key, now);
        return true;
    }

    /// <summary>Renews progress only with a new milestone in this mandate; ignored if suspended.</summary>
    public void ReportProgress(AssignmentKey key, string milestone, double now)
    {
        if (Active(key) is { } mandate && mandate.Milestones.Add(milestone)) mandate.LastProgress = now;
    }

    /// <summary>A <c>Triggered</c> attempt renews the mandate's progress and ceiling.</summary>
    public void ReportTriggered(AssignmentKey key, double now)
    {
        if (Active(key) is not { } mandate) return;
        mandate.LastProgress = now;
        mandate.TenureStart = now;
    }

    /// <summary>Legitimate wait by the owner (player watching the surgery, anesthesia taking effect): renews progress and ceiling.</summary>
    public void KeepAlive(AssignmentKey key, double now)
    {
        if (Active(key) is not { } mandate) return;
        mandate.LastProgress = now;
        mandate.TenureStart = now;
    }

    public void Suspend(AssignmentKey key, double now)
    {
        if (Active(key) is not { } mandate) return;
        mandate.Suspended = true;
        mandate.SuspendedAt = now;
    }

    /// <summary>Becomes active again; the progress clock restarts.</summary>
    public void Resume(AssignmentKey key, double now)
    {
        if (!IsOwner(key)) return;
        var mandate = byPatient[key.PatientId];
        if (!mandate.Suspended) return;
        mandate.Suspended = false;
        mandate.LastProgress = now;
    }

    public void Release(AssignmentKey key)
    {
        if (IsOwner(key)) byPatient.Remove(key.PatientId);
    }

    public bool IsOwner(AssignmentKey key) => byPatient.TryGetValue(key.PatientId, out var mandate) && mandate.Key == key;

    /// <summary>Current mandates (for diagnostics).</summary>
    public IEnumerable<(AssignmentKey Key, bool Suspended)> Mandates => byPatient.Values.Select(m => (m.Key, m.Suspended));

    /// <summary>Id of the medic who owns the patient, or <c>null</c>.</summary>
    public int? OwnerOf(int patientId) => byPatient.TryGetValue(patientId, out var mandate) ? mandate.Key.MedicId : null;

    /// <summary>
    /// Releases the expired mandates and returns each with the highest-precedence reason:
    /// "incapable" → "no progress" → "grace expired" → "ceiling" → "completed".
    /// </summary>
    public IReadOnlyList<(AssignmentKey Key, string Reason)> Expire(double now, Func<int, bool> medicCanAct, Func<AssignmentKey, bool> stillNeeded)
    {
        var expired = new List<(AssignmentKey, string)>();
        foreach (var mandate in byPatient.Values)
        {
            var reason =
                !medicCanAct(mandate.Key.MedicId) ? "incapable" :
                !mandate.Suspended && now - mandate.LastProgress > ProgressTimeoutSeconds ? "no progress" :
                mandate.Suspended && now - mandate.SuspendedAt > SuspendGraceSeconds ? "grace expired" :
                now - mandate.TenureStart > TenureWithoutTriggerSeconds ? "ceiling" :
                !stillNeeded(mandate.Key) ? "completed" :
                null;
            if (reason is not null) expired.Add((mandate.Key, reason));
        }
        foreach (var (key, _) in expired) byPatient.Remove(key.PatientId);
        return expired;
    }

    private Mandate? Active(AssignmentKey key) =>
        byPatient.TryGetValue(key.PatientId, out var mandate) && mandate.Key == key && !mandate.Suspended ? mandate : null;
}
