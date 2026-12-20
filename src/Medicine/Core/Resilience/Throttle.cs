namespace NtcsBotAi.Core;

/// <summary>
/// Lets through at most one event per key per interval and counts the suppressed ones.
/// The plugin's log uses it per area (05 §3). Time in seconds, always passed as a parameter.
/// </summary>
public sealed class Throttle(double intervalSeconds)
{
    private readonly Dictionary<string, (double LastPassed, int Suppressed)> keys = new();

    /// <summary>
    /// True if the key's event may go out now. <paramref name="suppressed"/> says how many were suppressed
    /// since the last one that went out.
    /// </summary>
    public bool TryPass(string key, double now, out int suppressed)
    {
        if (keys.TryGetValue(key, out var state) && now - state.LastPassed < intervalSeconds)
        {
            keys[key] = (state.LastPassed, state.Suppressed + 1);
            suppressed = 0;
            return false;
        }
        suppressed = state.Suppressed;
        keys[key] = (now, 0);
        return true;
    }
}
