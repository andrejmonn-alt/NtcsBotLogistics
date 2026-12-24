using Barotrauma.Plugins;
using Barotrauma;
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

    /// <summary>
    /// What the vanilla game lacks of Neurotrauma (its items and afflictions) is no fault there: only into the log file. With
    /// Neurotrauma on, a warning in the console as before.
    /// </summary>
    internal static void WarnMissing(string area, string message)
    {
        if (Barotrauma.ItemPrefab.Prefabs.ContainsKey("surgerysaw".ToIdentifier())) Warn(area, message);
        else NtcsLogistics.NtcsLogisticsPlugin.FileLog(NtcsLogistics.NtcsLogisticsPlugin.MedicLogPath, $"[ИИ медика] [{area}] {message}");
    }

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
