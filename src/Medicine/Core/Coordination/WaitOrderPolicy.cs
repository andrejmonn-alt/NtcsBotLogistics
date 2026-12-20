namespace NtcsBotAi.Core;

/// <summary>
/// Wait order (ADR-0018, revised in ADR-0020): the bot is untouchable for the others, so as not to interfere with whoever the player is attending.
/// Yields only in the emergency it cannot solve alone: incapacitated, with an immediate threat and no player attending it.
/// </summary>
public static class WaitOrderPolicy
{
    public static bool Yields(bool incapacitated, float maxThreat, bool playerAttending) =>
        incapacitated && maxThreat >= TreatmentSelector.ImmediateThreat && !playerAttending;
}
