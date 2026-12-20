namespace NtcsBotAi.Core;

public sealed record ValidationReport(IReadOnlyList<string> DisabledConditions, IReadOnlyList<string> DisabledInterventions, IReadOnlyList<string> Messages);

/// <summary>Conditions and interventions of all of a profile's packs, validated against the installed content.</summary>
public sealed class Catalog
{
    private Catalog(IReadOnlyList<ConditionDef> conditions, IReadOnlyList<InterventionDef> interventions, IReadOnlyList<ProcedureDef> procedures,
        IReadOnlyList<string> surgicalStageIds, IReadOnlyList<ObservationRule> observations)
    {
        Conditions = conditions;
        Interventions = interventions;
        Procedures = procedures;
        SurgicalStageIds = surgicalStageIds;
        Observations = observations;
    }

    public IReadOnlyList<ConditionDef> Conditions { get; }
    public IReadOnlyList<InterventionDef> Interventions { get; }
    public IReadOnlyList<ProcedureDef> Procedures { get; }
    public IReadOnlyList<string> SurgicalStageIds { get; }

    /// <summary>Self-limiting conditions (ADR-0022), at most one rule per condition.</summary>
    public IReadOnlyList<ObservationRule> Observations { get; }

    /// <summary>Merges the packs; fails if a condition, intervention or procedure id appears twice, or a condition has two observation rules.</summary>
    public static Catalog From(IEnumerable<IProtocolPack> packs)
    {
        var list = packs.ToList();
        var conditions = list.SelectMany(p => p.Conditions).ToList();
        var interventions = list.SelectMany(p => p.Interventions).ToList();
        var procedures = list.SelectMany(p => p.Procedures).ToList();
        var duplicated = conditions.Select(c => c.Id).Concat(interventions.Select(i => i.Id)).Concat(procedures.Select(p => p.Id))
            .GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicated.Count > 0) throw new InvalidOperationException($"Duplicate IDs across packs: {string.Join(", ", duplicated)}");
        var observations = list.SelectMany(p => p.Observations).ToList();
        var observed = observations.GroupBy(o => o.ConditionId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (observed.Count > 0) throw new InvalidOperationException($"More than one observation rule for: {string.Join(", ", observed)}");
        return new Catalog(conditions, interventions, procedures, list.SelectMany(p => p.SurgicalStageIds).Distinct().ToList(), observations);
    }

    public InterventionDef? Find(string interventionId) => Interventions.FirstOrDefault(i => i.Id == interventionId);

    public ProcedureDef? FindProcedure(string procedureId) => Procedures.FirstOrDefault(p => p.Id == procedureId);

    /// <summary>Copy without the chosen interventions (e.g. those that depend on the handler of a mod that stopped responding).</summary>
    public Catalog WithoutInterventions(Func<InterventionDef, bool> remove) =>
        new(Conditions, Interventions.Where(i => !remove(i)).ToList(), Procedures, SurgicalStageIds, Observations);

    /// <summary>
    /// Disables what depends on missing content: a condition or intervention with a required affliction that is missing, and an intervention
    /// with no item left. An item is dropped if it, or the content it requires, does not exist; the others stay.
    /// </summary>
    public Catalog Validate(Func<string, bool> afflictionExists, Func<string, bool> itemExists, out ValidationReport report)
    {
        var disabledConditions = new List<string>();
        var disabledInterventions = new List<string>();
        var messages = new List<string>();

        var conditions = new List<ConditionDef>();
        foreach (var condition in Conditions)
        {
            var missing = condition.RequiredAfflictionIds.Where(a => !afflictionExists(a)).ToList();
            if (missing.Count == 0)
            {
                conditions.Add(condition);
                continue;
            }
            disabledConditions.Add(condition.Id);
            messages.Add($"condition {condition.Id} disabled: missing affliction ({string.Join(", ", missing)})");
        }

        var interventions = new List<InterventionDef>();
        foreach (var intervention in Interventions)
        {
            var missing = intervention.RequiredAfflictionIds.Where(a => !afflictionExists(a)).ToList();
            if (missing.Count > 0)
            {
                disabledInterventions.Add(intervention.Id);
                messages.Add($"intervention {intervention.Id} disabled: missing affliction ({string.Join(", ", missing)})");
                continue;
            }
            var kept = intervention.ItemIds.Where(item => itemExists(item)
                && (!intervention.RequiredContent.TryGetValue(item, out var contents) || contents.Any(itemExists))).ToArray();
            foreach (var removed in intervention.ItemIds.Except(kept)) messages.Add($"intervention {intervention.Id}: item {removed} (or its content) missing");
            if (intervention.ItemIds.Length > 0 && kept.Length == 0)
            {
                disabledInterventions.Add(intervention.Id);
                messages.Add($"intervention {intervention.Id} disabled: no item left");
                continue;
            }
            interventions.Add(kept.Length == intervention.ItemIds.Length ? intervention : intervention with { ItemIds = kept });
        }

        // Procedure: required affliction and at least one item per step (kit tool or consumable) present in the content.
        var procedures = new List<ProcedureDef>();
        foreach (var procedure in Procedures)
        {
            var missing = procedure.RequiredAfflictionIds.Where(a => !afflictionExists(a))
                .Concat(procedure.Steps.Where(s => !s.Tools.Any(itemExists)).Select(s => string.Join("/", s.Tools))).ToList();
            if (missing.Count == 0)
            {
                procedures.Add(procedure);
                continue;
            }
            disabledInterventions.Add(procedure.Id);
            messages.Add($"procedure {procedure.Id} disabled: missing from the content ({string.Join(", ", missing)})");
        }
        // Observation rule: its condition still active and every affliction it reads present; otherwise the finding is treated as usual.
        var observations = new List<ObservationRule>();
        foreach (var rule in Observations)
        {
            var missing = rule.RequiredAfflictionIds.Where(a => !afflictionExists(a)).ToList();
            if (missing.Count == 0 && conditions.Any(c => c.Id == rule.ConditionId))
            {
                observations.Add(rule);
                continue;
            }
            messages.Add($"observation of {rule.ConditionId} disabled: "
                + (missing.Count > 0 ? $"missing affliction ({string.Join(", ", missing)})" : "condition disabled"));
        }
        report = new ValidationReport(disabledConditions, disabledInterventions, messages);
        return new Catalog(conditions, interventions, procedures, SurgicalStageIds, observations);
    }
}
