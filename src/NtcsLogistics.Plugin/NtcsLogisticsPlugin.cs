using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Plugin entry point, created by the game's plugin loader.
/// Stage 3: at round start, and on <c>ntcslog stock</c>, counts the medical stock on the crew's submarine, prints it against the norms
/// and, for each shortage, a plan built from the game's real recipes (what to make where, from what, and what has to be bought).
/// The bot does nothing yet.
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
            console.RegisterCommand(CommandName, "ntcslog stock: запасы медицины на подлодке, нормы и план пополнения",
                // Read-only report: run it where it was typed. Relayed to the server (the default), its answer went to the server console,
                // which a host playing from the menu never sees.
                CommandFlags.DoNotRelayToServer,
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
            Print("использование: ntcslog stock", null);
    }

    private void PrintStock()
    {
        var norms = MedicalNorms.Default;
        var stock = Census.CountOwnSub();
        if (stock is null)
        {
            Print("нет подлодки: сначала начни раунд", null);
            return;
        }

        var lines = StockReport.Build(norms, stock);
        var shortCount = lines.Count(l => l.Missing > 0);
        Print(shortCount == 0 ? "запасы: всё в норме" : $"запасы: ниже нормы {shortCount} поз.", shortCount == 0 ? Color.LightGreen : Color.Orange);
        foreach (var line in lines)
            Print("  " + StockReport.Format(line, Census.DisplayName(line.ItemId)), line.Missing > 0 ? Color.Orange : null);

        if (shortCount == 0) return;

        // Recipes are read each time: cheap enough for a command and a round start, and always matches the loaded mods.
        var planner = new Planner(GameRecipes.Load());
        Print("план пополнения:", Color.LightBlue);
        foreach (var line in lines.Where(l => l.Missing > 0))
        {
            var plan = planner.Plan(line.ItemId, line.Missing, stock);
            Print("  " + PlanText.Header(plan, Census.DisplayName), plan.Complete ? Color.LightGreen : Color.Orange);
            foreach (var step in PlanText.Steps(plan, Census.DisplayName))
                Print("    " + step, null);
        }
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
