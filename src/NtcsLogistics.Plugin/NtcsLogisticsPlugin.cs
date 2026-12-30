using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Plugin entry point, created by the game's plugin loader.
/// Counts the medical stock on the crew's submarine against the norms and plans the top-up from the game's real recipes and deconstruct
/// outputs (round start, <c>ntcslog stock</c>). Where the bots' AI runs, an idle medic bot is sent to fabricate what it can (<see cref="Logistics"/>).
/// </summary>
public sealed class NtcsLogisticsPlugin : IBarotraumaPlugin
{
#if SERVER
    internal const string Side = "Server";
#else
    internal const string Side = "Client";
#endif

    private const string CommandName = "ntcslog";

    /// <summary>The mod's version as its filelist says (modversion); the assembly's own number was never kept up.</summary>
    /// Read once and kept (tester's fix: it was read from disk on every call).
    internal static string Version
    {
        get
        {
            if (cachedVersion != null) return cachedVersion;
            try
            {
                if (Ustav.ModDir() is { } dir)
                {
                    var file = System.IO.Path.Combine(dir, "filelist.xml");
                    var v = System.Xml.Linq.XDocument.Load(file).Root?.Attribute("modversion")?.Value;
                    if (!string.IsNullOrEmpty(v))
                    {
                        cachedVersion = v;
                        return v;
                    }
                }
            }
            catch { /* fall back */ }
            cachedVersion = typeof(NtcsLogisticsPlugin).Assembly.GetName().Version?.ToString(3) ?? "?";
            return cachedVersion;
        }
    }

    private static string? cachedVersion;

    private IDebugConsole? console;
    private ISimpleHookService? hooks;
    private PluginRoundStartedDelegate? onRoundStarted;
    private PluginOnPostUpdateDelegate? onPostUpdate;
    private PluginRoundEndedDelegate? onRoundEnded;
    private PluginCampaignSaveDelegate? onCampaignSave;
    private PluginCampaignLoadDelegate? onCampaignLoad;
    private Logistics? logistics;

    /// <summary>The bots' medical engine (from NTCS Bot AI Support, MIT — see src/Medicine), started and stopped with this plugin.</summary>
    private NtcsBotAi.NtcsBotAiPlugin? medicine;

