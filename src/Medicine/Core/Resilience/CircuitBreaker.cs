namespace NtcsBotAi.Core;

/// <summary>
/// Counts failures in a sliding window and trips when the total exceeds the limit.
/// The plugin's <see cref="Guard"/> uses it to degrade the mod (02 §9). Time in seconds, always passed as a parameter.
/// </summary>
public sealed class CircuitBreaker(int limit, double windowSeconds)
{
    private readonly Queue<double> failures = new();

    /// <summary>Records a failure at instant <paramref name="now"/>. Returns true if the failures in the window exceeded <c>limit</c>.</summary>
    public bool RecordFailure(double now)
    {
        failures.Enqueue(now);
        while (failures.Count > 0 && now - failures.Peek() >= windowSeconds) failures.Dequeue();
        return failures.Count > limit;
    }
}
