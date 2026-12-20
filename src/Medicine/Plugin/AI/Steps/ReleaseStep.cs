namespace NtcsBotAi;

/// <summary>Ends the treatment: releases the patient selection.</summary>
internal sealed class ReleaseStep : IStepHandler
{
    public SessionStep Step => SessionStep.Release;

    public void Enter(StepContext ctx) { }

    public StepResult Tick(StepContext ctx)
    {
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
        return StepResult.Done("released");
    }

    public void Exit(StepContext ctx) => ctx.CancelChildren();
}
