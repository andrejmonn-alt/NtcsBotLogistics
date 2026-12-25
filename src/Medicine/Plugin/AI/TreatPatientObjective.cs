using Barotrauma;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>
/// One medic's treatment of one patient. Delegates each step to an <see cref="IStepHandler"/> and hosts the game
/// subobjectives that the steps request. Only the instance with the current generation touches the session (02 §6.1).
/// </summary>
internal sealed class TreatPatientObjective : AIObjective
{
    private readonly Character patient;
    private readonly AssignmentKey key;
    private readonly RoundCoordinator round;
    private readonly TreatmentSession session;
    private readonly int generation;
    private readonly StepContext context;
    private readonly Dictionary<string, Child> children = new();
    private readonly Action updateChecks;
    private readonly Action actStep;
    private readonly Func<float> priority;
    private SessionStep? entered;
    private bool done;

    private sealed class Child(AIObjective objective)
    {
        public AIObjective Objective { get; } = objective;
        public ChildState State = ChildState.Running;
        public int BestBucket = int.MaxValue;
    }

    public TreatPatientObjective(Character medic, Character patient, AIObjectiveManager manager, RoundCoordinator round, float priorityModifier)
        : base(medic, manager, priorityModifier)
    {
        // A child's failure (e.g. impossible path) is handled by the step; without this the game would abandon this objective.
        AbandonWhenCannotCompleteSubObjectives = false;
        this.patient = patient;
        this.round = round;
        key = new AssignmentKey(medic.ID, patient.ID);
        (session, generation, var reattached) = round.Attach(key);
        context = new StepContext(this, medic, patient, session, round, manager, priorityModifier);
        updateChecks = UpdateChecks;
        actStep = ActStep;
        priority = ComputePriority;
        // NTCS Bot Logistics: an assistant of the medical team does not take the patient — he works beside the owner, for his trade.
        if (round.AssignedMedic(patient.ID) != medic.ID && round.IsAssistant(medic.ID, patient.ID))
        {
            context.AssistTrade = round.AssistTrade(medic.ID, patient.ID);
            round.Trace.Add(medic.ID, patient.ID, $"assisting as {MedicTeam.Name(context.AssistTrade)}");
            return;
        }
        if (round.Ownership.TryAcquire(key, RoundCoordinator.Now))
        {
            round.Trace.Add(medic.ID, patient.ID, reattached ? $"reattached (generation {generation}, step {session.Step})" : "treatment started");
            return;
        }
        round.Trace.Add(medic.ID, patient.ID, "owned by another");
        Abandon = true;
    }

    /// <summary>
    /// Steps keep ticking while a walk runs: the fetch recheck, the drag revalidation and the surgery supply fetch rely on it.
    /// Children are created once per key (<see cref="RunChild"/>) and cancelled when a step exits.
    /// </summary>
    protected override bool ConcurrentObjectives => true;

    public override Identifier Identifier { get; set; } = "ntcsbotai.treat".ToIdentifier();

    /// <summary>
    /// NTCS Bot Logistics: like the game's own rescue, valid in any sub. Without it the game drops the priority to 0 whenever the medic
    /// stands in a sub of another team — an outpost medic aboard our sub, or our medic inside the outpost: the treatment "started" and
    /// then stood still until it expired with "no progress".
    /// </summary>
    protected override bool AllowInAnySub => true;

