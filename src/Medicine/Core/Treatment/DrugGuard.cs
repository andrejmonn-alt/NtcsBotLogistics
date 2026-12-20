namespace NtcsBotAi.Core;

/// <summary>
/// The same drug given outside the first-aid selection (the surgery's analgesia) goes through the same guards: the blocker of each
/// intervention that uses it, the redose window and the pending delivery in the history. Systemic drugs: site Body.
/// </summary>
public static class DrugGuard
{
    public static string? Refusal(Catalog catalog, string itemId, PatientSnapshot patient, MedicProfile medic, DoseHistory history, double now)
    {
        foreach (var def in catalog.Interventions.Where(i => i.ItemIds.Contains(itemId)))
        {
            if (def.Blocker(new BlockerContext(patient, BodySite.Body, null, medic)) is { } blocker) return blocker;
            if (history.IsLockedOut(patient.PatientId, def.Id, BodySite.Body, def.RedoseSeconds, now) || history.ExposurePending(patient.PatientId, def.Id, now))
                return "recent dose";
        }
        return null;
    }

    /// <summary>The first-aid intervention that uses the drug, to record the dose in the same history.</summary>
    public static InterventionDef? InterventionFor(Catalog catalog, string itemId) => catalog.Interventions.FirstOrDefault(i => i.ItemIds.Contains(itemId));
}
