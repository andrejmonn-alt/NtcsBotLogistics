namespace NtcsBotAi.Core;

/// <summary>
/// Chooses the next treatment (03 §4): hard filters, highest threat band with a viable candidate,
/// score within the band, hysteresis and a deterministic tiebreak.
/// </summary>
public static class TreatmentSelector
{
    /// <summary>The current candidate is only replaced by another whose score is above this times its own.</summary>
    public const float SwitchMargin = 1.25f;

    /// <summary>Maximum accepted risk: (1 − P) × failure harm.</summary>
    public const float RiskLimit = 0.05f;

    public const float ImmediateThreat = 0.8f;
    private const float UrgentThreat = 0.5f;
    private const int MaxRecentFailures = 2;

    /// <summary>An option blocked only by a redose window that opens within this long: worth waiting for it.</summary>
    public const double SoonSeconds = 3;

    /// <summary>Waiting only pays off if the best option now needs more than this to reach the hand (going to the cabinet).</summary>
    public const float MaxDetourSeconds = 3;

    /// <summary>A bleed with an effective dressing less than this long ago counts as covered: the others come first.</summary>
    public const double CoverSeconds = 15;

    /// <summary>Seconds to load the required content into the item (e.g. the tank into the BVM), on top of fetching it.</summary>
    public const float LoadSeconds = 2;
    private const double RecentFailureWindowSeconds = 60;

    /// <param name="allowWait">False after waiting too many times in a row: proceeds with the best available option.</param>
    /// <param name="conservation">Supply conservation (ADR-0022); <c>null</c> = off, the selection is exactly the unconserved one.</param>
    public static Selection Select(Assessment a, MedicProfile m, IReadOnlyList<ItemOption> items, DoseHistory h, double now, Candidate? current, Catalog catalog,
        bool allowWait = true, ConservationInput? conservation = null)
    {
        var rejected = new List<(string Id, string Reason)>();
        var viable = new List<Candidate>();
        var waiting = new List<Candidate>();
        // Focus (e.g. arrest): only those that treat the focus finding and immediate massive hemorrhage compete; the rest wait.
        var focus = a.Findings.Where(f => catalog.Conditions.Any(c => c.Id == f.ConditionId && c.Focus)).Select(f => f.ConditionId).ToHashSet();
        bool Competes(Finding f) => focus.Count == 0 || focus.Contains(f.ConditionId) || f.Tier == Tier.M && f.Threat >= ImmediateThreat;
        // Non-medic rescuing another: only findings that threaten life; the rest are left to the medic.
        foreach (var finding in a.Findings.Where(f => (!m.LifeSavingOnly || f.Threat >= ImmediateThreat) && Competes(f)))
            foreach (var def in catalog.Interventions.Where(i => i.Treats.Contains(finding.ConditionId)))
                Evaluate(def, finding, a, m, items, h, now, viable, waiting, rejected, catalog, current, conservation);

        // A group X finding, or one that only surgery treats, is not treated here: it becomes an escalation notice (03 §10).
        // NTCS Bot Logistics: the notice names what needs the surgeon, so the trace shows why no dressing was chosen.
        var surgical = a.Findings.Where(f => f.Tier == Tier.X || SurgeryOnly(f, catalog)).Select(f => f.ConditionId).Distinct().ToList();
        var escalation = surgical.Count > 0 ? $"needs surgery ({string.Join(", ", surgical)})" : null;
        if (viable.Count == 0 && waiting.Count == 0) return new Selection(null, [], rejected, escalation);

        // A bleed, or immediate threat, just treated drops to the lowest band for a few seconds: each site gets its first
        // dressing before a second one in the same place (in game, the right leg kept bleeding while the left got a suture), and each
        // immediate threat gets its first action before another repeats (the BVM, every 2 s, delayed the fibrillation shock).
        var covered = Covered(a, h, now, catalog);
        bool IsCovered(Candidate c) => covered.Contains((c.Finding.ConditionId, c.Finding.Site));
        // A covered bleed drops a band; a covered immediate threat stays in its band and only goes to the back of the queue (never behind an
        // urgent or operational finding, nor does it take the rescuer far away).
        int EffectiveBand(Candidate c) => c.Finding.Tier == Tier.M && IsCovered(c) ? 0 : Band(c.Finding.Threat);
        var band = viable.Count == 0 ? -1 : viable.Max(EffectiveBand);
        var ranked = viable.Where(c => EffectiveBand(c) == band).OrderBy(c => IsCovered(c) ? 1 : 0).ThenBy(c => c, Ranking).ToList();
        var chosen = ranked.Count == 0 ? null : Hysteresis(ranked, current, band, EffectiveBand);

        // Short wait: a better option leaves the redose window in seconds, and the best now requires going to the cabinet (or there
        // is none). Staying is better than leaving the patient; e.g. ventilating respiratory arrest every 2 s.
        var soon = waiting.OrderByDescending(EffectiveBand).ThenBy(c => c, Ranking).FirstOrDefault();
        if (allowWait && soon is not null && (chosen is null || chosen.Item is { SecondsToHand: > MaxDetourSeconds }
                && (EffectiveBand(soon) > EffectiveBand(chosen) || EffectiveBand(soon) == EffectiveBand(chosen) && soon.Score > chosen.Score * SwitchMargin)))
            return new Selection(null, ranked, rejected, escalation, viable, Waiting: true);
        return new Selection(chosen, ranked, rejected, escalation, viable);
    }

