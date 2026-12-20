namespace NtcsBotAi.Core;

/// <summary>What an observation rule sees at one reading (ADR-0022).</summary>
/// <param name="Previous">The patient's previous reading, for trends (a bleed that rises is not clotting); <c>null</c> on the first reading.</param>
/// <param name="IsPlayer">The patient is a real player: some rules are stricter for them.</param>
/// <param name="Episodes">Positive readings of a tracked affliction within the last given seconds (e.g. pain episodes).</param>
public readonly record struct ObservationContext(PatientSnapshot Patient, PatientSnapshot? Previous, bool IsPlayer, Func<string, double, int> Episodes);

/// <summary>
/// One reading against a rule. <c>Enter</c>: every entry check passes, so an observation may start (or go on while pending). <c>Stay</c>: the
/// looser checks pass, so a confirmed observation goes on. The gap between the two is the hysteresis (enter below A, leave above B &gt; A).
/// <c>Reason</c> describes the finding for the trace and <c>ntcsbotai patient</c>; <c>Failure</c> is the first check that failed (stay before
/// enter), the reason an observation ends.
/// </summary>
public readonly record struct ObservationVerdict(bool Enter, bool Stay, string Reason, string? Failure = null)
{
    /// <summary>Verdict from the first failed entry and stay checks (<c>null</c> = passed).</summary>
    public static ObservationVerdict From(string reason, string? enterFailure, string? stayFailure) =>
        new(enterFailure is null, stayFailure is null, reason, stayFailure ?? enterFailure);
}

/// <summary>
/// A self-limiting condition (ADR-0022): inside its safe envelope the finding heals on its own, so it is observed instead of treated, unless an
/// optional treatment pays off. Outside the envelope, or when a reading is unknown, the usual selection runs.
/// </summary>
public sealed record ObservationRule
{
    public required string ConditionId { get; init; }

    public required Func<ObservationContext, BodySite, ObservationVerdict> Check { get; init; }

    /// <summary>Seconds to recover without and with treatment; <c>null</c> = no estimate, so no optional treatment pays off.</summary>
    public Func<ObservationContext, BodySite, (float Untreated, float Treated)?> Recovery { get; init; } = (_, _) => null;

    /// <summary>Afflictions whose positive readings the board counts for <see cref="ObservationContext.Episodes"/>.</summary>
    public string[] TrackedEpisodes { get; init; } = [];

    /// <summary>Afflictions the rule reads: missing content disables it, like a condition.</summary>
    public required string[] RequiredAfflictionIds { get; init; }

    /// <summary>Key of the line a medic says to a real player once the observation is confirmed; <c>null</c> = no line.</summary>
    public string? PlayerNotice { get; init; }
}

public enum ObservationStatus
{
    /// <summary>The entry checks hold but not yet for <see cref="ObservationBoard.StabilitySeconds"/>: the treatment waits.</summary>
    Pending,

    /// <summary>Confirmed: the finding is left to heal on its own.</summary>
    Observing,
}

/// <summary>A finding the board holds back. <c>SavedSeconds</c>: recovery time a treatment would save (0 = none or unknown).</summary>
public sealed record ObservationState(string ConditionId, BodySite Site, ObservationStatus Status, double Since, string Reason, float SavedSeconds);

public enum ObservationEvent { Started, Confirmed, Ended }

/// <summary>A transition reported by <see cref="ObservationBoard.Update"/>, for the trace, the player notice and the dispatch wake-up.</summary>
/// <param name="WasObserving">For <see cref="ObservationEvent.Ended"/>: the observation had been confirmed (not only pending).</param>
public readonly record struct ObservationChange(ObservationEvent Event, string ConditionId, BodySite Site, string Reason, bool WasObserving = false);

/// <summary>
/// Findings held back per patient (ADR-0022), updated on every reading. A finding enters as pending when every entry check holds, is confirmed
/// after <see cref="StabilitySeconds"/> of checks held without a break, and leaves as soon as a check fails (pending) or a stay check fails
/// (observing). Findings that disappear leave quietly. Time in game seconds, always passed as a parameter.
/// </summary>
public sealed class ObservationBoard
{
    /// <summary>How long the entry checks must hold before a finding is observed.</summary>
    public const double StabilitySeconds = 10;

    private const double EpisodeMemorySeconds = 60;

    /// <summary>Positive readings closer than this are one episode (the same flare read twice).</summary>
    private const double EpisodeMergeSeconds = 1;

    private readonly Dictionary<int, Dictionary<(string ConditionId, BodySite Site), ObservationState>> states = new();
    private readonly Dictionary<(int PatientId, string AfflictionId), List<double>> episodes = new();

