using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Waits for the evidence check, which the coordinator performs for every attempt, with or without a session (a diverted
/// or reassigned bot does not lose the evidence), and goes back to choosing. Without evidence by the deadline, the attempt becomes
/// uncertain and the dose lockout protects it.
/// </summary>
internal sealed class VerifyStep : IStepHandler
{
    public SessionStep Step => SessionStep.Verify;

    public void Enter(StepContext ctx) { }

    public StepResult Tick(StepContext ctx)
    {
        var session = ctx.Session;
        if (session.AttemptId is not { } attemptId) return Next(ctx, "no attempt to check");
        return ctx.Round.Doses.StateOf(attemptId) == ExecutionState.Recorded && ctx.Now - session.AppliedAt <= RoundCoordinator.ExecutionBoundSeconds
            ? StepResult.Running()
            : Next(ctx, "evidence checked");
    }

    public void Exit(StepContext ctx) { }

    private static StepResult Next(StepContext ctx, string reason)
    {
        ctx.Session.Current = null;
        ctx.Session.AttemptId = null;
        return StepResult.Advance(SessionStep.Acquire, reason);
    }
}
