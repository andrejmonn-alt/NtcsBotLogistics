using Barotrauma;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// The medic's business at an outpost, once per stop, on a schedule after docking (<see cref="OutpostSchedule"/>):
/// 15 s fines, 45 s sell the surplus, 75 s pay blood donors, 105 s buy what cannot be made, 135 s draw O− blood (last, not skipped).
/// <c>ntcslog outpost</c> runs it at once, 5× faster, for testing.
/// </summary>
internal sealed class OutpostVisit
{
    private const float TestSpeed = 5;

    private readonly Action<string, Color?> print;
    private readonly Func<Character, string> drawBlood;
    private float elapsed = -1;     // seconds since docking; -1 = not started this stop
    private float speed = 1;
    private bool doneThisRound;

    internal OutpostVisit(Action<string, Color?> print, Func<Character, string> drawBlood)
    {
        this.print = print;
        this.drawBlood = drawBlood;
    }

    internal void OnRoundStarted()
    {
        elapsed = -1;
        doneThisRound = false;
    }

    /// <summary>Starts the visit now, 5× faster (testing). Works only in a campaign.</summary>
    internal string StartTest()
    {
        if (GameMain.GameSession?.Campaign is null) return "это работает только в кампании";
        elapsed = 0;
        speed = TestSpeed;
        return "проверка стоянки: штрафы через 3 с, продажа через 9 с, выплаты донорам через 15 с, покупка через 21 с, взятие крови O− через 27 с";
    }

    internal void Update(float deltaTime, Func<(Character Medic, StockPolicy Policy, Stock Stock, IReadOnlyList<SupplyPlan> Plans)?> context)
    {
        if (elapsed < 0)
        {
            if (doneThisRound || !Outpost.Docked() || GameMain.GameSession?.Campaign is null) return;
            // The medic walks to the medical merchant first (Shore); at most two minutes, then it is done by phone.
            if (!Shore.MedicReady) return;
            elapsed = 0;
            speed = 1;
        }

        var before = elapsed;
        elapsed += deltaTime;
        foreach (var step in OutpostSchedule.Due(before, elapsed, speed))
        {
            // The other roles buy at the same moment, with or without a medic.
            if (step == OutpostSchedule.Step.Buy) RolePurchases();
            if (context() is { } c) Run(step, c.Medic, c.Policy, c.Stock, c.Plans);
            else if (step == OutpostSchedule.Step.Fines) print("стоянка: нет бота-медика — медицинские дела пропущены", Color.Orange);
            // The organ payouts do not wait for a medic.
            else if (step == OutpostSchedule.Step.PayDonors)
                foreach (var line in Justice.PayStop()) print("стоянка, " + line, Color.LightGreen);
            if (step == OutpostSchedule.Step.DrawBlood) Finish();
        }
    }

    /// <summary>Engineer: fuel rods; security: turret ammunition and revolvers for the unarmed. All from the crew's bank, above its reserve.</summary>
    private void RolePurchases()
    {
        if (GameMain.GameSession?.Campaign is not { } campaign) return;
        var stores = HasStores(campaign);
        foreach (var line in Treasury.Tax(campaign)) print(line, Color.LightGreen);
        // The Defence Fund: its subsidy, then (in this order) turret ammunition, personal weapons, the officers' pay.
        if (Defense.Subsidize(campaign) is { } subsidy) print(subsidy, Color.LightGreen);
        Security.Bought.Clear();
        if (stores)
        {
            if (Engineer.BuyFuel(campaign) is { } fuel) print(fuel, null);
            foreach (var line in Security.BuyAmmo(campaign)) print(line, null);
            foreach (var line in Security.BuyArms(campaign)) print(line, null);
        }
        foreach (var line in Defense.PaySalaries()) print(line, Color.LightGreen);
        // Engineers, the helmsman and the captain: pay as a share of the bank above its reserve, fines, and each player's sheet.
        foreach (var line in Payroll.Settle(campaign)) print(line, Color.LightGreen);
        // Personal standing: one point back towards the faction's own at every stop.
        foreach (var line in Wanted.Recover()) print(line, null);
        // One line in chat, so the players see it (in multiplayer the console is the server's).
        if (Security.Bought.Count > 0 && (Security.Bots().FirstOrDefault() ?? Captain.Bot()
                ?? Character.CharacterList.FirstOrDefault(c => c.IsBot && !c.IsDead && c.IsOurCrew() && c.IsHuman)) is { } herald)
            herald.Report("Заявки проведены по ведомости: " + string.Join("; ", Security.Bought) + ".", identifier: "ntcslogistics.arms".ToIdentifier(), minDurationBetweenSimilar: 30);
    }

    private void Finish()
    {
        elapsed = -1;
        doneThisRound = true;
    }