    internal bool IsCurrent => round.IsCurrent(key, generation);

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        Guard.Run("objective", updateChecks);
    }

    protected override void Act(float deltaTime)
    {
        context.DeltaTime = deltaTime;
        Guard.Run("step", actStep);
    }

    protected override bool CheckObjectiveState() => done;

    protected override float GetPriority() => Guard.Run("priority", priority, 0f);

    protected override void OnAbandon()
    {
        // Session ended from outside (degraded, disabled, ownership lost): no bot keeps holding the patient.
        Guard.Run("abandon", () =>
        {
            CancelChildren();
            if (character.SelectedCharacter == patient) character.DeselectCharacter();
            FullPhysics.Release(character);
        });
        base.OnAbandon();
    }

    /// <summary>Creates the subobjective once per key and reports its state. Recreates it if the game removed it without completing (Reset).</summary>
    internal ChildState RunChild(string childKey, Func<AIObjective> factory)
    {
        if (children.TryGetValue(childKey, out var child) && (child.State != ChildState.Running || subObjectives.Contains(child.Objective)))
            return child.State;
        var entry = new Child(factory());
        entry.Objective.Completed += () => entry.State = ChildState.Completed;
        entry.Objective.Abandoned += () => entry.State = ChildState.Failed;
        children[childKey] = entry;
        AddSubObjective(entry.Objective);
        return ChildState.Running;
    }

    /// <summary>The bot was diverted: only the current instance suspends the session; releases the patient selection.</summary>
    internal void Suspend()
    {
        if (!IsCurrent) return;
        round.Ownership.Suspend(key, RoundCoordinator.Now);
        if (character.SelectedCharacter == patient) character.DeselectCharacter();
        FullPhysics.Release(character);
        round.Trace.Add(key.MedicId, key.PatientId, "suspended: the bot went to another task" + (objectiveManager.CurrentObjective is { } other && other != this ? $" ({other.GetType().Name.Replace("AIObjective", "")})" : ""));
    }

    internal void CancelChildren()
    {
        // The game stops movement only when a walk completes or is abandoned; one dropped half-way would keep steering the bot.
        if (children.Values.Any(c => c.State == ChildState.Running && subObjectives.Contains(c.Objective)))
        {
            SteeringManager?.Reset();
            if (SteeringManager == PathSteering) PathSteering?.ResetPath();
        }
        children.Clear();
        subObjectives.Clear();
    }

    private void UpdateChecks()
    {
        if (Abandon || done) return;
        round.NoteIncapacitated(patient, RoundCoordinator.Now);
        if (!IsCurrent)
        {
            // Replaced by another instance or session already ended: only drops its own children.
            Abandon = true;
            return;
        }
        var reason = patient.Removed || patient.IsDead ? "patient dead"
            : !Runtime.Active ? "NTCS Bot AI Support disabled"
            : context.Assist && round.AssignedMedic(patient.ID) == character.ID ? "the assistant became the owner"
            : context.Assist && !round.IsAssistant(character.ID, patient.ID) ? "assist no longer needed"
            : !context.Assist && !round.Ownership.IsOwner(key) ? "ownership lost"
            : null;
        if (reason is not null)
        {
            round.EndSession(key, generation, new SessionOutcome(OutcomeKind.Cancelled, reason));
            Abandon = true;
            return;
        }
        ReportMovement();
        if (session.Step == SessionStep.Approach) ReportDistanceProgress();
        else ReportWalkProgress();
    }

    private readonly HashSet<(int, int)> visited = new();

    // NTCS Bot Logistics: on a big sub the way to a patient leads away from him first — down a ladder, round through the corridor — and
    // the distance in a straight line does not shrink for 20 s: the medic was taken off as «no progress» in mid-walk. A place (3 m square)
    // he has not been to on this trip is progress; pacing between the same places is not.
    private void ReportMovement()
    {
        if (character.Submarine is not { } sub) return;
        var at = (character.WorldPosition - sub.WorldPosition) / 300f;
        var place = ((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y));
        if (visited.Add(place)) round.Ownership.ReportProgress(key, $"place:{place.Item1}:{place.Item2}", RoundCoordinator.Now);
    }

    // Fetching, positioning and dragging count too: ownership expires after 20 s without a new milestone, and a repeated one
    // does not count, so getting closer to the walk's target is the progress.
    private void ReportWalkProgress()
    {
        foreach (var (childKey, child) in children)
        {
            if (child.State != ChildState.Running || child.Objective is not AIObjectiveGoTo { Target: { } target }) continue;
            var bucket = (int)(Vector2.Distance(character.WorldPosition, target.WorldPosition) / 100);
            if (bucket >= child.BestBucket) continue;
            child.BestBucket = bucket;
            round.Ownership.ReportProgress(key, $"walk:{childKey}:{bucket}", RoundCoordinator.Now);
        }
    }

    // Only a distance band smaller than the best already reached becomes a new milestone (02 §6.1).
    private void ReportDistanceProgress()
    {
        var bucket = (int)(Vector2.Distance(character.WorldPosition, patient.WorldPosition) / 100);
        if (bucket >= session.DistanceBucket) return;
        session.DistanceBucket = bucket;
        round.Ownership.ReportProgress(key, $"dist:{bucket}", RoundCoordinator.Now);
    }

    private void ActStep()
    {
        if (Abandon || done || !IsCurrent) return;
        // First run after a suspension: the mandate becomes active again (no effect if it was not suspended).
        round.Ownership.Resume(key, RoundCoordinator.Now);
        var handler = StepRegistry.For(session.Step);
        if (entered != session.Step)
        {
            entered = session.Step;
            session.StepStartedAt = RoundCoordinator.Now;
            round.Trace.Add(key.MedicId, key.PatientId, $"step {session.Step}");
            handler.Enter(context);
        }

        var result = handler.Tick(context);
        if (result.Kind == StepResultKind.Running) return;
        handler.Exit(context);
        switch (result.Kind)
        {
            case StepResultKind.Advance:
                round.Trace.Add(key.MedicId, key.PatientId, result.Reason);
                session.Step = result.Next;
                break;
            case StepResultKind.Done:
                session.Step = SessionStep.Done;
                done = true;
                round.EndSession(key, generation, new SessionOutcome(OutcomeKind.Completed, result.Reason));
                break;
            default:
                round.EndSession(key, generation, new SessionOutcome(result.Kind == StepResultKind.Fail ? OutcomeKind.Failed : OutcomeKind.Cancelled, result.Reason));
                Abandon = true;
                break;
        }
    }

    private float ComputePriority()
    {
        if (Abandon || done || !IsCurrent) return 0;
        var category = round.AssessmentOf(patient.ID)?.Category ?? TriageCategory.None;
        return PriorityPolicy.For(new PriorityInput(DutyReader.Mandate(character, objectiveManager), category,
            IsSelf: patient == character, HasExecutableWork: category != TriageCategory.None, IsOrder: false, OrderPriority: 0,
            RescuerIsMedic: DutyReader.IsMedic(character), YieldToOrderInstance: false, OutsideUnprotected: false,
            PatientOpen: session.Surgery is not null, PatientDown: patient.IsIncapacitated || patient.IsUnconscious));
    }
}
