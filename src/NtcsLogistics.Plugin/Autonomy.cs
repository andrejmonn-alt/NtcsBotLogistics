using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The campaign goes on by itself with nobody playing: the owner of the server is connected (watching, or dead), and the bots sail from
/// stop to stop. What this part adds to the captain bot and <see cref="BotArrival"/>:
///  · the round is not ended for want of living players while the crew is up;
///  · with the captain dead another man acts for him; with no missions on offer a destination is chosen all the same;
///  · a task that holds the sub for good is given up, and a sub that is stuck for good counts as lost;
///  · a lost round: the campaign is loaded from its last save and started again (two losses on one route — from the stop, by another one;
///    six in a row — it stops and waits for the owner).
/// Nothing is given to the bots: what they lose is lost, back to the save. A living player switches it all off for as long as he lives.
/// Server only. Setting «РККФ: кампания идёт сама» (off by default). The diary: NtcsLogistics_Campaign.log.
/// </summary>
internal static class Autonomy
{
    private const int MaxLosses = 6;
    internal const string DiaryPath = "NtcsLogistics_Campaign.log";

#if SERVER
    private static readonly System.Reflection.MethodInfo? setTimer = HarmonyLib.AccessTools.PropertySetter(typeof(GameServer), nameof(GameServer.EndRoundTimer));

    private static float timer;
    private static bool inRound, leaving;
    private static int losses, voyages;
    private static double startedAt, lobbySince = -1, noCrewSince = -1, stillSince, exitSince = -1;
    private static Vector2 stillAt;
    private static bool lost, stopped;
    private static int bankAtStart;
    private static string route = "";
    private static readonly HashSet<Character> buried = new();
    /// <summary>Destinations the crew was lost on the way to, by name.</summary>
    private static readonly Dictionary<string, int> lostOn = new();

    private static bool PlayerUp() => GameMain.Server?.ConnectedClients.Any(c => c.Character is { IsDead: false }) == true;

    /// <summary>The bots are on their own now: switched on, a campaign, and no player with a living character.</summary>
    internal static bool Active => ModSettings.SelfRunning && GameMain.Server is not null && GameMain.GameSession?.Campaign is MultiPlayerCampaign && !PlayerUp();

    /// <summary>The tasks of this crossing are given up: on to the destination.</summary>
    internal static bool SkipTasks { get; private set; }

    /// <summary>Who acts for the dead captain: not the navigator and not a medic while there is anyone else.</summary>
    internal static Character? Acting() => !Active ? null : SubCache.GetOurBots()
        .Where(c => !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed)
        .OrderBy(c => c.HasJob("assistant") || c.HasJob("medicaldoctor") ? 1 : 0).ThenBy(c => c.ID).FirstOrDefault();

    internal static bool Lost(Location to) => Active && lostOn.GetValueOrDefault(to.DisplayName.Value) >= 2;

    private static void Note(string line)
    {
        NtcsLogisticsPlugin.FileLog(DiaryPath, line);
        Rkkf.Log($"автономность: {line}", Color.LightGreen);
    }

