namespace NtcsBotAi.Core;

/// <summary>What the selection needs to conserve supplies (ADR-0022). <c>null</c> in the selector means conservation off.</summary>
/// <param name="Observations">The patient's findings held back by the <see cref="ObservationBoard"/>.</param>
/// <param name="TierOf">Stock tier of an item for the patient's team; <c>null</c> = no census yet.</param>
/// <param name="PatientIsPlayer">A real player: the optional benefit counts ×<see cref="SupplyPolicy.PlayerBenefit"/>.</param>
/// <param name="OptionalCareAllowed">The rescuer is a medic and nobody on the team is left waiting for care: optional treatment is possible.</param>
public sealed record ConservationInput(IReadOnlyDictionary<(string ConditionId, BodySite Site), ObservationState> Observations,
    Func<string, SupplyTier?> TierOf, bool PatientIsPlayer, bool OptionalCareAllowed);

/// <summary>How dispatch sees a patient under conservation: findings held back left out; <c>OptionalOnly</c> = only an optional treatment remains.</summary>
public readonly record struct DispatchView(TriageCategory Category, float MaxThreat, bool OptionalOnly);

/// <summary>
/// The supply conservation rules applied to selection and dispatch (ADR-0022, 03 §14). Only findings the observation board holds back are
/// affected; every other finding, and every immediate threat, is selected exactly as before.
/// </summary>
public static class ConservationPolicy
{
    /// <summary>
    /// Why the candidate is held back, or <c>null</c> when it may compete. Pending: waits for the stability window, except the choice already in
    /// progress, which is not cancelled midway. Observing: only an optional treatment that pays off, by a medic with nobody else waiting.
    /// </summary>
    public static string? HoldBack(ConservationInput input, Finding finding, InterventionDef def, ItemOption? item, bool inProgress)
    {
        if (!input.Observations.TryGetValue((finding.ConditionId, finding.Site), out var state)) return null;
        if (state.Status == ObservationStatus.Pending) return inProgress ? null : $"observation pending ({state.Reason})";
        if (!input.OptionalCareAllowed) return $"observing: {state.Reason}";
        return TierFor(input.TierOf, def, item) is { } tier && SupplyPolicy.PaysOff(state.SavedSeconds, input.PatientIsPlayer, def.Supply, tier)
            ? null
            : $"observing: {state.Reason}";
    }

    /// <summary>Score multiplier: a scarce consumable in the lowest threat band loses ground to a similar option (never a rejection).</summary>
    public static float Weight(ConservationInput input, Finding finding, InterventionDef def, ItemOption? item) =>
        TreatmentSelector.Band(finding.Threat) == 0 && !def.ReusableItem && item is not null && input.TierOf(item.ItemId) is { } tier
            ? SupplyPolicy.ScarcityWeight(tier)
            : 1f;

    /// <summary>
    /// An optional treatment of the observed finding pays off with some intervention that treats it, at the best tier among its items (a
    /// reusable tool costs no stock).
    /// </summary>
    public static bool OptionalPaysOff(ObservationState state, bool player, IEnumerable<InterventionDef> treating, Func<string, SupplyTier?> tierOf) =>
        state.Status == ObservationStatus.Observing
        && treating.Any(def => BestTier(def, tierOf) is { } tier && SupplyPolicy.PaysOff(state.SavedSeconds, player, def.Supply, tier));

    /// <summary>
    /// The assessment as dispatch should see it: the findings held back left out. <c>null</c> when nothing is left to do. When only observed
    /// findings remain and one of them has an optional treatment that pays off, the patient is optional-only (served last, by an idle medic).
    /// </summary>
    public static DispatchView? ForDispatch(Assessment a, IReadOnlyDictionary<(string ConditionId, BodySite Site), ObservationState> observations,
        Func<Finding, ObservationState, bool> optionalPaysOff)
    {
        if (observations.Count == 0) return a.Category == TriageCategory.None ? null : new DispatchView(a.Category, a.MaxThreat, false);
        var real = a.Findings.Where(f => !observations.ContainsKey((f.ConditionId, f.Site))).ToList();
        if (real.Count > 0)
        {
            var max = real.Max(f => f.Threat);
            return new DispatchView(Assessor.Categorize(real, max), max, false);
        }
        var optional = a.Findings.Where(f => observations.TryGetValue((f.ConditionId, f.Site), out var state) && optionalPaysOff(f, state)).ToList();
        return optional.Count == 0 ? null : new DispatchView(TriageCategory.Minor, optional.Max(f => f.Threat), true);
    }

    private static SupplyTier? TierFor(Func<string, SupplyTier?> tierOf, InterventionDef def, ItemOption? item) =>
        def.ReusableItem || item is null ? SupplyTier.Plenty : tierOf(item.ItemId);

    private static SupplyTier? BestTier(InterventionDef def, Func<string, SupplyTier?> tierOf)
    {
        if (def.ReusableItem || def.ItemIds.Length == 0) return SupplyTier.Plenty;
        SupplyTier? best = null;
        foreach (var id in def.ItemIds)
            if (tierOf(id) is { } tier && (best is null || tier < best)) best = tier;
        return best;
    }
}