    private static bool SurgeryOnly(Finding f, Catalog catalog) =>
        catalog.Procedures.Any(p => p.Treats.Contains(f.ConditionId)) && !catalog.Interventions.Any(i => i.Treats.Contains(f.ConditionId));

    /// <summary>
    /// Findings of bleeding (group M) or immediate threat with an intervention that treats them confirmed at the same site less than
    /// <see cref="CoverSeconds"/> ago.
    /// </summary>
    private static HashSet<(string, BodySite)> Covered(Assessment a, DoseHistory h, double now, Catalog catalog)
    {
        var covered = new HashSet<(string, BodySite)>();
        var recent = h.For(a.Snapshot.PatientId).Where(t => t.State == ExecutionState.Triggered && now - t.TriggeredAt < CoverSeconds).ToList();
        if (recent.Count == 0) return covered;
        foreach (var f in a.Findings.Where(f => f.Tier == Tier.M || f.Threat >= ImmediateThreat))
            if (recent.Any(t => t.Site == f.Site && catalog.Find(t.InterventionId)?.Treats.Contains(f.ConditionId) == true))
                covered.Add((f.ConditionId, f.Site));
        return covered;
    }

    private static void Evaluate(InterventionDef def, Finding finding, Assessment a, MedicProfile m, IReadOnlyList<ItemOption> items, DoseHistory h, double now,
        List<Candidate> viable, List<Candidate> waiting, List<(string Id, string Reason)> rejected, Catalog catalog, Candidate? current, ConservationInput? conservation)
    {
        var stageIds = catalog.SurgicalStageIds;
        var site = def.TargetSite(finding);
        var patient = a.Snapshot;
        List<ItemOption?> options = def.ItemIds.Length == 0 ? [null] : [.. items.Where(i => def.ItemIds.Contains(i.ItemId))];
        if (options.Count == 0)
        {
            rejected.Add((def.Id, "no item"));
            return;
        }

        var p = SkillMath.Success(def.Formula, m.MedicalSkill, def.RequiredSkill, m.VanillaSkillCheck);
        // Site in surgery: only the surgeon touches it, through the procedure's steps (surgery design §7.3).
        var surgicalSite = stageIds.Any(id => patient.Get(id, site) > 0);
        foreach (var listed in options)
        {
            // Item without the required content (the empty BVM from the cabinet): option with the nearest content, adding fetch and load.
            var content = listed is null ? null : ContentFor(def, listed, items);
            // The charge becomes that of the new content (the loose battery reports its own; with no information, null = sufficient).
            var item = content is null ? listed
                : listed! with { Tags = [.. listed.Tags ?? [], content.ItemId], SecondsToHand = listed.SecondsToHand + content.SecondsToHand + LoadSeconds,
                    Charges = content.Charges };
            var reason =
                surgicalSite ? "surgery in progress at the site"
                : item is not null && OpiateFear.IsOpiate(item.ItemId) && OpiateFear.Refuses(patient.PatientId) ? "afraid of opiates"
                : def.Blocker(new BlockerContext(patient, site, item, m)) is { } blocker ? $"blocker: {blocker}"
                : def.MaxPatientCategory is { } max && a.Category > max ? $"patient worse than {max}"
                : def.NeedsModProcessing && m.Restricted ? "mod processing not verifiable"
                : h.RecentFailures(patient.PatientId, def.Id, site, now, RecentFailureWindowSeconds) >= MaxRecentFailures ? "failed twice in 60 s"
                : (1 - p) * def.FailureHarm > RiskLimit ? "high failure risk"
                : null;
            // Supply conservation (ADR-0022): a self-limiting finding inside its safe envelope is held back, unless an optional treatment pays off.
            if (reason is null && conservation is not null
                && ConservationPolicy.HoldBack(conservation, finding, def, item, InProgress(current, def, site, item)) is { } held)
            {
                rejected.Add((def.Id, held));
                continue;
            }
            // Blocked only by a redose window that opens soon, or by a tool refilling (the NT BVM and defibrillator
            // reset the condition for ~1 s after use; without a battery it does not count): becomes a wait candidate, scored as viable.
            var soon = false;
            if (reason is null)
            {
                var locked = h.IsLockedOut(patient.PatientId, def.Id, site, def.RedoseSeconds, now);
                var notReady = item is { Ready: false };
                if (locked || notReady)
                {
                    reason = locked ? "recent dose" : "item not ready";
                    soon = (!locked || !h.IsLockedOut(patient.PatientId, def.Id, site, def.RedoseSeconds, now + SoonSeconds))
                        && (!notReady || def.ReusableItem && item!.Charges is not 0);
                }
            }
            float? etr = null;
            if ((reason is null || soon) && def.Etr is not null)
            {
                etr = def.Etr(new EtrContext(finding, patient, m, item, items,
                    id => catalog.Find(id) is { } other && h.IsLockedOut(patient.PatientId, id, other.TargetSite(finding), other.RedoseSeconds, now)));
                if (etr is null)
                {
                    reason = "ETR not feasible";
                    soon = false;
                }
            }
            if (reason is not null)
            {
                rejected.Add((def.Id, reason));
                if (!soon) continue;
            }
            var toHand = item?.SecondsToHand ?? 0;
            var score = (etr is { } seconds ? finding.Threat / (1 + seconds) : finding.Threat * def.Benefit * p / (1 + toHand + def.ApplySeconds)) * TierWeight(finding.Tier);
            if (item is { Contaminated: true }) score /= 2;
            if (conservation is not null) score *= ConservationPolicy.Weight(conservation, finding, def, item);
            (soon ? waiting : viable).Add(new Candidate(def, finding, site, item, score, etr ?? toHand + def.ApplySeconds, content));
        }
    }

