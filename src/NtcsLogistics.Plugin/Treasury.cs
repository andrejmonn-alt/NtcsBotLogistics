using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Money rules for the players' personal wallets (multiplayer only — single player has no personal wallets):
/// a bonus from the crew's bank to every player security officer for each enemy the crew kills, bigger for bigger enemies;
/// and at each outpost stop a 50% tax on a wallet of 5 000 mk or more — above 10 000 mk the whole wallet goes to the bank.
/// </summary>
internal static class Treasury
{
    internal const int BonusBase = 10, BonusMax = 200, TaxFrom = 5000, ConfiscateAbove = 10000;

    private static float timer;
    private static readonly HashSet<Character> hostiles = new();
    private static readonly HashSet<Character> rewarded = new();

    private static bool Wallets => GameMain.NetworkMember is not null && GameMain.GameSession?.Campaign is not null;

    private static IEnumerable<Character> Players => Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew());

    internal static void Reset()
    {
        hostiles.Clear();
        rewarded.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (!Wallets || GameMain.GameSession?.Campaign is not { } campaign) return;

        foreach (var c in Character.CharacterList.Where(c => c.IsHostile())) hostiles.Add(c);
        foreach (var dead in hostiles.Where(c => c.IsDead && !rewarded.Contains(c)).ToList())
        {
            rewarded.Add(dead);
            if (dead.CauseOfDeath?.Killer is not { } killer || !killer.IsOurCrew()) continue;
            // 10 mk per 100 of the enemy's vitality: a crawler 10, a mudraptor ~25, a hammerhead ~100; at most 200.
            var bonus = Math.Clamp(BonusBase * (int)Math.Round(dead.MaxVitality / 100f), BonusBase, BonusMax);
            var guards = Players.Where(p => p.HasJob("securityofficer")).ToList();
            if (guards.Count == 0) continue;
            var paid = guards.Where(g => campaign.Bank.TryDeduct(bonus)).ToList();
            foreach (var g in paid) g.Wallet.Give(bonus);
            if (paid.Count == 0) continue;
            var line = $"премия за уничтожение — {Ustav.ContactName(dead)}: по {bonus} мк гвардейцам ({string.Join(", ", paid.Select(g => g.Name))})";
            print($"казна: {line}", Color.LightGreen);
            (Security.Bots().FirstOrDefault() ?? Captain.Bot())?.Report($"Начислена {line}.", channel: Channel.Guard,
                identifier: $"ntcslogistics.bonus.{dead.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
        }
        hostiles.RemoveWhere(c => c.Removed);
    }

    /// <summary>At an outpost stop: 50% of a wallet of 5 000 mk or more to the bank; above 10 000 mk, all of it.</summary>
    internal static IEnumerable<string> Tax(CampaignMode campaign)
    {
        if (!Wallets) yield break;
        foreach (var p in Players)
        {
            var balance = p.Wallet.Balance;
            if (balance < TaxFrom) continue;
            var take = balance > ConfiscateAbove ? balance : balance / 2;
            if (!p.Wallet.TryDeduct(take)) continue;
            campaign.Bank.Give(take);
            var what = balance > ConfiscateAbove ? $"кассация: все {take} мк" : $"налог 50%: {take} мк из {balance}";
            (Captain.Bot() ?? Security.Bots().FirstOrDefault())?.Report($"{p.Name} — {what} в общий банк.", channel: Channel.Command,
                identifier: $"ntcslogistics.tax.{p.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            yield return $"казна: {p.Name} — {what} в общий банк";
        }
    }
}
