namespace NtcsBotAi.Core;

/// <summary>How the step acts: a surgical kit tool (the routine behind the mod's buttons) or a consumable applied as an item.</summary>
public enum StepAction { KitTool, Item }

/// <summary>
/// A step of a procedure. <c>Done</c> and <c>Ready</c> read the patient: progress is not stored
/// outside the patient, and any surgeon resumes where the other left off.
/// </summary>
public sealed record ProcedureStep
{
    public required string Id { get; init; }
    public required StepAction Action { get; init; }

    /// <summary>KitTool: the id of the kit tool; Item: ids in order of preference.</summary>
    public required string[] Tools { get; init; }

    public required float RequiredSkill { get; init; }
    public required float FailureHarm { get; init; }

    /// <summary>The step has already taken effect at the site.</summary>
    public required Func<PatientSnapshot, BodySite, bool> Done { get; init; }

    /// <summary>Can be done now (including the maturation of the previous step).</summary>
    public Func<PatientSnapshot, BodySite, bool> Ready { get; init; } = (_, _) => true;

    /// <summary>Repeats until <c>Done</c> (the saw adds a little per use).</summary>
    public bool Repeat { get; init; }

    /// <summary>The mod only lets the step act on an operable patient (analgesia or unconsciousness): requests the anesthesia preparation.</summary>
    public bool NeedsAnesthesia { get; init; } = true;

    /// <summary>Repeated step: the measure that each action increases (e.g. the sawed bone), to check the effect.</summary>
    public Func<PatientSnapshot, BodySite, float>? Progress { get; init; }

    /// <summary>Seconds during which this step generates traumatic shock in a conscious patient without deep anesthesia.</summary>
    public float ShockSeconds { get; init; }

    /// <summary>Item step whose tool works only loaded with one of these (the antiseptic sprayer with saline): the surgeon loads it first.</summary>
    public string[]? Content { get; init; }
}

/// <summary>A surgery of a profile: the findings it resolves, the site and the steps (the last one closes).</summary>
public sealed record ProcedureDef
{
    /// <summary>Traumatic shock per second of the open steps, with the patient conscious.</summary>
    public const float ShockPerSecond = 2;

    public required string Id { get; init; }
    public required string[] Treats { get; init; }
    public required Func<Finding, BodySite> Site { get; init; }
    public required IReadOnlyList<ProcedureStep> Steps { get; init; }

    /// <summary>The condition the procedure resolves is still at the site.</summary>
    public required Func<PatientSnapshot, BodySite, bool> Indicated { get; init; }

    /// <summary>Some step is open at the site.</summary>
    public required Func<PatientSnapshot, BodySite, bool> Open { get; init; }

    /// <summary>Life-saving: goes in immediately and accepts a conscious patient with analgesia only if it is short.</summary>
    public bool LifeSaving { get; init; }

    /// <summary>
    /// Replaces the organ whose failure stops the heart or the breath: goes ahead of first aid and is not broken off for it — while the
    /// dead organ is in him, every resuscitation is undone within seconds.
    /// </summary>
    public bool ReplacesVitalOrgan { get; init; }

    /// <summary>Amputation, transplant.</summary>
    public bool Irreversible { get; init; }

    public required string[] RequiredAfflictionIds { get; init; }

    /// <summary>Expected shock in a conscious patient without deep anesthesia.</summary>
    public float ShockLoad => Steps.Sum(s => s.ShockSeconds) * ShockPerSecond;
}
