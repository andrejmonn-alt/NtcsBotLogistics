namespace NtcsBotAi.Core;

/// <summary>
/// Prognosis without treatment (03 §2.6), computed by the profile: how long until death and how long first aid
/// takes to reverse the cause. Expectant: dies before there is time to reverse it; attended after the recoverable patients.
/// </summary>
public sealed record Prognosis(float SecondsToDeath, float ReversalSeconds)
{
    /// <summary>No death clock running.</summary>
    public static readonly Prognosis Stable = new(float.PositiveInfinity, 0);

    public bool Expectant => SecondsToDeath < ReversalSeconds;
}
