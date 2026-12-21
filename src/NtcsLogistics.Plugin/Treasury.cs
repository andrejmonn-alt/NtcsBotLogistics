using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Money rules for the players' personal wallets (multiplayer only — single player has no personal wallets):
/// a bonus from the crew's bank to every player security officer for each enemy the crew kills, bigger for bigger enemies;
/// and at each outpost stop a 50% tax on a wallet of 5 000 mk or more — above 10 000 mk the whole wallet goes to the bank.
/// Fines: a crewmate (bot or player) killed by pressure aboard — 100 mk from the player mechanics, split between them, to the bank;
/// killed by sea creatures — 100 mk the same way from the player security officers. A player mechanic who cuts a mineral off the
/// wall gets 10% of its price from the bank.
/// </summary>
internal static class Treasury
{
    internal const int TaxFrom = 5000, ConfiscateAbove = 10000;
    internal const int DeathFine = 100;
    internal const double MineralShare = 0.1;

    private static readonly HashSet<Character> fined = new();
    /// <summary>Minerals still fixed to the level walls (watched to see who cuts them off).</summary>
    private static readonly HashSet<Item> attached = new();
    private static readonly HashSet<Item> paidMinerals = new();
    private static float mineralScan;

    private static float timer;
    private static readonly HashSet<Character> hostiles = new();
    private static readonly HashSet<Character> rewarded = new();

    private static bool Wallets => GameMain.NetworkMember is not null && GameMain.GameSession?.Campaign is not null;

