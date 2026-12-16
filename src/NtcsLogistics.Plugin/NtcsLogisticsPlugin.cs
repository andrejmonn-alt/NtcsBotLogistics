using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Plugin entry point, created by the game's plugin loader.
/// Stage 2: at round start, and on the console command <c>ntcslog stock</c>, counts the medical stock on the crew's submarine
/// and prints what is missing against the norms. The bot does nothing yet.
/// </summary>
public sealed class NtcsLogisticsPlugin : IBarotraumaPlugin
{
#if SERVER
    internal const string Side = "Server";
#else
    internal const string Side = "Client";
#endif

    private const string CommandName = "ntcslog";

    internal static string Version => typeof(NtcsLogisticsPlugin).Assembly.GetName().Version?.ToString(3) ?? "?";

    private IDebugConsole? console;
    private ISimpleHookService? hooks;
    private PluginRoundStartedDelegate? onRoundStarted;

    public void Init()
    {
        console = PluginServiceProvider.GetService<IDebugConsole>();
        try
        {
            console.RegisterCommand(CommandName, "ntcslog stock: medical stock on the submarine against the norms", CommandFlags.None,
                args => Safe("command", () => RunCommand(args)));

            hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            onRoundStarted = _ => Safe("round", PrintStock);
            hooks.RegisterHook(onRoundStarted);

            Print($"v{Version} ({Side}) loaded", Color.LightGreen);
        }
        catch (Exception ex)
        {
            // Never take the game down: report and stay inert.
            Print($"failed to start: {ex.GetType().Name}: {ex.Message}", Color.Red);
        }
    }

    public void OnContentLoaded() { }

    public void Dispose()
    {
        Safe("unload", () =>
        {
            if (onRoundStarted is not null) hooks?.DeregisterHook(onRoundStarted);
            console?.DeregisterCommand(CommandName);
        });
        onRoundStarted = null;
        hooks = null;
        console = null;
    }

    private void RunCommand(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("stock", StringComparison.OrdinalIgnoreCase))
            PrintStock();
        else
            Print("usage: ntcslog stock", null);
    }

    private void PrintStock()
    {
        var norms = MedicalNorms.Default;
        var stock = Census.CountOwnSub(norms.Targets.Keys.ToList());
        if (stock is null)
        {
            Print("no submarine: start a round first", null);
            return;
        }

        var lines = StockReport.Build(norms, stock);
        var short_ = lines.Count(l => l.Missing > 0);
        Print(short_ == 0 ? "stock: everything at norm" : $"stock: {short_} item(s) below norm", short_ == 0 ? Color.LightGreen : Color.Orange);
        foreach (var line in lines)
            Print("  " + StockReport.Format(line, Census.DisplayName(line.ItemId)), line.Missing > 0 ? Color.Orange : null);
    }

    /// <summary>The game already prefixes the package name, so messages carry no tag of their own.</summary>
    private void Print(string message, Color? color) => console?.NewMessage(message, color);

    /// <summary>Runs a game callback; an exception is printed instead of crashing the game.</summary>
    private void Safe(string area, Action action)
    {
        try { action(); }
        catch (Exception ex) { Print($"[{area}] {ex.GetType().Name}: {ex.Message}", Color.Red); }
    }
}