    public void Init()
    {
        console = PluginServiceProvider.GetService<IDebugConsole>();
        // One settings service for the mod, taken before the medical engine starts (it registers its settings in the same one).
        try { ModSettings.Take(); ModSettings.Register(); } catch (Exception ex) { Print($"настройки мода: {ex.Message}", Color.Orange); }
        StartMedicine();
        Suits.Patch();
        Wanted.Patch();
        Amputation.Patch();
        NtcsBotAi.TreatProbe.Patch();
        BedPose.Patch();
        FarFire.Patch();
        OfficerArms.Patch();
        Inspection.Patch();
        Addict.Patch();
        Prisoners.Patch();
        Ranks.Patch();
#if CLIENT
        Chatter.Patch();
#endif
        Rkkf.PatchMissionMode();
        BotArrival.Patch();
        try
        {
            console.RegisterCommand(CommandName, "ntcslog stock | where | craft | blood | fund | bodies | outpost | mine [wreck] | eng | nav [on/off] | sec | captain [test] | rkkf [spawn/cult] | storm [start/stop] | sweep [start/stop] | addict [имя стадия] | medal [имя] | awards [имя] | awards give имя награда | auto on/off | stop — логистика ботов",
                // Read-only report: run it where it was typed. Relayed to the server (the default), its answer went to the server console,
                // which a host playing from the menu never sees.
                CommandFlags.DoNotRelayToServer,
                args => Safe("command", () =>
                {
                    answering = true;
                    try { RunCommand(args); }
                    finally { answering = false; }
                }));

            hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            var loop = logistics = new Logistics(Print);
            Ustav.Alarm.Print = Print;
            onRoundStarted = _ => Safe("round", () =>
            {
                loop.OnRoundStarted();
                // Only into the log file: thirty lines of what is short filled the console every round (ntcslog stock shows them).
                PrintStock(quiet: true);
            });
            hooks.RegisterHook(onRoundStarted);

            onPostUpdate = dt =>
            {
#if CLIENT
                Safe("monitor", () => Monitor.Update(dt));
#endif
                Safe("update", () => loop.Update(dt));
                Safe("autonomy", () => Autonomy.Update(dt));
            };
            hooks.RegisterHook(onPostUpdate);

            // The medical fund: 5% of mission rewards at the end of a round; kept in the campaign save.
            onRoundEnded = _ => Safe("round end", () =>
            {
                Airlocks.Reset();
                Exits.Reset();
                Brig.Reset();
                Guard.Reset();
                Wanted.ClearHullWatches();
                Payroll.ClearWalls();
                PatrolVisit.ClearWalls();
                Sobering.Unwatch();
#if CLIENT
                Monitor.StopAll();
#endif
                SubCache.Clear();
                NtcsBotAi.ItemFinder.Clear();
                if (Logistics.RunsAi) Rkkf.OnRoundEnded();
                if (Logistics.RunsAi) Payroll.OnRoundEnded();
                if (Logistics.RunsAi && Ledger.OnRoundEnded() is { } line) Print(line, Color.LightGreen);
                Ledger.Shutdown();
                RkkfVisit.Shutdown();
            });
            hooks.RegisterHook(onRoundEnded);
            onCampaignSave = (_, save) => Safe("save", () => Ledger.Save(save));
            hooks.RegisterHook(onCampaignSave);
            onCampaignLoad = (mode, loaded, _) => Safe("load", () =>
            {
                Ledger.Load(loaded.TryUnwrap(out var element) ? element : null);
                Ledger.Campaign = mode;
            });
            hooks.RegisterHook(onCampaignLoad);

            Print($"v{Version} ({Side}) loaded; скафандры: {Suits.Status}; орудия: {FarFire.Status}; {Prisoners.Status}; {OfficerArms.Status}; {Addict.Status}", Color.LightGreen);
        }
        catch (Exception ex)
        {
            // Never take the game down: report and stay inert.
            Print($"failed to start: {ex.GetType().Name}: {ex.Message}", Color.Red);
        }
    }

    public void OnContentLoaded() { }

