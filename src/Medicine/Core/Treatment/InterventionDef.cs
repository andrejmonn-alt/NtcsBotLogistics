namespace NtcsBotAi.Core;

/// <summary>What a blocker can see to refuse an intervention.</summary>
public readonly record struct BlockerContext(PatientSnapshot Patient, BodySite Site, ItemOption? Item, MedicProfile Medic);

/// <summary>
/// What the calculation of expected time to reversal can see (the <c>Finding</c> says whether it is arrest or fibrillation). <c>LockedOut</c> says whether
/// an intervention (by id) is in the redose window: an alternative only counts if it can be used now.
/// </summary>
public readonly record struct EtrContext(Finding Finding, PatientSnapshot Patient, MedicProfile Medic, ItemOption? Item, IReadOnlyList<ItemOption> AllItems,
    Func<string, bool>? LockedOut = null);

/// <summary>An intervention of a profile, with the normative values of 03 §8.</summary>
public sealed record InterventionDef
{
    public required string Id { get; init; }
    public required string[] Treats { get; init; }

    /// <summary>Items in order of preference; empty = no item.</summary>
    public required string[] ItemIds { get; init; }

    public required SkillFormula Formula { get; init; }
    public required float RequiredSkill { get; init; }
    public required float Benefit { get; init; }
    public required float FailureHarm { get; init; }
    public required float ApplySeconds { get; init; }
    public float DeliverySeconds { get; init; }
    public float RedoseSeconds { get; init; }

    /// <summary>The benefit depends on the mod's physiological processing: disabled in restricted mode.</summary>
    public bool NeedsModProcessing { get; init; }

    /// <summary>Refuses the intervention when the patient is worse than this limit (<c>null</c> = no limit).</summary>
    public TriageCategory? MaxPatientCategory { get; init; }

    public required string[] RequiredAfflictionIds { get; init; }
    public Func<Finding, BodySite> TargetSite { get; init; } = finding => finding.Site;

    /// <summary>
    /// Item → contents accepted inside it, any one will do (tank in the BVM, battery in the AED); empty when there are none. Spent content
    /// counts as absent, and the empty item can be prepared with a content at hand (03 §4).
    /// </summary>
    public IReadOnlyDictionary<string, string[]> RequiredContent { get; init; } = new Dictionary<string, string[]>();

    /// <summary>Execution depends on the medical mod's handler: disabled when the mod is "unresponsive".</summary>
    public bool UsesProfileHandler { get; init; }

    /// <summary>The item is not consumed on use (a tool: wrench, defibrillator, BVM): one unit is enough for several applications.</summary>
    public bool ReusableItem { get; init; }

    /// <summary>
    /// Worth of what the intervention consumes (ADR-0022): sets the reserve of its items and the price of an optional treatment. A reusable tool
    /// uses it as the price of the procedure itself (e.g. the trauma of the tweezers).
    /// </summary>
    public SupplyClass Supply { get; init; } = SupplyClass.Lifesaving;

    /// <summary>Reason to refuse, or <c>null</c>.</summary>
    public Func<BlockerContext, string?> Blocker { get; init; } = _ => null;

    /// <summary>Expected time to reversal (resuscitation); <c>null</c> = not feasible. Absent in the other interventions.</summary>
    public Func<EtrContext, float?>? Etr { get; init; }

    public required Func<EvidenceInput, ExecutionSignal> Evidence { get; init; }
}