    private void Run(OutpostSchedule.Step step, Character medic, StockPolicy policy, Stock stock, IReadOnlyList<SupplyPlan> plans)
    {
        var campaign = GameMain.GameSession?.Campaign;
        if (campaign is null) return;
        switch (step)
        {
            case OutpostSchedule.Step.Fines:
                CollectFines(campaign, medic);
                break;

            case OutpostSchedule.Step.Sell:
                if (!HasStores(campaign)) break;
                var sold = Outpost.SellExcess(campaign, policy, stock, medic);
                print(sold.Count > 0
                    ? $"стоянка, продажа: {Outpost.Format(sold)} — всего {sold.Sum(l => l.Total)} мк: половина в общий банк, половина в медфонд ({Ledger.Fund} мк)"
                    : "стоянка, продажа: излишков нет", sold.Count > 0 ? Color.LightGreen : null);
                if (sold.Count > 0) medic.Report("Продал излишки медикаментов: половина в общий банк, половина в медфонд.", identifier: "ntcslogistics.sell".ToIdentifier(), minDurationBetweenSimilar: 30);
                break;

            case OutpostSchedule.Step.PayDonors:
                PayDonors(campaign);
                foreach (var line in Justice.PayStop()) print("стоянка, " + line, Color.LightGreen);
                PaySalaries(campaign);
                break;

            case OutpostSchedule.Step.DrawBlood:
                print("стоянка, кровь: " + drawBlood(medic), Color.LightBlue);
                break;

            case OutpostSchedule.Step.Buy:
                if (!HasStores(campaign)) break;
                var (bought, fromFund, fromBank) = Outpost.BuyMissing(campaign, plans, medic, Trade.DefaultBudget);
                print(bought.Count > 0
                    ? $"стоянка, покупка: {Outpost.Format(bought)} — из медфонда {fromFund} мк, из общего банка {fromBank} мк"
                    : "стоянка, покупка: нечего или не на что", bought.Count > 0 ? Color.LightGreen : null);
                if (bought.Count > 0) medic.Report("Медицинские заявки проведены, поступление — в медшкаф.", identifier: "ntcslogistics.buy".ToIdentifier(), minDurationBetweenSimilar: 30);
                // The last word of the stop: the fund, in chat, so every player sees it (the console command works only on the host).
                medic.Report($"Доклад: медфонд — {Ledger.Fund} мк.", delay: 3, identifier: "ntcslogistics.fund".ToIdentifier(), minDurationBetweenSimilar: 30);
                break;
        }
    }

    private bool HasStores(CampaignMode campaign)
    {
        if (campaign.Map?.CurrentLocation?.Stores is { Count: > 0 }) return true;
        print("стоянка: у этой станции нет магазинов", Color.Orange);
        return false;
    }

    /// <summary>Drunk patients pay half of their treatment, attackers all of their victim's; into the medical fund.</summary>
    private void CollectFines(CampaignMode campaign, Character medic)
    {
        var fines = Fines.Compute(Ledger.TreatmentCost, Ledger.Drunk, Ledger.AttackerOf);
        if (fines.Count == 0)
        {
            print("стоянка, штрафы: никто не провинился", null);
        }
        foreach (var fine in fines)
        {
            var why = fine.Reason == FineReason.Drunk ? $"лечение в пьяном виде (50%)" : $"лечение {fine.Patient}, которого ранил";
            var taken = TakeFromWallet(campaign, fine.Payer, fine.Amount);
            if (taken is null)
            {
                print($"стоянка, штраф {fine.Payer}: {fine.Amount} мк за {why} — личного счёта нет (одиночная игра или бот), не списано", Color.Orange);
                continue;
            }
            if (taken.Value == 0)
            {
                print($"стоянка, штраф {fine.Payer}: {fine.Amount} мк за {why} — на личном счёте пусто, взять нечего", Color.Orange);
                continue;
            }
            Ledger.Fund += taken.Value;
            print($"стоянка, штраф {fine.Payer}: {taken} из {fine.Amount} мк за {why} → медфонд ({Ledger.Fund} мк)", Color.Orange);
            medic.Report($"{fine.Payer}, с вас {taken} мк за лечение.", identifier: $"ntcslogistics.fine.{fine.Payer}".ToIdentifier(), minDurationBetweenSimilar: 30);
            // The radio goes by headset channel: the payer also sees it on his own screen.
            if (Character.CharacterList.FirstOrDefault(c => c.Name == fine.Payer && !c.Removed) is { } payer)
                Ustav.Notice(payer, $"Медфонд: штраф {taken} мк — {why}.");
        }
        Ledger.NewTrip();
        CollectDeathFines(campaign);
        PayPremiums(campaign);
    }

