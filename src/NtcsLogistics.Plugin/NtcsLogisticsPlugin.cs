using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Plugin entry point, created by the game's plugin loader.
/// Stage 0 of the plan: proves the mod loads and prints its version to the console. No behaviour yet.
/// </summary>
public sealed class NtcsLogisticsPlugin : IBarotraumaPlugin
{
#if SERVER
    internal const string Side = "Server";
#else
    internal const string Side = "Client";
#endif

    internal static string Version => typeof(NtcsLogisticsPlugin).Assembly.GetName().Version?.ToString(3) ?? "?";

    private IDebugConsole? console;

    public void Init()
    {
        console = PluginServiceProvider.GetService<IDebugConsole>();
        console.NewMessage($"[NtcsLogistics] v{Version} ({Side}) loaded", Color.LightGreen);
    }

    public void OnContentLoaded() { }

    public void Dispose()
    {
        console = null;
    }
}
