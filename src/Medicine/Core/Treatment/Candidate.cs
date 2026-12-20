namespace NtcsBotAi.Core;

/// <summary>
/// A viable option: intervention, finding, site and item. <c>EtrSeconds</c> is the expected time until the effect
/// (the intervention's ETR, if it has one; otherwise time to hand + application). <c>Content</c>: the content to load into the item before use
/// (e.g. the tank of the empty BVM); the <c>Item</c> already accounts for it and for the preparation time.
/// </summary>
public sealed record Candidate(InterventionDef Intervention, Finding Finding, BodySite Site, ItemOption? Item, float Score, float EtrSeconds,
    ItemOption? Content = null);

/// <summary>
/// Result of the selection. <c>Ranked</c> holds the viable candidates of the winning band, in score order;
/// <c>Rejected</c>, each rejection with its reason. <c>Escalation</c>: the surgery notice (03 §10). <c>Viable</c>: all viable ones, of
/// any band. <c>Waiting</c>: no choice now because a better option leaves the redose window in seconds.
/// </summary>
public sealed record Selection(Candidate? Chosen, IReadOnlyList<Candidate> Ranked, IReadOnlyList<(string Id, string Reason)> Rejected, string? Escalation = null,
    IReadOnlyList<Candidate>? Viable = null, bool Waiting = false);
