namespace NtcsBotAi.Core;

/// <summary>
/// Dose history per patient (ADR-0007): prevents a double dose, including when it is unknown whether the previous one took,
/// and counts recent failures and consecutive uncertainties (mod liveness).
/// </summary>
public sealed class DoseHistory
{
    /// <summary>An uncertainty protects for at least this long, even with no delivery or redose.</summary>
    private const double MinUncertainLockSeconds = 30;

    private readonly List<Attempt> attempts = [];
    private long nextId = 1;

    /// <summary>Records the attempt immediately before applying.</summary>
    public Attempt Record(int patientId, int medicId, string interventionId, BodySite site, float deliverySeconds, float updateIntervalSeconds, double now)
    {
        var attempt = new Attempt
        {
            Id = nextId++, PatientId = patientId, MedicId = medicId, InterventionId = interventionId, Site = site,
            DeliverySeconds = deliverySeconds, UpdateIntervalSeconds = updateIntervalSeconds, RecordedAt = now,
        };
        attempts.Add(attempt);
        return attempt;
    }

    /// <summary>Evidence confirmed the execution; the exposure lasts the delivery plus one mod cycle.</summary>
    public void MarkTriggered(long id, double now)
    {
        if (Find(id) is not { } attempt) return;
        attempt.State = ExecutionState.Triggered;
        attempt.TriggeredAt = now;
        attempt.DeliveryEndsAt = now + attempt.DeliverySeconds + attempt.UpdateIntervalSeconds;
    }

    public void MarkFailed(long id, double now)
    {
        if (Find(id) is { } attempt) attempt.State = ExecutionState.ExecutionFailed;
    }

    /// <summary>Attempts still without evidence after the deadline become uncertain.</summary>
    public ExecutionState? StateOf(long id) => Find(id)?.State;

    public void ExpireUnresolved(double now, float executionBoundSeconds)
    {
        foreach (var attempt in attempts)
            if (attempt.State == ExecutionState.Recorded && now - attempt.RecordedAt > executionBoundSeconds)
                attempt.State = ExecutionState.Uncertain;
    }

    /// <summary>A dose of the intervention may still be acting on the patient (recorded without a response, or being delivered).</summary>
    public bool ExposurePending(int patientId, string interventionId, double now) =>
        attempts.Any(a => a.PatientId == patientId && a.InterventionId == interventionId && Pending(a, now));

    /// <summary>
    /// Locks out a redose at the site: pending exposure, confirmed within the redose window, or uncertain until
    /// RecordedAt + max(redose, delivery + 2 mod cycles, 30 s). An unknown trigger time never removes the protection.
    /// </summary>
    public bool IsLockedOut(int patientId, string interventionId, BodySite site, float redoseSeconds, double now) =>
        attempts.Any(a => a.PatientId == patientId && a.InterventionId == interventionId && a.Site == site && (
            Pending(a, now)
            || a.State == ExecutionState.Triggered && now - a.TriggeredAt < redoseSeconds
            || a.State == ExecutionState.Uncertain
                && now < a.RecordedAt + Math.Max(Math.Max(redoseSeconds, a.DeliverySeconds + 2 * a.UpdateIntervalSeconds), MinUncertainLockSeconds)));

    public int RecentFailures(int patientId, string interventionId, BodySite site, double now, double window) =>
        attempts.Count(a => a.PatientId == patientId && a.InterventionId == interventionId && a.Site == site
            && a.State == ExecutionState.ExecutionFailed && now - a.RecordedAt <= window);

    public IReadOnlyList<Attempt> For(int patientId) => attempts.Where(a => a.PatientId == patientId).ToList();

    /// <summary>
    /// Distinct patients in the most recent run of uncertain attempts, counting only the interventions accepted by the
    /// filter (those that depend on the mod's handler). A response from the mod (confirmation or failure) resets the run.
    /// </summary>
    public int ConsecutiveUncertainPatients(Func<string, bool> countsForLiveness)
    {
        var patients = new HashSet<int>();
        for (var i = attempts.Count - 1; i >= 0; i--)
        {
            var attempt = attempts[i];
            if (!countsForLiveness(attempt.InterventionId) || attempt.State == ExecutionState.Recorded) continue;
            if (attempt.State != ExecutionState.Uncertain) break;
            patients.Add(attempt.PatientId);
        }
        return patients.Count;
    }

    private Attempt? Find(long id) => attempts.Find(a => a.Id == id);

    private static bool Pending(Attempt a, double now) =>
        a.State == ExecutionState.Recorded || a.State == ExecutionState.Triggered && now < a.DeliveryEndsAt;
}
