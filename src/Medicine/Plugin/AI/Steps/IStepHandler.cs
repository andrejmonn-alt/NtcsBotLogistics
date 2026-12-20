namespace NtcsBotAi;

/// <summary>
/// An execution step of the treatment (ADR-0013). Stateless: everything lives in the session.
/// <see cref="Enter"/> and <see cref="Exit"/> are idempotent; expected outcomes become <see cref="StepResult"/>, never an exception.
/// </summary>
internal interface IStepHandler
{
    SessionStep Step { get; }

    void Enter(StepContext ctx);

    StepResult Tick(StepContext ctx);

    void Exit(StepContext ctx);
}

internal enum StepResultKind { Running, Advance, Done, Fail, Cancel }

internal readonly record struct StepResult(StepResultKind Kind, SessionStep Next, string Reason)
{
    internal static StepResult Running() => new(StepResultKind.Running, default, "");

    internal static StepResult Advance(SessionStep next, string reason) => new(StepResultKind.Advance, next, reason);

    internal static StepResult Done(string reason) => new(StepResultKind.Done, SessionStep.Done, reason);

    internal static StepResult Fail(string reason) => new(StepResultKind.Fail, default, reason);

    internal static StepResult Cancel(string reason) => new(StepResultKind.Cancel, default, reason);
}

/// <summary>State of a game subobjective created by a step.</summary>
internal enum ChildState { Running, Completed, Failed }
