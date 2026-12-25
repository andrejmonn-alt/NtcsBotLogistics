using Barotrauma;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>Returns to near the patient (100 units) before applying.</summary>
internal sealed class PositionStep : IStepHandler
{
    internal const float Reach = 100;

    public SessionStep Step => SessionStep.Position;

    public void Enter(StepContext ctx) { }

    /// <summary>
    /// The game's own rule for treating someone through the health window (<c>Character.CanBeHealedBy</c>): the medic can act,
    /// has a hand, is not climbing and is within 160 units, with no line-of-sight test. Self-care needs none of it.
    /// </summary>
    internal static bool CanTreat(StepContext ctx) => ctx.Patient == ctx.Medic || ctx.Patient.CanBeHealedBy(ctx.Medic);

    public StepResult Tick(StepContext ctx)
    {
        // Without an item (CPR) the treatment is continuous; with an item, a single application.
        var next = ctx.Session.Current?.Item is null ? SessionStep.Cpr : SessionStep.Apply;
        var distance = Vector2.Distance(ctx.Medic.WorldPosition, ctx.Patient.WorldPosition);
        if (distance <= Reach && CanTreat(ctx)) return StepResult.Advance(next, "next to the patient");
        OffLadder(ctx, distance);
        return ctx.RunChild("goto-patient-apply", () =>
                new AIObjectiveGoTo(ctx.Patient, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier) { CloseEnough = Reach }) switch
        {
            // Arrived but cannot treat yet (climbing, stunned): the check above advances once that passes.
            ChildState.Completed => CanTreat(ctx) ? StepResult.Advance(next, "next to the patient") : Again(ctx, distance),
            ChildState.Failed => Unreachable(ctx),
            _ => StepResult.Running(),
        };
    }

    public void Exit(StepContext ctx) => ctx.CancelChildren();

    /// <summary>
    /// He came, and the patient is out of reach again (the water carried him off, somebody dragged him): after him. The finished walk stayed
    /// «finished», and the medic stood there with the medicine in his hands until he was taken off as «no progress».
    /// </summary>
    private static StepResult Again(StepContext ctx, float distance)
    {
        if (distance > Reach + 20 && !ctx.Medic.IsClimbing) ctx.CancelChildren();
        return StepResult.Running();
    }

    /// <summary>
    /// The patient lies at the foot of a ladder or on its hatch: the medic is beside him and still hangs on the rungs, and the game lets
    /// nobody treat from a ladder. He lets go (25 Dec, 19:55–19:59: twelve seconds at a time, ten times over).
    /// </summary>
    internal static void OffLadder(StepContext ctx, float distance)
    {
        if (!ctx.Medic.IsClimbing || distance > 130 || ctx.Patient.IsClimbing || Math.Abs(ctx.Medic.WorldPosition.Y - ctx.Patient.WorldPosition.Y) > 110) return;
        ctx.Medic.AnimController.StopClimbing();
        ctx.Medic.SelectedSecondaryItem = null;
    }

    private static StepResult Unreachable(StepContext ctx)
    {
        ctx.Round.Failures.Remember(FailureMemory.Unreachable(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, FailureMemory.TtlSeconds);
        return StepResult.Fail("unreachable");
    }
}
