namespace NtcsBotAi.Core;

/// <summary>
/// What the selection of a procedure needs to know about the game: whether this bot may operate (design §7.2), whether the mod's
/// surgery routine is available, the supplies, the patient's state for anesthesia (§7.4) and what failed recently on them.
/// <c>MayClose</c>: this bot may close an open patient it cannot operate on (medic with full mandate, §7.3).
/// </summary>
public readonly record struct SurgeryContext(bool SurgeonAllowed, bool PortAvailable, bool HasKit, Func<string, bool> HasItem,
    bool Unconscious, bool AnesthesiaSafe, bool PropofolAvailable, bool AnalgesiaPossible, bool PatientIsPlayer,
    Func<string, bool>? RecentlyFailed = null, bool MayClose = false, bool AnesthesiaRising = false);

/// <summary>The chosen procedure, where, and the anesthesia preparation it requires. <c>CloseOnly</c>: only close (emergency).</summary>
public sealed record ProcedureChoice(ProcedureDef Procedure, Finding Finding, BodySite Site, bool NeedsPropofol, bool NeedsAnalgesia,
    bool CloseOnly = false);

public sealed record ProcedureSelection(ProcedureChoice? Chosen, IReadOnlyList<(string Id, string Reason)> Rejected);

/// <summary>Chooses a patient's surgery and decides whether it is time to operate (surgery design §7.1 and §7.4).</summary>
public static class ProcedureSelector
{
    /// <summary>Maximum expected shock to operate on a conscious patient with analgesia only (&gt; 30 already stops breathing).</summary>
    public const float AwakeShockLimit = 25;

    public static ProcedureSelection Select(Assessment a, MedicProfile surgeon, SurgeryContext ctx, Catalog catalog)
    {
        var rejected = new List<(string Id, string Reason)>();
        foreach (var finding in a.Findings.OrderByDescending(f => f.Threat))
            foreach (var procedure in catalog.Procedures.Where(p => p.Treats.Contains(finding.ConditionId)))
            {
                var site = procedure.Site(finding);
                if (!procedure.Indicated(a.Snapshot, site) && !procedure.Open(a.Snapshot, site)) continue;
                var reason =
                    !ctx.SurgeonAllowed ? "cannot operate"
                    : ctx.RecentlyFailed?.Invoke(procedure.Id) == true ? "failed recently"
                    : !ctx.PortAvailable ? "surgery unavailable"
                    : !ctx.HasKit ? "no surgical kit"
                    : MissingItem(procedure, ctx.HasItem) is { } item ? $"no {item}"
                    : procedure.Steps.Any(s => Risky(s, surgeon)) ? "high failure risk"
                    : ctx.PatientIsPlayer && !ctx.Unconscious ? "player awake"
                    : null;
                // When conscious, retracted skin and open bone cause traumatic shock; deep anesthesia or unconsciousness cancels it.
                // The short one goes with analgesia: propofol is rare and is kept for the long one (AnesthesiaPlan decides the same way).
                if (reason is null)
                {
                    // Anesthesia already rising (propofol acting): does not request another; the step waits to reach the safe level.
                    if (ctx.Unconscious || ctx.AnesthesiaSafe || ctx.AnesthesiaRising) return Chosen(new ProcedureChoice(procedure, finding, site, false, false));
                    if (procedure.ShockLoad < AwakeShockLimit && ctx.AnalgesiaPossible) return Chosen(new ProcedureChoice(procedure, finding, site, false, true));
                    if (ctx.PropofolAvailable) return Chosen(new ProcedureChoice(procedure, finding, site, true, false));
                    reason = "needs propofol";
                }
                rejected.Add((procedure.Id, reason));
                // Open and this bot cannot continue (the surgeon went down, or supplies, anesthesia or skill are missing): closes (§7.3).
                if (ctx.MayClose && procedure.Open(a.Snapshot, site) && ProcedurePlanner.Close(procedure).Tools.Any(ctx.HasItem))
                    return Chosen(new ProcedureChoice(procedure, finding, site, false, false, CloseOnly: true));
            }
        return new ProcedureSelection(null, rejected);

        ProcedureSelection Chosen(ProcedureChoice choice) => new(choice, rejected);
    }

    /// <summary>
    /// Operate now? Never with first aid about to act (short wait). A life-saving one goes if first aid
    /// has no finding of equal or greater threat (on a tie first aid goes first: the tourniquet takes seconds, surgery does not); a
    /// restorative one only with the patient stable (no immediate finding) and no first aid in the same band or above.
    /// </summary>
    public static bool ShouldOperateNow(Assessment a, Selection firstAid, ProcedureChoice choice)
    {
        if (choice.Procedure.ReplacesVitalOrgan) return true;
        if (firstAid.Waiting) return false;
        // Closing an open patient is quick and does not wait for the patient to stabilize.
        if (choice.Procedure.LifeSaving || choice.CloseOnly) return firstAid.Chosen is not { } urgent || urgent.Finding.Threat < choice.Finding.Threat;
        var firstAidBand = firstAid.Chosen is { } chosen ? TreatmentSelector.Band(chosen.Finding.Threat) : -1;
        return a.Category != TriageCategory.Immediate && firstAidBand < TreatmentSelector.Band(choice.Finding.Threat);
    }

    /// <summary>
    /// What to do now with the choice: operate; only close, if the site is already open and it is not time to continue (patient unstable
    /// for a restorative one), with someone who may close and the suture at hand; or wait (<c>null</c>). Never leaves the site open waiting.
    /// </summary>
    public static ProcedureChoice? Now(Assessment a, Selection firstAid, ProcedureChoice choice, SurgeryContext ctx)
    {
        if (ShouldOperateNow(a, firstAid, choice)) return choice;
        if (choice.CloseOnly || !ctx.MayClose || !choice.Procedure.Open(a.Snapshot, choice.Site)
            || !ProcedurePlanner.Close(choice.Procedure).Tools.Any(ctx.HasItem)) return null;
        var close = choice with { CloseOnly = true };
        return ShouldOperateNow(a, firstAid, close) ? close : null;
    }

    private static string? MissingItem(ProcedureDef procedure, Func<string, bool> hasItem) =>
        procedure.Steps.Where(s => s.Action == StepAction.Item && !s.Tools.Any(hasItem)).Select(s => s.Tools[0]).FirstOrDefault()
        ?? procedure.Steps.Where(s => s.Content is { Length: > 0 } c && !c.Any(hasItem)).Select(s => s.Content![0]).FirstOrDefault();

    // The same risk filter as the interventions, with the mod's formula (skill over the requirement).
    private static bool Risky(ProcedureStep step, MedicProfile surgeon) =>
        (1 - SkillMath.Success(SkillFormula.Linear, surgeon.MedicalSkill, step.RequiredSkill, surgeon.VanillaSkillCheck)) * step.FailureHarm > TreatmentSelector.RiskLimit;
}
