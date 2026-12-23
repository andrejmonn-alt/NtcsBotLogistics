using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Continuous CPR while it remains the best choice: keeps the patient selected and the CPR animation running every frame.
/// Re-evaluates every second; if another option wins (e.g. a reachable AED) or circulation returns, releases the patient.
/// Compressions become progress milestones through the game's hooks (RoundCoordinator.OnCpr).
/// </summary>
internal sealed class CprStep : IStepHandler
{
    private const double RecheckSeconds = 1;

    public SessionStep Step => SessionStep.Cpr;

    public void Enter(StepContext ctx)
    {
        // Far from the players, without full physics there is no CPR animation.
        FullPhysics.Hold(ctx.Medic);
        ctx.Session.NextCprCheck = ctx.Now + RecheckSeconds;
        if (ctx.Session.Current is { } current) Speech.Immediate(ctx.Medic, ctx.Patient, current);
    }

    public StepResult Tick(StepContext ctx)
    {
        var session = ctx.Session;
        if (session.Current is not { } current) return StepResult.Advance(SessionStep.Acquire, "no choice");
        if (ctx.Patient.IsDead || ctx.Patient.Removed) return StepResult.Advance(SessionStep.Release, "patient dead");
        // Dragged away, or the medic cannot act right now: walk back instead of pumping at a distance.
        if (!PositionStep.CanTreat(ctx)) return StepResult.Advance(SessionStep.Position, "out of reach of the patient");
        // Every tick: a suspension released it, and Enter does not run again when the session resumes.
        FullPhysics.Hold(ctx.Medic);
        if (ctx.Now >= session.NextCprCheck)
        {
            session.NextCprCheck = ctx.Now + RecheckSeconds;
            if (!ctx.Assist && (SecureStep.SuitNeedsAir(ctx) || ctx.Now >= session.SecureRetryAt && SecureStep.Needed(ctx.Medic, ctx.Patient)))
            {
                session.Current = null;
                return StepResult.Advance(SessionStep.Acquire, "secure the patient before continuing");
            }
            var selection = AcquireStep.Select(ctx);
            // Waiting for another option to leave the redose window: CPR continues until then.
            if (!selection.Waiting && (selection.Chosen is not { Item: null } chosen || chosen.Intervention.Id != current.Intervention.Id))
            {
                session.Current = null;
                return StepResult.Advance(SessionStep.Acquire, selection.Chosen is { } other ? $"better than CPR: {other.Intervention.Id}" : "CPR is no longer needed");
            }
        }
        // NTCS Bot Logistics: CPR is done on the floor — off the bed first (he is laid back once the heart goes).
        if (NtcsLogistics.Beds.InBed(ctx.Patient)) NtcsLogistics.Beds.Release(ctx.Patient);
        if (ctx.Medic.SelectedCharacter != ctx.Patient) ctx.Medic.SelectCharacter(ctx.Patient);
        ctx.Medic.AnimController.Anim = AnimController.Animation.CPR;
        NtcsLogistics.MedTalk.Treated(ctx.Medic, "cpr");
        return StepResult.Running();
    }

    public void Exit(StepContext ctx)
    {
        if (ctx.Medic.AnimController.Anim == AnimController.Animation.CPR) ctx.Medic.AnimController.Anim = AnimController.Animation.None;
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
        FullPhysics.Release(ctx.Medic);
    }
}