    /// <summary>
    /// The medical engine runs from this mod. If the original NTCS Bot AI Support is still enabled, it stays off here (two engines
    /// would treat the same patient) and the console says to disable the original.
    /// </summary>
    private void StartMedicine()
    {
        var original = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "NtcsBotAi");
        if (original)
        {
            Print("[NTCS Bot Logistics] включён отдельный мод NTCS Bot AI Support — медицина ботов из NTCS Bot Logistics не запущена. Выключи NTCS Bot AI Support в списке модов.", Color.Orange);
            return;
        }
        try
        {
            medicine = new NtcsBotAi.NtcsBotAiPlugin();
            medicine.Init();
        }
        catch (Exception ex)
        {
            Print($"[NTCS Bot Logistics] медицина ботов не запустилась: {ex.GetType().Name}: {ex.Message}", Color.Red);
            medicine = null;
        }
    }

    public void Dispose()
    {
        Suits.Unpatch();
#if CLIENT
        Chatter.Unpatch();
#endif
        Wanted.Unpatch();
        Amputation.Unpatch();
        NtcsBotAi.TreatProbe.Unpatch();
        BedPose.Unpatch();
        FarFire.Unpatch();
        OfficerArms.Unpatch();
        Inspection.Unpatch();
        Addict.Unpatch();
        Prisoners.Unpatch();
        Ranks.Unpatch();
        try { BotArrival.Unpatch(); } catch { /* closing */ }
        try { Rkkf.UnpatchMissionMode(); } catch { /* closing */ }
#if CLIENT
        try { Ustav.Alarm.Dispose(); } catch { /* closing */ }
#endif
        try { Esteem.Shutdown(); } catch { /* closing */ }
        try { Ledger.Shutdown(); } catch { /* closing */ }
        try { RkkfVisit.Shutdown(); } catch { /* closing */ }
        // Handlers on the game's walls and characters, and delayed actions in the game's coroutines: each would hold the plugin in memory.
        try { Payroll.ClearWalls(); } catch { /* closing */ }
        try { PatrolVisit.ClearWalls(); } catch { /* closing */ }
        try { Sobering.Unwatch(); } catch { /* closing */ }
        try { Later.StopAll(); } catch { /* closing */ }
        try { SteamPipes.Reset(); } catch { /* closing */ }   // no handles on Submarine Tilt's types
#if CLIENT
        try { Monitor.StopAll(); } catch { /* closing */ }
#endif
        try
        {
            SubCache.Clear();
            NtcsBotAi.ItemFinder.Clear();
            Perf.Reset();
        }
        catch { /* closing */ }
        try { medicine?.Dispose(); } catch { /* the engine cleans up on its own as far as it can */ }
        // The bots' objectives from this mod (arrests, salvage, posts…): also when the medical engine did not start.
        try { NtcsBotAi.Unloader.RemoveOurObjectives(); } catch { /* closing */ }
        ModSettings.Detach();
        medicine = null;
        Safe("unload", () =>
        {
            if (onRoundStarted is not null) hooks?.DeregisterHook(onRoundStarted);
            if (onPostUpdate is not null) hooks?.DeregisterHook(onPostUpdate);
            Airlocks.Reset();
            Exits.Reset();
            Brig.Reset();
            Guard.Reset();
            if (onRoundEnded is not null) hooks?.DeregisterHook(onRoundEnded);
            if (onCampaignSave is not null) hooks?.DeregisterHook(onCampaignSave);
            if (onCampaignLoad is not null) hooks?.DeregisterHook(onCampaignLoad);
            logistics?.StopAll();
            console?.DeregisterCommand(CommandName);
        });
        FlushLogsSync();
        onRoundStarted = null;
        onPostUpdate = null;
        onRoundEnded = null;
        onCampaignSave = null;
        onCampaignLoad = null;
        logistics = null;
        hooks = null;
        console = null;
    }

    private void RunCommand(string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (verb == "stock")
            PrintStock();
        else if (verb == "perf")
        {
            if (args.Length > 1)
            {
                Perf.Enabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                if (!Perf.Enabled) Perf.Reset();
            }
            Print(Perf.Enabled ? "профайлер мода включён" : "профайлер мода выключен (ntcslog perf on/off)", Color.LightBlue);
        }
        else if (verb == "alarm")
            Print(Ustav.Alarm.Test(), Color.Orange);
        else if (verb == "where" && args.Length > 1)
            PrintWhere(string.Join(" ", args.Skip(1)));
        else if (verb is "craft" or "auto" or "stop" or "outpost" or "fund" or "pay" or "rep" or "morale" or "bodies" or "mine" or "eng" or "nav" or "sec" or "captain" or "rkkf" or "storm" or "sweep" or "life" or "ammo" or "rank" or "addict" or "medal" or "awards" && !Logistics.RunsAi)
            Print("в мультиплеере ботами управляет сервер: там авто-режим включён сам", Color.Orange);
        else if (verb == "craft" && logistics is not null)
        {
            var (assigned, message) = logistics.Tick();
            Print(message, assigned ? Color.LightGreen : Color.Orange);
        }
        else if (verb == "auto" && logistics is not null && args.Length > 1)
        {
            logistics.Enabled = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            Print(logistics.Enabled ? "авто-крафт включён" : "авто-крафт выключен", null);
        }
        else if (verb == "blood")
        {
            if (Blood.Known.Count == 0)
                Print("группы крови ещё не известны: нужен гематологический анализатор на борту и время у медика", null);
            foreach (var (name, type) in Blood.Known.OrderBy(k => k.Key))
                Print($"  {name}: {Blood.Label(type)}", type == "o_negative" ? Color.LightGreen : null);
        }
        else if (verb == "bodies" && logistics is not null)
        {
            foreach (var line in logistics.DescribeBodies()) Print(line, null);
        }
        else if (verb == "nav")
        {
            var rest = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            if (rest is "on" or "off") Navigator.Enabled = rest == "on";
            Print(Navigator.Describe(), null);
        }
        else if (verb == "rkkf")
        {
            if (args.Length > 1 && args[1].Equals("spawn", StringComparison.OrdinalIgnoreCase))
                Print(Rkkf.Spawn(args.Length > 2 ? string.Join(" ", args.Skip(2)) : null, Print), null);
            else if (args.Length > 1 && args[1].Equals("cult", StringComparison.OrdinalIgnoreCase))
            {
                Rkkf.CultCalled = true;
                Print("Церковь Хаска: «Квизах» выйдет на следующем переходе (в режиме миссий — в следующем раунде)", null);
            }
            else foreach (var line in Rkkf.Describe()) Print(line, null);
        }
        else if (verb == "sweep")
        {
            var rest = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            if (rest is "start" or "stop") Print(Sweep.FromConsole(rest), Color.OrangeRed);
            else foreach (var line in Sweep.Describe()) Print(line, null);
        }
        else if (verb == "storm")
        {
            var rest = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            if (rest == "start") Print(Storm.StartFromConsole(), Color.OrangeRed);
            else if (rest == "stop") Print(Storm.Stop("приказ из консоли"), Color.OrangeRed);
            else foreach (var line in Storm.Describe()) Print(line, null);
        }
        else if (verb == "captain")
        {
            Print(args.Length > 1 && args[1].Equals("test", StringComparison.OrdinalIgnoreCase) ? Captain.StartTest() : Captain.Describe(), null);
        }
        else if (verb == "sec")
        {
            foreach (var line in Security.Describe()) Print(line, null);
        }
        else if (verb == "eng")
        {
            if (Submarine.MainSub is not { } sub) Print("нет подлодки", Color.Orange);
            else
            {
                var bots = Engineer.Bots().ToList();
                Print(bots.Count == 0 ? "в экипаже нет бота-инженера" : "инженеры: " + string.Join(", ", bots.Select(b => b.Name)), null);
                Print($"топливных стержней на борту: {Engineer.CountFuelRods(sub)} (покупка, если меньше {Engineer.MinFuelRods}); "
                    + $"банк: {(GameMain.GameSession?.Campaign?.Bank.Balance.ToString() ?? "—")} мк, неприкосновенный запас {Budget.BankReserve}", null);
                var broken = bots.Count > 0 ? Engineer.Broken(sub, bots[0]).Take(8).ToList() : [];
                Print(broken.Count == 0 ? "сломанного нет" : "сломано: " + string.Join(", ", broken.Select(i => $"{i.Name} {(int)i.ConditionPercentage}%")), null);
            }
        }
        else if (verb == "mine")
        {
            var mechanic = Mechanic.Bots().FirstOrDefault();
            if (mechanic is null) Print("в экипаже нет бота-механика", Color.Orange);
            else
            {
                // "mine wreck": a trip to the nearest sunken sub instead of the minerals.
                var wreck = args.Length > 1 && args[1].Equals("wreck", StringComparison.OrdinalIgnoreCase);
                string line;
                var started = wreck ? Mechanic.TryStartWreck(mechanic, force: true, out line) : Mechanic.TryStartMining(mechanic, force: true, out line);
                Print(line, started ? Color.LightGreen : Color.Orange);
            }
        }
        else if (verb == "outpost" && logistics is not null)
            Print(logistics.Visit.StartTest(), Color.LightBlue);
        else if (verb == "morale")
        {
            foreach (var line in Morale.Describe()) Print(line, null);
            foreach (var line in Esteem.Describe()) Print(line, null);
            foreach (var line in Moods.Describe()) Print(line, null);
            foreach (var line in Collective.Describe()) Print(line, null);
        }
        else if (verb == "ammo")
        {
            foreach (var line in Ammo.Describe(Submarine.MainSub)) Print(line, null);
        }
        else if (verb == "life")
        {
            foreach (var line in Life.Describe()) Print(line, null);
        }
        else if (verb == "addict")
            Print(Addict.FromConsole(args.Skip(1).ToArray()), null);
        else if (verb == "awards")
        {
            foreach (var line in Awards.FromConsole(args.Skip(1).ToArray())) Print(line, null);
        }
        else if (verb == "medal")
            Print(Medal.FromConsole(string.Join(" ", args.Skip(1)), Print), null);
        else if (verb == "rank" && args.Length > 2)
            Print(Ranks.SetFromConsole(string.Join(" ", args.Skip(1).Take(args.Length - 2)), args[^1]), null);
        else if (verb == "rep")
        {
            foreach (var line in Wanted.Describe()) Print(line, null);
        }
        else if (verb == "pay")
        {
            foreach (var line in Payroll.Describe()) Print(line, null);
        }
        else if (verb == "fund")
        {
            if (args.Length > 2 && args[1] == "add" && int.TryParse(args[2], out var add))
                Ledger.Fund += add;
            foreach (var line in Ledger.Describe()) Print(line, null);
            foreach (var line in Justice.Describe()) Print(line, null);
        }
        else if (verb == "stop" && logistics is not null)
            Print($"остановлено заданий: {logistics.StopAll()}", null);
        else
            Print("ntcslog stock | where <предмет> | craft (дать медику задание сейчас) | blood (группы крови) | fund [add N] (медфонд и счета) | bodies (тела и почему их не несут) | outpost (проверить стоянку сейчас, в 5 раз быстрее) | mine (механик идёт за минералами сейчас) | eng (инженер: стержни, поломки) | nav [on/off] (штурман) | sec (СБ: нарушители) | captain [test] (капитан; test — стоянка в 10 раз быстрее) | rkkf [spawn [имя]] (подлодки РККФ) | life (звания, характеры, ученики, родня) | rank <имя> <звание 1–15> | auto on/off | stop", null);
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

    /// <summary>Plans shown in full; the rest of the shortages are only counted, to keep the console readable.</summary>
    private const int PlansShown = 6;

    private void PrintStock(bool quiet = false)
    {
        void Print(string message, Color? color)
        {
            if (quiet) FileLog(LogPath, message);
            else this.Print(message, color);
        }

        var stock = Census.CountOwnSub();
        if (stock is null)
        {
            Print("нет подлодки: сначала начни раунд", null);
            return;
        }

        // Recipes and deconstruct outputs are read each time: cheap enough for a command and a round start, and always match the loaded mods.
        var recipes = GameRecipes.Load();
        var salvage = GameSalvage.Load();
        var policy = GamePolicy.Load(recipes, salvage);

        var lines = StockReport.Build(policy.Norms, stock);
        var shortLines = lines.Where(l => l.Missing > 0).ToList();
        Print($"лекарств в учёте: {lines.Count}, в норме: {lines.Count - shortLines.Count}, ниже нормы: {shortLines.Count}",
            shortLines.Count == 0 ? Color.LightGreen : Color.Orange);
        foreach (var line in shortLines)
            Print("  " + StockReport.Format(line, Census.DisplayName(line.ItemId)), Color.Orange);

        if (shortLines.Count == 0) return;

        // All shortages are planned against one shared spare stock, worst first: two plans never count the same raw material,
        // and no medicine is used below its own minimum.
        var plans = new Planner(recipes, salvage: salvage).PlanShortages(lines, policy.Spare(stock));
        Print("план пополнения:", Color.LightBlue);
        foreach (var plan in plans.Take(PlansShown))
        {
            Print("  " + PlanText.Header(plan, Census.DisplayName), plan.Complete ? Color.LightGreen : Color.Orange);
            foreach (var step in PlanText.Steps(plan, Census.DisplayName))
                Print("    " + step, null);
        }
        if (plans.Count > PlansShown)
            Print($"  …ещё {plans.Count - PlansShown} поз. (можно сделать сейчас: {plans.Skip(PlansShown).Count(p => p.Complete)})", null);
    }

    /// <summary>A command typed in the console is being answered.</summary>
    private bool answering;

    /// <summary>The game already prefixes the package name, so messages carry no tag of their own.</summary>
    private void Print(string message, Color? color)
    {
        // The console only answers a command typed there: whatever the mod does by itself every player could read in his own
        // console (what is short in the medbay, who does what), so it goes to the file alone.
        if (answering) console?.NewMessage(message, color);
        // Into a file in the game folder (NtcsLogistics_Server.log / _Client.log): the server's console is hidden from a host
        // playing from the menu, and the file shows what the mod did. Started anew at each launch.
        FileLog(LogPath, message);
    }

    internal static readonly string LogPath = $"NtcsLogistics_{Side}.log";
    /// <summary>The medic AI's decisions, one line each (NtcsLogistics_Medic_Server.log).</summary>
    internal static readonly string MedicLogPath = $"NtcsLogistics_Medic_{Side}.log";
    private static readonly HashSet<string> started = new();

    private static readonly System.Collections.Concurrent.ConcurrentQueue<(string Path, string Line)> logQueue = new();
    private static int logFlushScheduled;
    private static long lastLogFlushTick;

    /// <summary>
    /// A line into one of the mod's log files in the game folder (each started anew at launch). Tester's fix: the line is queued and
    /// written off the main thread, at most every 2 s or once 64 lines wait (it was a file write on the game's thread per line).
    /// </summary>
    internal static void FileLog(string path, string message)
    {
        logQueue.Enqueue((path, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}"));
        if ((Environment.TickCount64 - System.Threading.Interlocked.Read(ref lastLogFlushTick) < 2000 && logQueue.Count < 64)
            || System.Threading.Interlocked.CompareExchange(ref logFlushScheduled, 1, 0) != 0)
            return;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try { FlushLogsSync(); }
            finally { System.Threading.Interlocked.Exchange(ref logFlushScheduled, 0); }
        });
    }

    /// <summary>Writes out every queued log line now (also when the plugin unloads).</summary>
    internal static void FlushLogsSync()
    {
        if (logQueue.IsEmpty) return;
        System.Threading.Interlocked.Exchange(ref lastLogFlushTick, Environment.TickCount64);
        var batches = new Dictionary<string, System.Text.StringBuilder>();
        while (logQueue.TryDequeue(out var entry))
        {
            if (!batches.TryGetValue(entry.Path, out var sb))
            {
                sb = new System.Text.StringBuilder(256);
                batches[entry.Path] = sb;
            }
            sb.Append(entry.Line);
        }
        try
        {
            lock (started)
            {
                foreach (var (path, text) in batches)
                {
                    // The previous launch's log is kept as «…_prev.log»: after a crash and a restart the round that crashed is still
                    // there to read (it was wiped on the restart).
                    if (started.Add(path))
                    {
                        if (System.IO.File.Exists(path)) System.IO.File.Copy(path, path.Replace(".log", "_prev.log"), overwrite: true);
                        System.IO.File.WriteAllText(path, text.ToString());
                    }
                    else System.IO.File.AppendAllText(path, text.ToString());
                }
            }
        }
        catch { /* the log is a convenience */ }
    }

    /// <summary>Runs a game callback; an exception is printed instead of crashing the game.</summary>
    private void Safe(string area, Action action)
    {
        try { action(); }
        catch (Exception ex) { Print($"[{area}] {ex.GetType().Name}: {ex.Message}", Color.Red); }
    }
}
