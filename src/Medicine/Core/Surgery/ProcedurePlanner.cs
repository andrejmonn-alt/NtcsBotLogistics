namespace NtcsBotAi.Core;

public enum PlanKind { Step, Maturing, Done }

public readonly record struct PlanState(PlanKind Kind, ProcedureStep? Step);

/// <summary>Next step of a procedure from the patient's state (design §7.1).</summary>
public static class ProcedurePlanner
{
    public static PlanState Next(ProcedureDef procedure, PatientSnapshot patient, BodySite site)
    {
        var indicated = procedure.Indicated(patient, site);
        var open = procedure.Open(patient, site);
        if (!indicated) return open ? new PlanState(PlanKind.Step, Close(procedure)) : new PlanState(PlanKind.Done, null);
        foreach (var step in procedure.Steps)
        {
            if (step.Done(patient, site)) continue;
            return new PlanState(step.Ready(patient, site) ? PlanKind.Step : PlanKind.Maturing, step);
        }
        return new PlanState(PlanKind.Done, null);
    }

    /// <summary>The closing step (suture): also the emergency end of an interrupted procedure.</summary>
    public static ProcedureStep Close(ProcedureDef procedure) => procedure.Steps[^1];

    /// <summary>The site was opened and is now closed, and the indication persists: the mod does not cure through this path (e.g. aorta in hard mode).</summary>
    public static bool ClosedWithoutCure(ProcedureDef procedure, PatientSnapshot patient, BodySite site, bool wasOpen) =>
        wasOpen && !procedure.Open(patient, site) && procedure.Indicated(patient, site);

    /// <summary>
    /// The action in <paramref name="acted"/> took effect on the patient: the plan moved on from it, or it repeats but advanced
    /// (<paramref name="progressBefore"/> is the step's measure before the action).
    /// </summary>
    public static bool TookEffect(ProcedureStep acted, float progressBefore, PlanState now, PatientSnapshot patient, BodySite site) =>
        now.Step?.Id != acted.Id || acted.Progress is { } progress && progress(patient, site) > progressBefore;
}