    /// <summary>The candidate is the choice already in progress (being fetched or applied).</summary>
    private static bool InProgress(Candidate? current, InterventionDef def, BodySite site, ItemOption? item) =>
        current is not null && current.Intervention.Id == def.Id && current.Site == site && current.Item?.ItemEntityId == item?.ItemEntityId;

    private static ItemOption? ContentFor(InterventionDef def, ItemOption item, IReadOnlyList<ItemOption> items) =>
        def.RequiredContent.TryGetValue(item.ItemId, out var accepted) && !accepted.Any(c => item.Tags?.Contains(c) == true)
            // Only content that works: a drained battery (even the one inside the device itself) and a tank at its end are not a refill.
            ? items.Where(i => accepted.Contains(i.ItemId) && i.Ready && i.Charges is not 0).OrderBy(i => i.SecondsToHand).ThenBy(i => i.ItemEntityId ?? int.MaxValue)
                .FirstOrDefault()
            : null;

    // A new finding in a higher band preempts the current one with no margin.
    private static Candidate Hysteresis(IReadOnlyList<Candidate> ranked, Candidate? current, int band, Func<Candidate, int> effectiveBand)
    {
        var best = ranked[0];
        if (current is null || effectiveBand(current) != band) return best;
        var still = ranked.FirstOrDefault(c => SameChoice(c, current));
        return still is not null && best.Score <= still.Score * SwitchMargin ? still : best;
    }

    /// <summary>
    /// The choice made earlier is still viable in the new selection (same intervention, site and item, passing all the filters against the
    /// current reading): checked immediately before applying, because the patient changes during the fetch.
    /// </summary>
    /// <param name="readyToApply">At the time of applying: pending preparation (the BVM that lost its tank) does not count as ready.</param>
    public static bool StillViable(Selection fresh, Candidate chosen, bool readyToApply = false) =>
        (fresh.Viable ?? fresh.Ranked).Any(c => SameChoice(c, chosen) && (!readyToApply || c.Content is null));

    public static bool SameChoice(Candidate a, Candidate b) =>
        a.Intervention.Id == b.Intervention.Id && a.Site == b.Site && a.Item?.ItemId == b.Item?.ItemId && a.Item?.ItemEntityId == b.Item?.ItemEntityId;

    /// <summary>Threat bands: 2 = ≥ 0.8; 1 = ≥ 0.5; 0 = the rest.</summary>
    public static int Band(float threat) => threat >= ImmediateThreat ? 2 : threat >= UrgentThreat ? 1 : 0;

    private static float TierWeight(Tier tier) => tier switch
    {
        Tier.M => 1.6f,
        Tier.A => 1.5f,
        Tier.R => 1.4f,
        Tier.C => 1.3f,
        Tier.D => 1.1f,
        Tier.O => 1.0f,
        Tier.K => 0.6f,
        _ => 0,
    };

    // Highest score; on a tie, clean item, then closer, then lowest entity id.
    private static readonly Comparer<Candidate> Ranking = Comparer<Candidate>.Create((x, y) =>
    {
        var byScore = y.Score.CompareTo(x.Score);
        if (byScore != 0) return byScore;
        var byClean = (x.Item?.Contaminated ?? false).CompareTo(y.Item?.Contaminated ?? false);
        if (byClean != 0) return byClean;
        var byDistance = (x.Item?.SecondsToHand ?? 0).CompareTo(y.Item?.SecondsToHand ?? 0);
        return byDistance != 0 ? byDistance : (x.Item?.ItemEntityId ?? int.MaxValue).CompareTo(y.Item?.ItemEntityId ?? int.MaxValue);
    });
}
