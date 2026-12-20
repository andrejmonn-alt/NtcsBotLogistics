namespace NtcsBotAi.Core;

public enum HoldAction { Proceed, Pause, HandOver, Stop }

/// <summary>
/// What the bot surgeon does when the patient becomes untouchable in the middle of surgery (surgery design §7.3): the Wait order
/// stops immediately and hands over to the player; a player who advanced the stages took over; a player merely selecting makes it pause alongside, except
/// with critical shock (then it continues, and the step closes).
/// </summary>
public static class SurgeryHold
{
    public static HoldAction Decide(bool playerSelecting, bool playerAdvancedStages, bool waitOrder, bool shockCritical, bool immediateThreat = false) =>
        waitOrder ? HoldAction.Stop
        : playerAdvancedStages ? HoldAction.HandOver
        : playerSelecting && !shockCritical && !immediateThreat ? HoldAction.Pause
        : HoldAction.Proceed;
}
