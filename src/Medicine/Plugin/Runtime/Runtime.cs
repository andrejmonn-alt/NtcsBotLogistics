using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Plugin state. Plugin scope: cleared in <see cref="Reset"/> on Dispose (05 §1.6).</summary>
internal static class Runtime
{
    /// <summary>Turns on only after composition completes; turns off on degrade or unload.</summary>
    internal static bool Enabled;

    internal static string? DegradedReason;

    internal static bool Degraded => DegradedReason is not null;

    /// <summary>Rescue objectives created by the factory since load.</summary>
    internal static int FactoryHits;

    /// <summary>Names of the bots that received the NtcsBotAi objective, for <c>ntcsbotai status</c>.</summary>
    internal static readonly HashSet<string> InjectedBots = [];

    internal static IMedicalRuntimeProbe? Probe;

    /// <summary>Surgical kit tools through NT's button routine; unavailable turns surgery off.</summary>
    internal static NtSurgeryPort? Surgery;

    /// <summary>Active medical profile, its item inspector and the pack catalog (built in the composition root).</summary>
    internal static IMedicalProfile? Profile;

    internal static IItemInspector? Inspector;

    internal static Catalog? Catalog;

    /// <summary>Policy options, taken from the settings.</summary>
    internal static NtcsBotAiOptions Options => Settings.Options;

    /// <summary>Composed, not degraded and enabled in the settings: only then do the bots treat patients.</summary>
    internal static bool Active => Enabled && Settings.Enabled;

    /// <summary>Facts of the round in progress; <c>null</c> outside a round.</summary>
    internal static RoundCoordinator? Round;

    /// <summary><c>ntcsbotai debug nt-silent</c>: Verify ignores the evidence, to exercise liveness.</summary>
    internal static bool DebugNtSilent;

    /// <summary>Monotonic real time in seconds; does not pause with the game. Used by Guard and Log.</summary>
    internal static double RealTime => Environment.TickCount64 / 1000.0;

    /// <summary>On a multiplayer client NtcsBotAi does not act: the server is the authority (ADR-0010).</summary>
    internal static bool IsMultiplayerClient => GameMain.NetworkMember is { IsClient: true };

    /// <summary>Turns NtcsBotAi off and records the reason; only the first call counts.</summary>
    /// <summary>The circuit breaker degraded the mod: the next round starts fresh (an initialization failure does not).</summary>
    internal static bool DegradedByBreaker;

    internal static void Degrade(string reason, bool byBreaker = false)
    {
        if (Degraded) return;
        Enabled = false;
        DegradedReason = reason;
        DegradedByBreaker = byBreaker;
        Log.Warn("degraded", $"degraded mode: {reason}");
        // Said aloud: a medic who silently stopped treating looked like a bug of its own.
        NtcsLogistics.Ustav.Banner($"ИИ медика отключился{(byBreaker ? " до конца раунда" : "")}: слишком много ошибок. Причина записана в NtcsLogistics_Medic_Server.log.");
    }

    /// <summary>Round start after a circuit-breaker degradation: the breaker lasts for one round.</summary>
    internal static void RecoverFromBreaker()
    {
        if (!Degraded || !DegradedByBreaker) return;
        Guard.Reset();
        Enabled = true;
        DegradedReason = null;
        DegradedByBreaker = false;
        Log.Info("degraded", "circuit breaker reset for the new round");
    }

    internal static void Reset()
    {
        Enabled = false;
        DegradedReason = null;
        DegradedByBreaker = false;
        FactoryHits = 0;
        InjectedBots.Clear();
        Probe = null;
        Surgery = null;
        Profile = null;
        Inspector = null;
        Catalog = null;
        Round = null;
        DebugNtSilent = false;
        Speech.Reset();
        FullPhysics.ReleaseAll();
    }
}
