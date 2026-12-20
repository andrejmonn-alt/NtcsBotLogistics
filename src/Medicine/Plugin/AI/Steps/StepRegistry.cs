namespace NtcsBotAi;

/// <summary>Fixed composition of the steps in v1 (ADR-0013). The handlers are stateless.</summary>
internal static class StepRegistry
{
    private static readonly IStepHandler Approach = new ApproachStep();
    private static readonly IStepHandler Secure = new SecureStep();
    private static readonly IStepHandler Acquire = new AcquireStep();
    private static readonly IStepHandler Position = new PositionStep();
    private static readonly IStepHandler Apply = new ApplyStep();
    private static readonly IStepHandler Verify = new VerifyStep();
    private static readonly IStepHandler Cpr = new CprStep();
    private static readonly IStepHandler Surgery = new SurgeryStep();
    private static readonly IStepHandler Release = new ReleaseStep();

    internal static IStepHandler For(SessionStep step) => step switch
    {
        SessionStep.Approach => Approach,
        SessionStep.Secure => Secure,
        SessionStep.Acquire => Acquire,
        SessionStep.Position => Position,
        SessionStep.Apply => Apply,
        SessionStep.Verify => Verify,
        SessionStep.Cpr => Cpr,
        SessionStep.Surgery => Surgery,
        SessionStep.Release => Release,
        _ => throw new InvalidOperationException($"step {step} not implemented yet"),
    };
}
