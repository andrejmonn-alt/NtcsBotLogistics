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
            console.RegisterCommand(CommandName, "ntcslog stock: запасы и план пополнения; ntcslog where <предмет>: где лежит и что считается",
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
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (verb == "stock")
            PrintStock();
        else if (verb == "where" && args.Length > 1)
            PrintWhere(string.Join(" ", args.Skip(1)));
        else
            Print("использование: ntcslog stock | ntcslog where <предмет> (id или название, напр. antidama1 или Морфин)", null);
    }

    /// <summary>Lists every unit of one item in the world and whether the census counts it.</summary>
    private void PrintWhere(string query)
    {
        var prefab = ItemPrefab.Prefabs.FirstOrDefault(p => p.Identifier.Value.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? ItemPrefab.Prefabs.FirstOrDefault(p => p.Name.Value.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (prefab is null)
        {
            Print($"не знаю предмет «{query}»", Color.Orange);
            return;
        }

        var places = Census.Locate(prefab.Identifier.Value);
        Print($"{prefab.Name.Value} ({prefab.Identifier.Value}): " + (places.Count == 0 ? "нигде нет" : "где лежит"), Color.LightBlue);
        foreach (var place in places)
            Print("  " + place, place.Contains(" — не считаю") ? Color.Gray : null);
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

        // Recipes and deconstruct outputs are read each time: cheap enough for a command and a round start, and always match the loaded mods.
        // All shortages are planned against one shared stock, worst first, so two plans never count the same raw material.
        var planner = new Planner(GameRecipes.Load(), salvage: GameSalvage.Load());
        var shortages = lines.Where(l => l.Missing > 0).Select(l => (ItemId: l.ItemId, Wanted: l.Missing)).ToList();
        Print("план пополнения:", Color.LightBlue);
        foreach (var plan in planner.PlanAll(shortages, stock))
        {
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
