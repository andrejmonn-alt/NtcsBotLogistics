using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Protects every entry point called by the game: catches, logs and counts exceptions.
/// More than 20 exceptions in 60 s degrade NtcsBotAi (02 §9).
/// </summary>
internal static class Guard
{
    private const int BreakerLimit = 20;
    private const double BreakerWindowSeconds = 60;

    private static CircuitBreaker breaker = new(BreakerLimit, BreakerWindowSeconds);

    internal static void Run(string where, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            OnException(where, ex);
        }
    }

    internal static T Run<T>(string where, Func<T> func, T fallback)
    {
        try
        {
            return func();
        }
        catch (Exception ex)
        {
            OnException(where, ex);
            return fallback;
        }
    }

    internal static void Reset() => breaker = new(BreakerLimit, BreakerWindowSeconds);

    private static void OnException(string where, Exception ex)
    {
        // The log is throttled per area; the circuit breaker count is not.
        Log.Error(where, "exception caught", ex);
        if (breaker.RecordFailure(Runtime.RealTime))
            Runtime.Degrade($"more than {BreakerLimit} exceptions in {BreakerWindowSeconds} s (the last in \"{where}\")", byBreaker: true);
    }
}
