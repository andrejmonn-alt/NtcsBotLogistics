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

    // NTCS Bot Logistics: every guarded entry point is also timed (NtcsLogistics.Perf), so the mod's load can be told apart.
    internal static void Run(string where, Action action)
    {
        var t = NtcsLogistics.Perf.Start();
        try
        {
            action();
        }
        catch (Exception ex)
        {
            OnException(where, ex);
        }
        finally { NtcsLogistics.Perf.Stop(Part(where), t); }
    }

    internal static T Run<T>(string where, Func<T> func, T fallback)
    {
        var t = NtcsLogistics.Perf.Start();
        try
        {
            return func();
        }
        catch (Exception ex)
        {
            OnException(where, ex);
            return fallback;
        }
        finally { NtcsLogistics.Perf.Stop(Part(where), t); }
    }

    private static readonly Dictionary<string, string> parts = new();
    private static string Part(string where) => parts.TryGetValue(where, out var p) ? p : parts[where] = "медик:" + where;

    internal static void Reset() => breaker = new(BreakerLimit, BreakerWindowSeconds);

    private static void OnException(string where, Exception ex)
    {
        // The log is throttled per area; the circuit breaker count is not.
        Log.Error(where, "exception caught", ex);
        if (breaker.RecordFailure(Runtime.RealTime))
            Runtime.Degrade($"more than {BreakerLimit} exceptions in {BreakerWindowSeconds} s (the last in \"{where}\")", byBreaker: true);
    }
}
