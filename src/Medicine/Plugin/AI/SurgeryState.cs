using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Surgery in progress in a session (surgery design §7.4). The clinical progress comes from the patient (<see cref="ProcedurePlanner"/>):
/// this holds only what the patient does not show: the last action awaiting its effect, the failures, the closing and the pause.
/// </summary>
internal sealed class SurgeryState(string procedureId, BodySite site, bool needsPropofol, bool needsAnalgesia)
{
    internal string ProcedureId { get; } = procedureId;
    internal BodySite Site { get; } = site;

    /// <summary>Anesthesia preparation planned in the choice: what to bring on the preparation trip.</summary>
    internal bool NeedsPropofol { get; } = needsPropofol;
    internal bool NeedsAnalgesia { get; } = needsAnalgesia;

    /// <summary>Kit and consumables already with the surgeon (one trip before opening).</summary>
    internal bool Prepared;

    /// <summary>Item the surgeon is fetching: the same target until picked up.</summary>
    internal int? FetchTarget;

    /// <summary>Some action has already been performed in this surgery (for the speech lines).</summary>
    internal bool Acted;

    /// <summary>Stage of the last action and when it happened: the effect is checked on the patient.</summary>
    internal string? PendingStep;
    internal double ActedAt;

    /// <summary>Measure of the repeated stage before the last action (the saw accumulates on each use).</summary>
    internal float PendingProgress;

    /// <summary>Consecutive failures on the same stage.</summary>
    internal string? FailedStep;
    internal int Failures;

    /// <summary>Only close (suture) and finish: too many failures, high shock, lack of material or anesthesia.</summary>
    internal string? Closing;

    /// <summary>The site was open during this surgery: closed again with the indication still present, the mod did not cure it.</summary>
    internal bool WasOpen;

    /// <summary>Stages present when a player selected the patient: if they change, the player took over.</summary>
    internal HashSet<(string Id, BodySite Site)>? PausedStages;

    /// <summary>When to check first aid again (immediate threat in the middle of surgery).</summary>
    internal double NextFirstAidCheck;

    /// <summary>When the anesthetic or analgesic was last applied.</summary>
    internal double MedicatedAt = double.NegativeInfinity;

    /// <summary>Since when it has been waiting for the anesthesia to rise to a safe level (propofol takes ~47 s in NT).</summary>
    internal double? AnesthesiaWaitSince;

    /// <summary>Operating table settled (patient on it or next to it, or there is no table to use); when the carry to it began.</summary>
    internal bool TableSettled;
    internal double? TableSince;
}
