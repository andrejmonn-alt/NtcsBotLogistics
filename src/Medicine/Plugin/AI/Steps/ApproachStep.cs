using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Goes to the patient. Progress by distance band is reported in the objective's Update, which runs every frame.</summary>
internal sealed class ApproachStep : IStepHandler
{
    private const float CloseEnoughDistance = 100;

    public SessionStep Step => SessionStep.Approach;

    public void Enter(StepContext ctx) { }

    public StepResult Tick(StepContext ctx) =>
        // Self-care: the game's "go to" with the bot itself as the target never finishes, and the treatment stalled here.
        ctx.Patient == ctx.Medic ? StepResult.Advance(SessionStep.Acquire, "self-care")
        : ctx.RunChild("goto-patient", () =>
            new AIObjectiveGoTo(ctx.Patient, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier)
            {
                CloseEnough = CloseEnoughDistance,
            }) switch
        {
            ChildState.Completed => StepResult.Advance(SessionStep.Acquire, "arrived"),
            ChildState.Failed => Unreachable(ctx),
            _ => StepResult.Running(),
        };

    public void Exit(StepContext ctx) => ctx.CancelChildren();

    private static StepResult Unreachable(StepContext ctx)
    {
        ctx.Round.Failures.Remember(FailureMemory.Unreachable(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, FailureMemory.TtlSeconds);
        Speech.Unreachable(ctx.Medic, ctx.Patient);
        return StepResult.Fail("unreachable");
    }
}