    /// <summary>50 mk from the fund for each save from collapse, shared by the players who treated the patient.</summary>
    private void PayPremiums(CampaignMode campaign)
    {
        foreach (var (patient, savers) in Ledger.Saves)
        {
            var each = Premiums.Each(savers.Count);
            if (each <= 0)
            {
                print($"стоянка, премия: {patient} спасён из коллапса ботом — премии нет", null);
                continue;
            }
            foreach (var saver in savers)
            {
                var person = Character.CharacterList.FirstOrDefault(c => c.Name == saver && !c.Removed);
                if (person is null || !GiveFromFund(campaign, person, each))
                {
                    print($"стоянка, премия {saver} за {patient}: {each} мк — не выплачено (нет счёта или в фонде пусто)", null);
                    continue;
                }
                print($"стоянка, премия {saver}: {each} мк за спасение {patient} из коллапса (медфонд {Ledger.Fund} мк)", Color.LightGreen);
            }
        }
        Ledger.Saves.Clear();
    }

    /// <summary>Each death on board since the last stop: the player medics pay 100 mk (50 for pressure) into the fund; no debt.</summary>
    private void CollectDeathFines(CampaignMode campaign)
    {
        if (Ledger.Deaths.Count == 0) return;
        var total = Ledger.Deaths.Sum(d => d.Fine);
        var who = string.Join(", ", Ledger.Deaths.Select(d => $"{d.Name} ({d.Cause})"));
        Ledger.Deaths.Clear();
        var medics = Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew() && c.HasJob("medicaldoctor")).ToList();
        if (medics.Count == 0)
        {
            print($"стоянка, смерти на борту: {who} — медиков-игроков нет, штраф {total} мк брать не с кого", null);
            return;
        }
        var each = DeathFines.Each(total, medics.Count);
        foreach (var medic in medics)
        {
            var taken = TakeFromWallet(campaign, medic.Name, each);
            if (taken is null)
            {
                print($"стоянка, смерти на борту ({who}): штраф медику {medic.Name} {each} мк — личного счёта нет", null);
                continue;
            }
            Ledger.Fund += taken.Value;
            print($"стоянка, смерти на борту ({who}): медик {medic.Name} платит {taken} из {each} мк → медфонд ({Ledger.Fund} мк)", Color.Orange);
        }
    }

    /// <summary>Pays the donors waiting for their money now (right after the blood is drawn).</summary>
    internal void PayDonorsNow()
    {
        if (GameMain.GameSession?.Campaign is { } campaign) PayDonors(campaign);
    }

    /// <summary>O− donors get the blood's price from the crew's bank.</summary>
    private void PayDonors(CampaignMode campaign)
    {
        if (Ledger.DonorsToPay.Count == 0)
        {
            print("стоянка, донорам: выплат нет", null);
            return;
        }
        foreach (var (donor, amount) in Ledger.DonorsToPay.ToList())
        {
            if (!GiveToWallet(campaign, donor, amount))
            {
                print($"стоянка, донору {donor.Name}: {amount} мк — личного счёта нет или в банке не хватает, не выплачено", Color.Orange);
                continue;
            }
            print($"стоянка, донору {donor.Name}: {amount} мк из общего банка за пакет крови O−", Color.LightGreen);
        }
        Ledger.DonorsToPay.Clear();
    }

    /// <summary>Share of the medical fund paid out each stop as salary, split equally among the players who are medics.</summary>
    internal const double SalaryShare = 0.10;

    /// <summary>10% of the fund, equally to every player (not bot) whose job is medic. Only players have wallets.</summary>
    private void PaySalaries(CampaignMode campaign)
    {
        var medics = Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew() && c.HasJob("medicaldoctor")).ToList();
        if (medics.Count == 0 || Ledger.Fund <= 0) return;
        var each = (int)Math.Floor(Ledger.Fund * SalaryShare / medics.Count);
        if (each <= 0) return;
        foreach (var medic in medics)
        {
            if (!GiveFromFund(campaign, medic, each))
            {
                print($"стоянка, зарплата медику {medic.Name}: {each} мк — личного счёта нет (одиночная игра)", null);
                continue;
            }
            print($"стоянка, зарплата медику {medic.Name}: {each} мк из медфонда (осталось {Ledger.Fund} мк)", Color.LightGreen);
        }
    }

    private static bool GiveFromFund(CampaignMode campaign, Character to, int amount)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character == to) is not { } client || amount > Ledger.Fund) return false;
        Ledger.Fund -= amount;
        campaign.GetWallet(client).Give(amount);
        return true;
#else
        return false;
#endif
    }

    /// <summary>Takes up to <paramref name="amount"/> from a player's own wallet. Null when the payer has none (single player, bots).</summary>
    private static int? TakeFromWallet(CampaignMode campaign, string payerName, int amount)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character?.Name == payerName || c.Name == payerName) is not { } client) return null;
        var wallet = campaign.GetWallet(client);
        var taken = Fines.Collectable(amount, wallet.Balance);
        return taken > 0 && wallet.TryDeduct(taken) ? taken : 0;
#else
        return null;
#endif
    }

    private static bool GiveToWallet(CampaignMode campaign, Character donor, int amount)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character == donor) is not { } client) return false;
        if (!campaign.Bank.TryDeduct(amount)) return false;
        campaign.GetWallet(client).Give(amount);
        return true;
#else
        return false;
#endif
    }
}