    private static List<Character> Crew() => Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew()).ToList();

    /// <summary>Every frame, in the lobby too.</summary>
    internal static void Update(float deltaTime)
    {
        if (GameMain.Server is not { } server) return;
        // The countdown of «no players left standing» is held at its start (not at zero: at zero the game says it in chat anew each frame).
        if (server.GameStarted && server.EndRoundTimer > 0 && Active) setTimer?.Invoke(server, [0.01f]);
        if (ending is { } write && (GameMain.GameSession is not { IsRunning: true } || !CoroutineManager.IsCoroutineRunning("LevelTransition") || Timing.TotalTime - endingSince > 10))
        {
            ending = null;
            write();
        }
        // The transition takes the round apart within a frame or two: looked for every frame.
        if (inRound && CoroutineManager.IsCoroutineRunning("LevelTransition")) Finished();
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (!ModSettings.SelfRunning) { inRound = lost = leaving = stopped = false; losses = 0; lobbySince = -1; lostOn.Clear(); return; }
        if (server.GameStarted) Round(server); else Lobby(server);
    }

    private static void Round(GameServer server)
    {
        lobbySince = -1;
        if (GameMain.GameSession?.Campaign is not MultiPlayerCampaign campaign || Submarine.MainSub is not { } sub || Level.Loaded is null) return;
        var now = Timing.TotalTime;
        if (CoroutineManager.IsCoroutineRunning("LevelTransition")) return;
        if (!inRound)
        {
            inRound = true;
            tries = 0;
            tasks = [];
            atStop = Level.IsLoadedOutpost;
            lost = leaving = stopped = SkipTasks = false;
            startedAt = stillSince = now;
            stillAt = sub.WorldPosition;
            noCrewSince = exitSince = -1;
            buried.Clear();
            bankAtStart = campaign.Bank.Balance;
            var map = campaign.Map;
            route = Level.IsLoadedOutpost ? $"стоянка «{map?.CurrentLocation?.DisplayName.Value}»"
                : $"переход «{Level.Loaded.StartLocation?.DisplayName.Value}» → «{Level.Loaded.EndLocation?.DisplayName.Value}»";
            noted = false;
        }
        // The mod musters the missing men five seconds into the round: counted after that.
        if (!noted && now - startedAt > 10)
        {
            noted = true;
            Note($"[{DateTime.Now:dd.MM}] {route}: ботов {Crew().Count(c => !c.IsDead)}, банк {bankAtStart}, задания — "
                + (GameMain.GameSession.Missions.Where(m => m.Prefab.ShowInMenus).Select(m => m.Name.Value).ToList() is { Count: > 0 } l ? string.Join(", ", l) : "нет")
                + (PlayerUp() ? " (игрок жив — боты сами не решают)" : ""));
        }
        var crew = Crew();
        alive = crew.Count(c => !c.IsDead);
        if (!atStop) tasks = GameMain.GameSession.Missions.Where(m => m.Prefab.ShowInMenus).ToList();
        foreach (var dead in crew.Where(c => c.IsDead && buried.Add(c)))
            Note($"погиб {dead.Name} — {dead.CauseOfDeath?.Affliction?.Name.Value ?? dead.CauseOfDeath?.Type.ToString() ?? "причина неизвестна"}");
        if (!Active) { noCrewSince = -1; stillSince = now; stillAt = sub.WorldPosition; return; }

        // Nobody left on his feet: all dead — 20 s, all unconscious — three minutes.
        if (crew.Any(c => !c.IsDead && !c.IsIncapacitated)) noCrewSince = -1;
        else
        {
            if (noCrewSince < 0) noCrewSince = now;
            if (now - noCrewSince > (crew.Any(c => !c.IsDead) ? 180 : 20)) { Lose(server, "весь экипаж погиб или без сознания"); return; }
        }

        var length = now - startedAt;
        if (Level.IsLoadedOutpost)
        {
            // Something keeps the captain at the stop (he leaves in ten minutes).
            if (length > 2700 && campaign.GetAvailableTransition() != CampaignMode.TransitionType.None) { Note("стоянка затянулась на 45 мин — отходим"); startedAt = now; campaign.LoadNewLevel(); }
            return;
        }
        if (Vector2.Distance(sub.WorldPosition, stillAt) > 5000) { stillAt = sub.WorldPosition; stillSince = now; }
        var still = now - stillSince;
        if (!SkipTasks && (still > 900 || length > 2700))
        {
            SkipTasks = true;
            Note($"задания брошены ({(still > 900 ? "лодка стоит 15 мин" : "рейс идёт 45 мин")}) — идём к месту назначения");
        }
        if (still > 2400) { Lose(server, "лодка 40 мин не движется"); return; }
        if (length > 7200) Lose(server, "рейс идёт два часа и не окончен");
    }

    private static int tries, alive;

    /// <summary>The tasks of the crossing: the game marks them done only while it ends the round, and clears its own list.</summary>
    private static List<Mission> tasks = [];

    /// <summary>The line «завершено», written once the game has settled the tasks and the bank.</summary>
    private static Action? ending;
    private static double endingSince;
    private static bool atStop, noted;

    private static void Finished()
    {
        inRound = false;
        leaving = true;
        var (what, minutes, before, living, taken, stop) = (route, (Timing.TotalTime - startedAt) / 60, bankAtStart, alive, tasks, atStop);
        endingSince = Timing.TotalTime;
        ending = () => Note($"завершено: {what} — {minutes:0} мин{(stop ? "" : $", заданий выполнено {taken.Count(m => m.Completed)} из {taken.Count}")}, "
            + $"банк {before} → {GameMain.GameSession?.Campaign?.Bank.Balance ?? 0}, живых ботов {living}");
        if (atStop) return;
        voyages++;
        losses = 0;
    }

    /// <summary>At an uninhabited end of the route: how long the sub has waited there for its tasks (ten minutes at the most).</summary>
    internal static bool WaitedEnough()
    {
        if (!Active) return false;
        if (exitSince < 0) exitSince = Timing.TotalTime;
        return SkipTasks || Timing.TotalTime - exitSince > 600;
    }

    private static void Lose(GameServer server, string why)
    {
        losses++;
        var to = Level.IsLoadedOutpost ? null : Level.Loaded?.EndLocation?.DisplayName.Value;
        if (to is not null) lostOn[to] = lostOn.GetValueOrDefault(to) + 1;
        Note($"ПРОВАЛ ({losses}-й подряд): {route} — {why}; через {(Timing.TotalTime - startedAt) / 60:0} мин. Возврат к последнему сохранению.");
        lost = true;
        inRound = false;
        server.EndGame(wasSaved: false);
    }

    private static void Lobby(GameServer server)
    {
        // Ended by hand (the owner pressed «end the round»): not started again.
        if (inRound) { inRound = false; Note($"раунд закончен вручную: {route}"); }
        if (!lost && !leaving || stopped || GameMain.GameSession?.GameMode is not MultiPlayerCampaign || CoroutineManager.IsCoroutineRunning("LevelTransition")
            || CoroutineManager.IsCoroutineRunning("InitiateStartGame")) return;
        var now = Timing.TotalTime;
        if (lobbySince < 0) lobbySince = now;
        // After a loss — 20 s; between two levels the game starts the next one itself, and only if it did not in two minutes — we do.
        if (now - lobbySince < (lost ? 20 : 120)) return;
        lobbySince = -1;
        if (losses >= MaxLosses || ++tries > 5)
        {
            stopped = true;
            Note($"СТОП: {(losses >= MaxLosses ? $"{losses} провалов подряд" : "раунд не запускается")} — жду хозяина. Кампания на последнем сохранении.");
            return;
        }
        MultiPlayerCampaign.LoadCampaign(GameMain.GameSession.DataPath, client: null);
        if (GameMain.GameSession?.GameMode is not MultiPlayerCampaign campaign) { stopped = true; Note("СТОП: сохранение не загрузилось"); return; }
        var map = campaign.Map;
        if (losses >= 2 && map?.SelectedLocation is { } same && map.CurrentLocation is { Type.HasOutpost: true } && lostOn.GetValueOrDefault(same.DisplayName.Value) >= 2)
        {
            Note($"дважды не дошли до «{same.DisplayName.Value}» — начинаем со стоянки, капитан выберет другой путь");
            map.SelectLocation(-1);
        }
        campaign.LoadNewLevel();
        Note($"кампания загружена и запущена снова (попытка {losses + 1})");
    }

    internal static string Describe() => $"автономность: {(ModSettings.SelfRunning ? Active ? "работает" : "включена (ждёт: игрок жив или нет кампании)" : "выключена")}; переходов {voyages}, провалов подряд {losses}; дневник — {DiaryPath}";
#else
    internal static bool Active => false;
    internal static bool SkipTasks => false;
    internal static Character? Acting() => null;
    internal static bool Lost(Location to) => false;
    internal static bool WaitedEnough() => false;
    internal static void Update(float deltaTime) { }
#endif
}
