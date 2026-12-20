using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The Defence Fund («Фонд обороны»). At every outpost stop it gets 10% of the crew's bank — it lives on that subsidy alone. Spent in
/// this order: turret ammunition and the like, then personal weapons and rounds, then the security officers' pay. Pay goes to the
/// players who are security officers, at the outpost like the medics' salary but half of it: 5% of the fund, split equally, plus
/// 10 mk for each enemy the crew killed since the last stop. Kept with the campaign.
/// </summary>
internal static class Defense
{
    internal const double SubsidyShare = 0.10;
    internal const double SalaryShare = 0.05;
    internal const int KillPay = 10;

    internal static int Fund { get; set; }

    /// <summary>Kill pay earned since the last stop, by player name.</summary>
    internal static readonly Dictionary<string, int> Earned = new();

    /// <summary>The fund's purse for <see cref="Shop.Buy"/>: everything in it (with a bank fallback when there is no ammunition at all).</summary>
    internal static int Spendable(CampaignMode campaign, bool urgent) => Fund + (urgent ? campaign.Bank.Balance : 0);

    internal static bool Take(CampaignMode campaign, int amount)
    {
        if (amount <= Fund) { Fund -= amount; return true; }
        // Only for a critical buy (nothing left to shoot): what the fund lacks comes from the bank.
        var rest = amount - Fund;
        if (!campaign.Bank.TryDeduct(rest)) return false;
        Fund = 0;
        return true;
    }

    /// <summary>10% of the bank into the fund (once per stop).</summary>
    internal static string? Subsidize(CampaignMode campaign)
    {
        var amount = (int)Math.Floor(campaign.Bank.Balance * SubsidyShare);
        if (amount <= 0 || !campaign.Bank.TryDeduct(amount)) return null;
        Fund += amount;
        return $"Фонд обороны: +{amount} мк (10% общего банка), в фонде {Fund} мк";
    }

    /// <summary>An enemy killed by our crew: 10 mk to each player security officer, paid at the next stop.</summary>
    internal static void Kill(IEnumerable<Character> guards)
    {
        foreach (var g in guards) Earned[g.Name] = Earned.GetValueOrDefault(g.Name) + KillPay;
    }

    /// <summary>The officers' pay, last: 5% of what is left in the fund, split equally, plus their kill pay.</summary>
    internal static IEnumerable<string> PaySalaries()
    {
        var guards = Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew() && c.HasJob("securityofficer")).ToList();
        if (guards.Count == 0) { Earned.Clear(); yield break; }
        var each = (int)Math.Floor(Fund * SalaryShare / guards.Count);
        foreach (var g in guards)
        {
            var kills = Earned.GetValueOrDefault(g.Name);
            var pay = Math.Min(each + kills, Fund);
            if (pay <= 0) continue;
            Fund -= pay;
            g.Wallet.Give(pay);
            Earned.Remove(g.Name);
            Ustav.Notice(g, $"Фонд обороны: зарплата {pay} мк{(kills > 0 ? $" (из них {kills} мк за уничтоженных)" : "")}.");
            yield return $"Фонд обороны: зарплата СБ {g.Name} — {pay} мк{(kills > 0 ? $", из них за уничтоженных {kills}" : "")}; в фонде {Fund} мк";
        }
    }

    internal static void Save(XElement root)
    {
        root.SetAttributeValue("defense", Fund);
        foreach (var (name, amount) in Earned) root.Add(new XElement("killpay", new XAttribute("name", name), new XAttribute("amount", amount)));
    }

    internal static void Load(XElement? root)
    {
        Fund = 0;
        Earned.Clear();
        if (root is null) return;
        if (int.TryParse(root.Attribute("defense")?.Value, out var f)) Fund = f;
        foreach (var e in root.Elements("killpay"))
            if (int.TryParse(e.Attribute("amount")?.Value, out var a)) Earned[e.Attribute("name")?.Value ?? ""] = a;
    }
}
