using NtcsBotAi.Core;

namespace NtcsBotAi;

internal enum SessionStep { Approach, Secure, Acquire, Position, Apply, Verify, Cpr, Surgery, Release, Done }

internal enum OutcomeKind { Completed, Failed, Cancelled, Suspended }

internal readonly record struct SessionOutcome(OutcomeKind Kind, string Reason);

/// <summary>
/// State of a treatment (medic × patient). Survives the game rebuilding the objective;
/// the generation gives the authority: only the current instance touches the session (02 §6.1).
/// </summary>
internal sealed class TreatmentSession(AssignmentKey key)
{
    internal AssignmentKey Key { get; } = key;
    internal int Generation;
    internal SessionStep Step = SessionStep.Approach;
    /// <summary>NTCS Bot Logistics: failed item picks in a row (any item), and when the run began.</summary>
    internal int FailedPicks;
    internal double FailedPicksSince;
    internal double StepStartedAt;

    /// <summary>Smallest distance band (100 units) already reached in this mandate.</summary>
    internal int DistanceBucket = int.MaxValue;

    internal SessionOutcome? Outcome;

    /// <summary>Chosen treatment in progress (intervention, site and item).</summary>
    internal Candidate? Current;

    internal double? ApplyStartedAt;
    internal long? AttemptId;

    internal double AppliedAt;

    internal double NextCprCheck;

    /// <summary>Safe hull chosen by the Secure step.</summary>
    internal int? SafeHullId;

    /// <summary>Drag destinations without a path in this pass through Secure: the next safe one is tried in their place.</summary>
    internal readonly HashSet<int> UnreachableHulls = [];

    /// <summary>The Secure step already ran in this mandate; avoids alternating Secure ↔ Acquire when there is nowhere to carry the patient.</summary>
    internal bool Secured;

    /// <summary>After securing, from when to check the site again.</summary>
    internal double SecureRetryAt;

    /// <summary>The medic went to fetch an oxygen tank for the patient's suit.</summary>
    internal bool FetchingTank;

    /// <summary>No tank in the submarine: only goes back to the suit after this.</summary>
    internal double SuitRetryAt;

    /// <summary>Waiting for a better option to leave the redose window: only selects again from here.</summary>
    internal double NextSelectAt;

    internal bool Waiting;

    /// <summary>Start of the current short wait (cap at <c>AcquireStep.MaxWaitSeconds</c>).</summary>
    internal double WaitingSince;

    internal int CprPumps;

    /// <summary>NTCS Bot Logistics: next look at whether the patient belongs to another medic's trade.</summary>
    internal double NextHandoverCheck;

    /// <summary>NTCS Bot Logistics: when the patient last had a threat to life in hand (no planned operation within a minute of it).</summary>
    internal double LastImmediate = double.NegativeInfinity;

    /// <summary>NTCS Bot Logistics: when this round of securing began, and the patient's hull then (the stall watchdog).</summary>
    internal double SecureSince;
    internal ushort? SecureFromHull;

    /// <summary>Surgery in progress; survives mid-surgery trips to first aid (the lock persists).</summary>
    internal SurgeryState? Surgery;

    /// <summary>Restarts for a new mandate, after the previous one ended.</summary>
    internal void Restart()
    {
        Step = SessionStep.Approach;
        StepStartedAt = 0;
        DistanceBucket = int.MaxValue;
        Outcome = null;
        Current = null;
        ApplyStartedAt = null;
        AttemptId = null;
        CprPumps = 0;
        Surgery = null;
        Secured = false;
        SecureRetryAt = 0;
        FetchingTank = false;
        SuitRetryAt = 0;
        NextSelectAt = 0;
        Waiting = false;
    }
}
