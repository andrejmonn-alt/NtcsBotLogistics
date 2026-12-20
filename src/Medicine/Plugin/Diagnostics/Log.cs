using Barotrauma.Plugins;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>
/// Log to the game console, in the format <c>[area] message</c> (the game prepends <c>[NtcsBotAi] [NtcsBotAi]</c>).
/// At most one message per area every 5 s; the next one reports how many were suppressed (05 §3).
/// </summary>
internal static class Log
{
    private const double AreaIntervalSeconds = 5;

    private static IDebugConsole? console;
    private static Throttle throttle = new(AreaIntervalSeconds);

    internal static void Attach(IDebugConsole debugConsole) => console = debugConsole;

    internal static void Detach()
    {
        console = null;
        throttle = new(AreaIntervalSeconds);
    }

    internal static void Info(string area, string message) => Write(area, message, null);

    internal static void Warn(string area, string message) => Write(area, message, Color.Orange);

    internal static void Error(string area, string message, Exception? ex = null)
    {
        // The whole exception, stack and all, into the mod's log files (unthrottled: it is what a fix needs).
        if (ex is not null)
        {
            var line = $"[ИИ медика] ОШИБКА в «{area}»: {ex}";
            NtcsLogistics.NtcsLogisticsPlugin.FileLog(NtcsLogistics.NtcsLogisticsPlugin.MedicLogPath, line);
        }
        Write(area, ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}", Color.Red);
    }

    private static void Write(string area, string message, Color? color)
    {
        NtcsLogistics.NtcsLogisticsPlugin.FileLog(NtcsLogistics.NtcsLogisticsPlugin.MedicLogPath, $"[ИИ медика] [{area}] {message}");
        if (console is null || !throttle.TryPass(area, Runtime.RealTime, out var suppressed)) return;
        console.NewMessage(suppressed > 0 ? $"[{area}] {message} (+{suppressed} suppressed)" : $"[{area}] {message}", color);
    }
}
