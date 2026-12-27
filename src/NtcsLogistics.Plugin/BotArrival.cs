using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The bots bring the sub in with no player alive (all dead, watching, or in the free camera). The game lets a campaign
/// sub leave a level only with a living player aboard: docked at the destination, the round went on forever (free camera) or ended as
/// lost, back to the last save (dead). Here a living bot crew is enough: 10 s after docking the round ends as completed, saved.
/// The same goes for casting off from a stop (<see cref="Captain"/>). Server only. Setting «РККФ: боты доводят рейс без игроков».
/// </summary>
internal static class BotArrival
{
#if SERVER
    private const float Interval = 1;
    private const double Delay = 10;
    private static float timer;
    private static double since = -1;
    private static HarmonyLib.Harmony? harmony;

    private static bool PlayerUp() => GameMain.Server?.ConnectedClients.Any(c => c.InGame && c.Character is { IsDead: false }) == true;

    /// <summary>Players are connected, none has a living character, and a living bot of ours is aboard the sub (or in the outpost it is docked to).</summary>
    private static bool BotsAlone() => (ModSettings.BotsFinish || Autonomy.Active) && GameMain.Server is { } server && server.ConnectedClients.Any() && !PlayerUp()
        && Submarine.MainSub is { } sub
        && Character.CharacterList.Any(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && !c.Removed && c.IsOurCrew()
            && c.Submarine is { } at && (at == sub || sub.DockedTo.Contains(at)));

    internal static void Patch()
    {
        try
        {
            harmony = new HarmonyLib.Harmony("ntcs.logistics.botarrival");
            var leaving = HarmonyLib.AccessTools.Method(typeof(CampaignMode), "GetLeavingSub");
            // «Is any player alive?» inside the level transition: without one it throws the round away and loads the last save.
            var alive = typeof(MultiPlayerCampaign).GetNestedTypes(System.Reflection.BindingFlags.NonPublic)
                .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
                .Where(m => m.Name.Contains("<DoLevelTransition>") && m.ReturnType == typeof(bool)
                    && m.GetParameters() is { Length: 1 } p && p[0].ParameterType == typeof(Client)).ToList();
            if (leaving is null || alive.Count != 1)
            {
                Unpatch();
                Rkkf.Log("рейс без игроков: эта версия игры устроена иначе — функция выключена", Color.Orange);
                return;
            }
            harmony.Patch(leaving, postfix: new HarmonyLib.HarmonyMethod(typeof(BotArrival), nameof(LeavingSub)));
            harmony.Patch(alive[0], postfix: new HarmonyLib.HarmonyMethod(typeof(BotArrival), nameof(SomeoneAlive)));
            patched = true;
        }
        catch (Exception ex) { Rkkf.Log($"рейс без игроков: не подключено — {ex.GetType().Name}: {ex.Message}", Color.Red); }
    }

    private static bool patched, finishing;

    internal static void Unpatch()
    {
        harmony?.UnpatchSelf();
        patched = false;
    }

    private static bool AtDestination() => Submarine.MainSub is { } sub && Level.Loaded is { Type: LevelData.LevelType.LocationConnection, EndOutpost: { } end } && sub.DockedTo.Contains(end);

    /// <summary>At the far end of a route to a place without an outpost.</summary>
    private static bool AtEmptyEnd() => Submarine.MainSub is { AtEndExit: true } && Level.Loaded is { Type: LevelData.LevelType.LocationConnection, EndOutpost: null };

    private static void LeavingSub(ref Submarine? __result)
    {
        if (__result is null && (AtDestination() && (finishing || BotsAlone()) || AtEmptyEnd() && Autonomy.Active)) __result = Submarine.MainSub;
    }

    private static void SomeoneAlive(ref bool __result)
    {
        if (!__result && BotsAlone()) __result = true;
    }

    internal static void Reset() => since = -1;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (!patched || GameMain.Server is not { GameStarted: true } server || GameMain.GameSession?.Campaign is not MultiPlayerCampaign campaign
            || !AtDestination() || !BotsAlone() || CoroutineManager.IsCoroutineRunning("LevelTransition"))
        {
            since = -1;
            return;
        }
        var now = Timing.TotalTime;
        if (since < 0)
        {
            since = now;
            Ustav.Banner($"Экипаж довёл лодку без игроков. Рейс завершится через {(int)Delay} с.");
            print($"рейс без игроков: боты пристыковались к «{Level.Loaded!.EndOutpost!.Info.Name}» — завершение через {(int)Delay} с", Color.LightGreen);
        }
        // The game's own countdown to «all players are down» is about to lose the round: do not wait for ours.
        var losing = server.EndRoundTimer > 0 && server.EndRoundTimeRemaining < 5;
        if (now - since < Delay && !losing) return;
        since = -1;
        // Whoever left his living character for the free camera takes it back for the saving, or what it carries would be lost
        // (his own only: a bot he had been playing would be saved as his character).
        foreach (var client in server.ConnectedClients)
            if (client.UsingFreeCam && client.Character is null && client.PreviousCharacter is { } was && was.TryGetTarget(out var body)
                && body is { IsDead: false, Removed: false } && body.Info is { } info && campaign.GetClientCharacterData(client)?.CharacterInfo == info)
                server.SetClientCharacter(client, body);
        print("рейс без игроков: завершён, прогресс сохраняется", Color.LightGreen);
        finishing = true;
        try { campaign.LoadNewLevel(); }
        finally { finishing = false; }
    }
#else
    internal static void Patch() { }
    internal static void Unpatch() { }
    internal static void Reset() { }
    internal static void Update(float deltaTime, Action<string, Color?> print) { }
#endif
}
