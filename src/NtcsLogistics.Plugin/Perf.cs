using System.Diagnostics;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// How much time the mod itself takes (the logistics systems and the medic's engine), so that a lag can be put on the mod or off it.
/// Every minute of a round it writes one line to the mod's log: milliseconds per second of game, the worst frame and the five
/// heaviest parts. A single frame where the mod took more than 12 ms is written at once with what took it (at most every 10 s).
/// Costs two timestamps per measured call.
/// Off by default (tester's fix): turned on with "ntcslog perf on", off with "ntcslog perf off"; when off it costs nothing.
/// </summary>
internal static class Perf
{
    private const double ReportSeconds = 60;
    private const double SpikeMs = 12;
    private const double SpikeGapSeconds = 10;

    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
    private static readonly Dictionary<string, (double Total, double Max, int Calls)> parts = new();
    private static readonly Dictionary<string, double> frame = new();
    private static double windowStart = -1, lastSpike = -1, worstFrame;
    private static int frames;
    private static Action<string, Color?> log = (_, _) => { };

    internal static bool Enabled = false;

    internal static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0L;

    internal static void Stop(string part, long started)
    {
        if (!Enabled || started == 0L) return;
        var ms = (Stopwatch.GetTimestamp() - started) * TicksToMs;
        var p = parts.GetValueOrDefault(part);
        parts[part] = (p.Total + ms, Math.Max(p.Max, ms), p.Calls + 1);
        frame[part] = frame.GetValueOrDefault(part) + ms;
    }

    /// <summary>Once per frame, after the mod's update: closes the frame, reports a spike and, every minute, the summary.</summary>
    internal static void EndFrame(Action<string, Color?> print)
    {
        if (!Enabled) return;
        log = print;
        var now = Barotrauma.Timing.TotalTime;
        if (windowStart < 0) windowStart = now;
        frames++;
        var total = 0.0;
        foreach (var v in frame.Values) total += v;
        worstFrame = Math.Max(worstFrame, total);
        if (total >= SpikeMs && now - lastSpike >= SpikeGapSeconds)
        {
            lastSpike = now;
            log($"нагрузка: кадр мода {total:0.0} мс — {Top(frame, 4)}", Color.Orange);
        }
        frame.Clear();
        if (now - windowStart < ReportSeconds) return;
        var seconds = Math.Max(1, now - windowStart);
        var sum = 0.0;
        foreach (var p in parts.Values) sum += p.Total;
        log($"нагрузка мода за {seconds:0} с: {sum / seconds:0.0} мс/с, худший кадр {worstFrame:0.0} мс, кадров {frames} — " +
            Top(parts.ToDictionary(p => p.Key, p => p.Value.Total / seconds), 5, "мс/с"), sum / seconds > 20 ? Color.Orange : null);
        parts.Clear();
        windowStart = now;
        worstFrame = 0;
        frames = 0;
    }

    internal static void Reset()
    {
        parts.Clear();
        frame.Clear();
        windowStart = -1;
        worstFrame = 0;
        frames = 0;
    }

    private static string Top(Dictionary<string, double> costs, int n, string unit = "мс") =>
        string.Join(", ", costs.OrderByDescending(c => c.Value).Take(n).Select(c => $"{c.Key} {c.Value:0.0} {unit}"));
}