    private static readonly IReadOnlyDictionary<(string ConditionId, BodySite Site), ObservationState> None =
        new Dictionary<(string ConditionId, BodySite Site), ObservationState>();

    /// <summary>Applies the rules to a new assessment; returns the transitions.</summary>
    /// <param name="previous">The reading before <paramref name="assessment"/>, for trends.</param>
    public IReadOnlyList<ObservationChange> Update(Assessment assessment, PatientSnapshot? previous, bool isPlayer, IReadOnlyList<ObservationRule> rules, double now)
    {
        var patient = assessment.Snapshot;
        var id = patient.PatientId;
        RecordEpisodes(patient, rules, now);
        states.TryGetValue(id, out var current);
        var next = new Dictionary<(string ConditionId, BodySite Site), ObservationState>();
        var changes = new List<ObservationChange>();
        var context = new ObservationContext(patient, previous, isPlayer, (affliction, seconds) => CountEpisodes(id, affliction, now, seconds));
        foreach (var finding in assessment.Findings)
        {
            if (rules.FirstOrDefault(r => r.ConditionId == finding.ConditionId) is not { } rule) continue;
            var key = (finding.ConditionId, finding.Site);
            var was = current?.GetValueOrDefault(key);
            var verdict = rule.Check(context, finding.Site);
            var saved = rule.Recovery(context, finding.Site) is { } recovery ? Math.Max(0, recovery.Untreated - recovery.Treated) : 0f;
            var state = was switch
            {
                { Status: ObservationStatus.Observing } when verdict.Stay => was with { Reason = verdict.Reason, SavedSeconds = saved },
                { Status: ObservationStatus.Pending } when verdict.Enter => now - was.Since >= StabilitySeconds
                    ? was with { Status = ObservationStatus.Observing, Since = now, Reason = verdict.Reason, SavedSeconds = saved }
                    : was with { Reason = verdict.Reason, SavedSeconds = saved },
                null when verdict.Enter => new ObservationState(finding.ConditionId, finding.Site, ObservationStatus.Pending, now, verdict.Reason, saved),
                _ => null,
            };
            if (state is not null) next[key] = state;
            if (was is null && state is not null) changes.Add(new ObservationChange(ObservationEvent.Started, finding.ConditionId, finding.Site, verdict.Reason));
            else if (was is { Status: ObservationStatus.Pending } && state is { Status: ObservationStatus.Observing })
                changes.Add(new ObservationChange(ObservationEvent.Confirmed, finding.ConditionId, finding.Site, verdict.Reason));
            else if (was is not null && state is null)
                changes.Add(new ObservationChange(ObservationEvent.Ended, finding.ConditionId, finding.Site, verdict.Failure ?? verdict.Reason,
                    was.Status == ObservationStatus.Observing));
        }
        if (current is not null)
            foreach (var (key, was) in current)
                if (!next.ContainsKey(key) && !assessment.Findings.Any(f => f.ConditionId == key.ConditionId && f.Site == key.Site))
                    changes.Add(new ObservationChange(ObservationEvent.Ended, key.ConditionId, key.Site, "resolved", was.Status == ObservationStatus.Observing));
        if (next.Count == 0) states.Remove(id);
        else states[id] = next;
        return changes;
    }

    /// <summary>The patient's findings held back (empty when none).</summary>
    public IReadOnlyDictionary<(string ConditionId, BodySite Site), ObservationState> Of(int patientId) =>
        states.TryGetValue(patientId, out var patient) ? patient : None;

    /// <summary>Drops the patient's observations and episodes (conservation turned off, patient gone).</summary>
    public void Forget(int patientId)
    {
        states.Remove(patientId);
        foreach (var key in episodes.Keys.Where(k => k.PatientId == patientId).ToList()) episodes.Remove(key);
    }

    public void Clear()
    {
        states.Clear();
        episodes.Clear();
    }

    private void RecordEpisodes(PatientSnapshot patient, IReadOnlyList<ObservationRule> rules, double now)
    {
        foreach (var affliction in rules.SelectMany(r => r.TrackedEpisodes).Distinct())
        {
            var key = (patient.PatientId, affliction);
            if (!episodes.TryGetValue(key, out var times)) episodes[key] = times = [];
            times.RemoveAll(t => now - t > EpisodeMemorySeconds);
            if (patient.Max(affliction) > 0 && (times.Count == 0 || now - times[^1] >= EpisodeMergeSeconds)) times.Add(now);
        }
    }

    private int CountEpisodes(int patientId, string affliction, double now, double seconds) =>
        episodes.TryGetValue((patientId, affliction), out var times) ? times.Count(t => now - t <= seconds) : 0;
}
