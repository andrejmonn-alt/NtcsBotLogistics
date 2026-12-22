using Barotrauma;
using Barotrauma.Plugins;
using NtcsBotAi.Core;
using NtcsBotAi.Profiles.Neurotrauma;
using System.Reflection;

namespace NtcsBotAi;

/// <summary>
/// Plugin entry point, instantiated by the game's loader, and composition root:
/// the only place that requests services from the game (02 §4.3).
/// </summary>
/// <remarks>In NTCS Bot Logistics this is not a plugin of its own: NtcsLogisticsPlugin starts and stops it.</remarks>
internal sealed class NtcsBotAiPlugin
{
#if SERVER
    /// <summary>Game side this DLL was compiled for.</summary>
    internal const string Side = "Server";
#else
    /// <summary>Game side this DLL was compiled for.</summary>
    internal const string Side = "Client";
#endif

    /// <summary>While the probe is heuristic, retry every 30 s (02 §5).</summary>
    private const double ProbeRetrySeconds = 30;

    /// <summary>Assembly version (the same as <c>modversion</c> in filelist.xml).</summary>
    internal static string Version => typeof(NtcsBotAiPlugin).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// <summary>Barotrauma version this DLL was compiled against (<c>GameVersion</c> in the assembly metadata).</summary>
    internal static string BuiltFor => typeof(NtcsBotAiPlugin).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "GameVersion")?.Value ?? "?";

    private IDebugConsole? console;
    private ISimpleHookService? hooks;
    private PluginRoundStartedDelegate? onRoundStarted;
    private PluginOnPreUpdateDelegate? onPreUpdate;
    private PluginRoundEndedDelegate? onRoundEnded;
    private PluginOnCharacterCreated? onCharacterCreated;
    private PluginHumanCPRSuccessDelegate? onCprSuccess;
    private PluginHumanCPRFailedDelegate? onCprFailed;
    private Action? preUpdate;
    private double nextProbeRetry;

    public void Init()
    {
        try
        {
            console = PluginServiceProvider.GetService<IDebugConsole>();
            Log.Attach(console);
            Commands.Register(console);
            // The host mod's settings service when there is one: two services of one package would save over each other's file.
            Settings.Register(NtcsLogistics.ModSettings.Service ?? PluginServiceProvider.GetService<ISettingsService>());

            // Before anything is handed to the game: a changed game API turns the mod off whole, with the reason (ADR-0023).
            if (!GameApiMatches()) return;
            Compose();
        }
        catch (Exception ex)
        {
            // A composition failure degrades immediately (02 §9); whatever was already registered stays inert with Enabled off.
            Runtime.Degrade($"initialization failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Every game type and member this DLL references must resolve in the running game. A game update that changed one
    /// (1.15.38 added a parameter to HumanAIController.IsFriendly) would otherwise fail at each call, with bots doing nothing.
    /// </summary>
    private static bool GameApiMatches()
    {
        var report = LinkCheck.Run(typeof(NtcsBotAiPlugin).Module);
        var game = GameMain.Version?.ToString() ?? "?";
        if (report.Unresolved.Count == 0)
        {
            Log.Info("compat", $"built for Barotrauma {BuiltFor}, running on {game}: {report.Resolved} references resolved");
            return true;
        }
        Log.Error("compat", $"missing in Barotrauma {game}: {string.Join("; ", report.Unresolved)}");
        Runtime.Degrade($"this build is for Barotrauma {BuiltFor}, and {report.Unresolved.Count} game members it uses changed in {game}: update NTCS Bot AI Support");
        return false;
    }

    // Separate and never inlined: the runtime compiles it, resolving the game members it uses, only after the check above.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void Compose()
    {
        // Active medical profile, its item inspector and the pack catalog (validated every round).
        Runtime.Profile = new NeurotraumaProfile();
        Runtime.Inspector = new NtItemInspector();
        Runtime.Catalog = Catalog.From(Runtime.Profile.Packs);

        // NT's C# loads after this plugin (LuaCs loads it later): the probe starts heuristic and retries.
        Runtime.Probe = NtProbe.Create();
        Runtime.Surgery = NtSurgeryPort.Create();
        preUpdate = PreUpdate;
        onPreUpdate = _ => Guard.Run("frame", preUpdate);
        onRoundStarted = _ => Guard.Run("round", OnRoundStarted);
        onRoundEnded = _ => Guard.Run("round", OnRoundEnded);
        onCharacterCreated = c => Guard.Run("character", () => Runtime.Round?.OnCharacterCreated(c));
        onCprSuccess = (anim, target) => Guard.Run("cpr", () => OnCpr(anim, target, success: true));
        onCprFailed = (anim, target) => Guard.Run("cpr", () => OnCpr(anim, target, success: false));
        hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook(onPreUpdate);
        hooks.RegisterHook(onRoundStarted);
        hooks.RegisterHook(onRoundEnded);
        hooks.RegisterHook(onCharacterCreated);
        hooks.RegisterHook(onCprSuccess);
        hooks.RegisterHook(onCprFailed);

        PluginServiceProvider.GetService<IAIObjectiveRegistrar>().RegisterObjectiveFactory(new RescueFactory());

        Runtime.Enabled = true;
        Log.Info("plugin", $"loaded ({Side}) v{Version}; {string.Join("; ", Runtime.Probe.DiagnosticLines())}");
    }

    public void OnContentLoaded() { }

    public void Dispose()
    {
        Runtime.Enabled = false;
        Guard.Run("unload", () => Runtime.Round?.EndAll("NtcsBotAi unloaded"));
        Guard.Run("unload", Unloader.RemoveOurObjectives);
        Guard.Run("unload", () =>
        {
            if (onPreUpdate is not null) hooks?.DeregisterHook(onPreUpdate);
            if (onRoundStarted is not null) hooks?.DeregisterHook(onRoundStarted);
            if (onRoundEnded is not null) hooks?.DeregisterHook(onRoundEnded);
            if (onCharacterCreated is not null) hooks?.DeregisterHook(onCharacterCreated);
            if (onCprSuccess is not null) hooks?.DeregisterHook(onCprSuccess);
            if (onCprFailed is not null) hooks?.DeregisterHook(onCprFailed);
        });
        Guard.Run("unload", () =>
        {
            if (console is not null) Commands.Unregister(console);
        });

        // The final cleanup always runs, even if a step above failed.
        Settings.Detach();
        Runtime.Reset();
        Guard.Reset();
        Log.Detach();
        console = null;
        hooks = null;
        onRoundStarted = null;
        onPreUpdate = null;
        onRoundEnded = null;
        onCharacterCreated = null;
        onCprSuccess = null;
        onCprFailed = null;
        preUpdate = null;
    }

    // A new round ends the previous one: on the server RoundEnded may never arrive.
    private static void OnRoundStarted()
    {
        if (Runtime.IsMultiplayerClient) return;
        Runtime.Round?.EndAll("new round");
        if (Runtime.Catalog is null || Runtime.Profile is null) return;
        // Character IDs repeat between rounds: the physics held from the previous round is released first.
        FullPhysics.ReleaseAll();
        Runtime.RecoverFromBreaker();
        // A debug switch from the previous round does not carry over.
        Runtime.DebugNtSilent = false;
        Runtime.Round = new RoundCoordinator(Runtime.Catalog);
        if (Readiness.PackageEnabled(Runtime.Profile.ContentPackageName, out var version) && !Runtime.Profile.SupportedVersions.Contains(version ?? ""))
            Log.Warn("profile", $"{Runtime.Profile.ContentPackageName} {version} not tested; supported versions: {string.Join(", ", Runtime.Profile.SupportedVersions)}");
        Runtime.Probe?.Rediscover();
        // Always again: NT may have been reloaded into a new assembly between rounds.
        Runtime.Surgery?.Discover();
    }

    private static void OnCpr(HumanoidAnimController anim, Character target, bool success)
    {
        if (!Runtime.IsMultiplayerClient) Runtime.Round?.OnCpr(anim.Character, target, success);
    }

    private static void OnRoundEnded()
    {
        Runtime.Round?.EndAll("end of round");
        Runtime.Round = null;
    }

    // Runs every frame: no allocation.
    private void PreUpdate()
    {
        if (Runtime.IsMultiplayerClient) return;
        Runtime.Round?.Tick();
        if (Runtime.Probe?.Mode != ProbeModes.Heuristic && Runtime.Surgery?.Available != false) return;
        var now = Runtime.RealTime;
        if (now < nextProbeRetry) return;
        nextProbeRetry = now + ProbeRetrySeconds;
        Runtime.Probe?.RetryIfHeuristic();
        Runtime.Surgery?.RetryIfUnavailable();
    }
}
