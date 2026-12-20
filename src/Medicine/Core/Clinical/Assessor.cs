namespace NtcsBotAi.Core;

/// <summary>
/// Assesses a patient against a profile's conditions (03 §2.5). Takes the conditions, not the catalog,
/// to avoid creating a Clinical → Treatment cycle.
/// </summary>
public static class Assessor
{
    private const float ImmediateThreat = 0.8f;
    private const float UrgentThreat = 0.5f;

    public static Assessment Assess(PatientSnapshot snapshot, IReadOnlyList<ConditionDef> conditions, double? lastArrestAt,
        Func<PatientSnapshot, Prognosis>? prognose = null, Func<PatientSnapshot, bool>? suspended = null)
    {
        if (!snapshot.Vitals.Alive || suspended?.Invoke(snapshot) == true) return new Assessment(snapshot, [], 0, TriageCategory.None);
        var context = new ClinicalContext(snapshot, lastArrestAt);
        var findings = conditions
            .SelectMany(c => c.Sites.Select(site => new Finding(c.Id, c.Tier, site, c.Threat(context, site))))
            .Where(f => f.Threat > 0)
            .OrderBy(f => f.Tier)
            .ThenByDescending(f => f.Threat)
            .ToList();
        var maxThreat = findings.Count == 0 ? 0 : findings.Max(f => f.Threat);
        return new Assessment(snapshot, findings, maxThreat, Categorize(findings, maxThreat), prognose?.Invoke(snapshot));
    }

    /// <summary>Triage category of a set of findings (03 §2.5); also used by dispatch without the findings held back (ADR-0022).</summary>
    public static TriageCategory Categorize(IReadOnlyList<Finding> findings, float maxThreat) =>
        maxThreat >= ImmediateThreat ? TriageCategory.Immediate
        : maxThreat >= UrgentThreat ? TriageCategory.Urgent
        // A finding of M, A, R or C below 0.5 is also Delayed: otherwise a light bleed would never be treated.
        : findings.Any(f => f.Tier is Tier.O or Tier.D or Tier.M or Tier.A or Tier.R or Tier.C) ? TriageCategory.Delayed
        : findings.Any(f => f.Tier is Tier.K or Tier.X) ? TriageCategory.Minor
        : TriageCategory.None;
}