    private static IEnumerable<Character> Players => Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew());

    internal static void Reset()
    {
        hostiles.Clear();
        rewarded.Clear();
        fined.Clear();
        attached.Clear();
        paidMinerals.Clear();
        mineralScan = 0;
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
            // A flat 10 mk per enemy to each player security officer, paid from the Defence Fund at the next stop with the salary.
            var guards = Players.Where(p => p.HasJob("securityofficer")).ToList();
            if (guards.Count == 0) continue;
            Defense.Kill(guards);
            print($"казна: уничтожен {Ustav.ContactName(dead)} — по {Defense.KillPay} мк гвардейцам к выплате на стоянке ({string.Join(", ", guards.Select(g => g.Name))})", Color.LightGreen);
        }
        hostiles.RemoveWhere(c => c.Removed);

        DeathFines(campaign, print);
        MineralBonus(campaign, print);
    }

    /// <summary>Our crew dead by pressure aboard, or by sea creatures: 100 mk from the responsible players, split, to the bank.</summary>
    private static void DeathFines(CampaignMode campaign, Action<string, Color?> print)
    {
        if (Submarine.MainSub is not { } sub) return;
        foreach (var dead in Character.CharacterList.Where(c => c.IsDead && c.IsHuman && c.IsOurCrew() && !fined.Contains(c)).ToList())
        {
            fined.Add(dead);
            var cause = dead.CauseOfDeath;
            var aboard = dead.Submarine is { } where && (where == sub || sub.IsConnectedTo(where));
            var pressure = cause?.Type == CauseOfDeathType.Pressure || cause?.Affliction?.Identifier.Value == "barotrauma";
            var fauna = cause?.Killer is { } killer && killer != dead && (!killer.IsHuman || killer.AIController is EnemyAIController);
            string job, why;
            if (pressure && aboard) (job, why) = ("mechanic", "гибель от давления на борту — пробоины не заделаны");
            else if (fauna) (job, why) = ("securityofficer", $"гибель от фауны ({cause!.Killer!.DisplayName})");
            else continue;
            var payers = Players.Where(p => p.HasJob(job)).ToList();
            if (payers.Count == 0) continue;
            var share = (int)Math.Ceiling(DeathFine / (double)payers.Count);
            var taken = new List<string>();
            foreach (var p in payers)
            {
                var amount = Math.Min(share, p.Wallet.Balance);
                if (amount <= 0 || !p.Wallet.TryDeduct(amount)) continue;
                campaign.Bank.Give(amount);
                taken.Add($"{p.Name} {amount}");
            }
            if (taken.Count == 0) continue;
            var line = $"штраф {DeathFine} мк за {dead.Name}: {why}; удержано в общий банк — {string.Join(", ", taken)} мк";
            print($"казна: {line}", Color.Orange);
            var speaker = job == "mechanic" ? Captain.Bot() : Security.Bots().FirstOrDefault() ?? Captain.Bot();
            speaker?.Report($"{char.ToUpper(line[0])}{line[1..]}.", channel: job == "mechanic" ? Channel.Command : Channel.Guard,
                identifier: $"ntcslogistics.deathfine.{dead.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
        }
    }

    /// <summary>A mineral cut off the wall with a player mechanic right there: 10% of its price from the bank to his wallet.</summary>
    private static void MineralBonus(CampaignMode campaign, Action<string, Color?> print)
    {
        // The level's minerals are listed every 10 s; between scans only the listed ones are checked.
        mineralScan -= 1;
        if (mineralScan <= 0)
        {
            mineralScan = 10;
            foreach (var i in Item.ItemList.Where(i => !i.Removed && i.Submarine is null && SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value)
                         && i.GetComponent<Holdable>() is { Attached: true }))
                attached.Add(i);
        }
        foreach (var mineral in attached.Where(i => i.Removed || i.GetComponent<Holdable>() is not { Attached: true }).ToList())
        {
            attached.Remove(mineral);
            if (mineral.Removed || !paidMinerals.Add(mineral)) continue;
            // Whoever cut it (bot or player) earns the crew's respect; only a player is paid.
            if (Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine is null
                    && Vector2.Distance(c.WorldPosition, mineral.WorldPosition) < 400)
                    .OrderBy(c => Vector2.Distance(c.WorldPosition, mineral.WorldPosition)).FirstOrDefault() is { } miner)
                Esteem.Deed(miner, 2, "mining", "добывает руду за бортом", everyone: true, cap: 10);
            var cutter = Players.Where(p => p.HasJob("mechanic") && p.Submarine is null
                    && Vector2.Distance(p.WorldPosition, mineral.WorldPosition) < 400)
                .OrderBy(p => Vector2.Distance(p.WorldPosition, mineral.WorldPosition)).FirstOrDefault();
            if (cutter is null) continue;
            var pay = (int)Math.Round((mineral.Prefab.DefaultPrice?.Price ?? 0) * MineralShare);
            if (pay <= 0 || !campaign.Bank.TryDeduct(pay)) continue;
            cutter.Wallet.Give(pay);
            print($"казна: {cutter.Name} добыл {mineral.Name} — {pay} мк (10% цены) из общего банка", Color.LightGreen);
        }
    }

    /// <summary>
    /// The captain paid the shipyard for the hull: every player mechanic is fined half that sum (as far as his wallet goes) into the
    /// bank — the holes were theirs to weld. Bots pay nothing.
    /// </summary>
    internal static IEnumerable<string> HullFine(CampaignMode campaign, int cost)
    {
        // Damage a helmsman already paid for (impacts on the rock) is not the mechanics' to pay again.
        var impacts = Math.Min(cost, Payroll.ImpactCostPaid);
        Payroll.ImpactCostPaid = 0;
        cost -= impacts;
        if (!Wallets || cost <= 0) yield break;
        var fine = cost / 2;
        foreach (var m in Players.Where(p => p.HasJob("mechanic")).ToList())
        {
            var amount = Math.Min(fine, m.Wallet.Balance);
            if (amount <= 0 || !m.Wallet.TryDeduct(amount))
            {
                yield return $"казна: механику {m.Name} штраф {fine} мк за ремонт корпуса — на счёте пусто";
                continue;
            }
            campaign.Bank.Give(amount);
            Ustav.Notice(m, $"Штраф {amount} мк — половина ремонта корпуса ({cost} мк) на верфи: пробоины не заделаны.");
            yield return $"казна: механик {m.Name} — штраф {amount} из {fine} мк (50% ремонта корпуса {cost} мк) в общий банк";
        }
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
