using Barotrauma;

namespace NtcsBotAi;

/// <summary>What a step can see and use. Subobjectives only through <see cref="RunChild"/> and <see cref="CancelChildren"/>.</summary>
internal sealed class StepContext(TreatPatientObjective objective, Character medic, Character patient, TreatmentSession session,
    RoundCoordinator round, AIObjectiveManager manager, float priorityModifier)
{
    internal Character Medic { get; } = medic;
    internal Character Patient { get; } = patient;
    internal TreatmentSession Session { get; } = session;
    internal RoundCoordinator Round { get; } = round;
    internal AIObjectiveManager Manager { get; } = manager;
    internal float PriorityModifier { get; } = priorityModifier;
    internal double Now => RoundCoordinator.Now;
    internal float DeltaTime { get; set; }

    /// <summary>NTCS Bot Logistics: an assistant beside the owner, for his trade only (no securing, no surgery).</summary>
    internal MedicRole AssistTrade { get; set; }
    internal bool Assist => AssistTrade != MedicRole.None;
    internal bool IsCurrent => objective.IsCurrent;

    internal ChildState RunChild(string key, Func<AIObjective> factory) => objective.RunChild(key, factory);

    internal void CancelChildren() => objective.CancelChildren();
}
