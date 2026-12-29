using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Nobody of our crew left alive, bots or players (there were bots this round, and we are out in a level, not at an outpost): the round
/// ends by itself 20 s
/// later, as the game ends it when every player is down. While a player of the crew lives the round is his, however few bots are left — the campaign goes back to its last save. The players are warned on every
/// screen; a bot brought back in those 20 s (or a new one) calls it off. Setting «РККФ: конец раунда, если погибли все боты».
/// Only on the server (it ends the round for everyone).
/// </summary>
internal static class BotWipe
{
    private const float Interval = 1;
    private const double Delay = 20;
    private static float timer;
    private static bool hadBots;
    private static double since = -1;

    internal static void Reset()
    {
        hadBots = false;
        since = -1;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
#if SERVER
        if (GameMain.Server is not { GameStarted: true } server || !ModSettings.EndRoundOnBotWipe || Autonomy.Active) { since = -1; return; }
        if (Level.Loaded is null || Level.IsLoadedOutpost || Outpost.Docked()) { since = -1; return; }
        var bots = Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew()).ToList();
        if (bots.Any(c => !c.IsDead)) { hadBots = true; if (since >= 0) Cancel(print); return; }
        // A player alive: it is for him to play on (29 Dec: the last bot died, the players were alive — and the round was cut short).
        if (Character.CharacterList.Any(c => !c.IsBot && c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew())) { if (since >= 0) Cancel(print); return; }
        if (!hadBots || bots.Count == 0) return;
        var now = Timing.TotalTime;
        if (since < 0)
        {
            since = now;
            Ustav.Banner($"Экипаж погиб. Раунд завершится через {(int)Delay} с.");
            print($"конец раунда: погибли все боты экипажа ({bots.Count}) — раунд завершится через {(int)Delay} с", Color.Red);
            return;
        }
        if (now - since < Delay) return;
        since = -1;
        hadBots = false;
        print("конец раунда: все боты экипажа погибли — раунд завершён", Color.Red);
        server.EndGame(wasSaved: false);
#else
        // The client only watches: the server ends the round.
        if (hadBots && since > Delay) since = -1;
#endif
    }

    private static void Cancel(Action<string, Color?> print)
    {
        since = -1;
        Ustav.Banner("Отбой: в экипаже снова есть живые — раунд продолжается.");
        print("конец раунда отменён: в экипаже снова есть живой бот", Color.LightGreen);
    }
}
