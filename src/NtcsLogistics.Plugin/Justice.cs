using System.Xml.Linq;
using Barotrauma;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// Giving oneself to medicine (Neurotrauma body parts): anyone hands the medic his own ID card, once per 10 rounds. The medic takes
/// the organs and limbs; the body's value then pays out for ten rounds, 10% a round, out of nowhere: half to the donor, a quarter each
/// to the medical fund and the crew's bank. Kept with the campaign save.
/// </summary>
internal static class Justice
{
    internal sealed record Payout(string Donor, int BodyValue, int Left);

    internal static int Round { get; private set; }
    internal static readonly List<Payout> Payouts = new();
    internal static readonly Dictionary<string, int> DonatedInRound = new();

    /// <summary>May this person give himself to medicine now? Null when yes, else why not.</summary>
    internal static string? CannotDonate(string name) =>
        DonatedInRound.TryGetValue(name, out var round) && Round - round < Harvest.DonationCooldownRounds
            ? $"ещё рано: можно раз в {Harvest.DonationCooldownRounds} стоянок, следующий раз через {Harvest.DonationCooldownRounds - (Round - round)}"
            : null;

    /// <summary>
    /// Takes every part still there and starts the payouts. Returns the console line. The parts are taken as Neurotrauma's
    /// afflictions (organ removed, limb amputated); the body does not survive it.
    /// </summary>
    internal static string Carry(Character medic, Character donor)
    {
        var value = 0;
        var taken = new List<string>();
        foreach (var part in Harvest.Parts)
        {
            if (!ItemPrefab.Prefabs.TryGet(part.ItemId.ToIdentifier(), out var prefab)) continue;
            if (part.RemovedAffliction is { } removed)
            {
                if (Blood.Strength(donor, removed) > 0) continue;
                var damage = part.DamageAffliction is { } d ? Blood.Strength(donor, d) : 0;
                value += Harvest.Worth(SalePrice(prefab), part.Count, damage);
                Blood.AddAffliction(donor, removed, 100, medic);
            }
            else if (part.Limb is { } limbName && Enum.TryParse<LimbType>(limbName, out var limbType)
                     && donor.AnimController.GetLimb(limbType) is { } limb
                     && AfflictionPrefab.Prefabs.TryGet("amputation_nt".ToIdentifier(), out var amputation))
            {
                value += Harvest.Worth(SalePrice(prefab), part.Count, 0);
                donor.CharacterHealth.ApplyAffliction(limb, amputation.Instantiate(100, medic));
            }
            else continue;
            taken.Add(prefab.Name.Value);
        }
        Blood.AddAffliction(donor, "brainremoved", 100, medic);

        DonatedInRound[donor.Name] = Round;
        if (value > 0) Payouts.Add(new Payout(donor.Name, value, value));
        var first = Harvest.Split(Harvest.Installment(value, value));
        var what = taken.Count > 0 ? string.Join(", ", taken) : "ничего пригодного";
        return $"{donor.Name}: изъято — {what}; стоимость тела {value} мк, 10 стоянок по ~{first.Donor + first.Fund + first.Bank} мк: " +
               $"{donor.Name} {first.Donor}, медфонд {first.Fund}, общий банк {first.Bank}";
    }

    /// <summary>Pays a person: multiplayer — into their own wallet, when they are on the server; single player — the bank, the only purse.</summary>
    private static bool PayPerson(CampaignMode? campaign, string name, int amount)
    {
        if (campaign is null || amount <= 0) return false;
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character?.Name == name || c.Name == name) is not { } client) return false;
        campaign.GetWallet(client).Give(amount);
        return true;
#else
        if (GameMain.NetworkMember is not null) return false;
        campaign.Bank.Give(amount);
        return true;
#endif
    }

    /// <summary>
    /// Once per stop at an outpost (the payout step of the visit): the stop counter, and this stop's payouts. "Round" here means a stop,
    /// so ten payouts are ten stops, and the 10-round wait between donations is ten stops too. Returns console lines.
    /// </summary>
    internal static List<string> PayStop()
    {
        Round++;
        var lines = new List<string>();
        var campaign = GameMain.GameSession?.Campaign;
        if (campaign is null) return lines;
        for (var i = Payouts.Count - 1; i >= 0; i--)
        {
            var payout = Payouts[i];
            var payment = Harvest.Installment(payout.BodyValue, payout.Left);
            var shares = Harvest.Split(payment);
            // The donor's half waits for him if he is not on the server; the fund's and the bank's are paid anyway.
            if (!PayPerson(campaign, payout.Donor, shares.Donor))
            {
                lines.Add($"донор {payout.Donor}: его {shares.Donor} мк ждут (нет на сервере)");
                continue;
            }
            Ledger.Fund += shares.Fund;
            campaign.Bank.Give(shares.Bank);
            var left = payout.Left - payment;
            if (left <= 0) Payouts.RemoveAt(i);
            else Payouts[i] = payout with { Left = left };
            lines.Add($"донор {payout.Donor}: {payment} мк — ему {shares.Donor}, медфонд {shares.Fund}, общий банк {shares.Bank}; осталось {Math.Max(0, left)} мк");
        }
        return lines;
    }

    /// <summary>Price of a part: what the outpost's best store would pay when docked, else the usual station price (30% of base).</summary>
    private static int SalePrice(ItemPrefab prefab)
    {
        var stores = Outpost.Docked() ? GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Stores?.Values : null;
        var best = stores is null ? 0 : stores.Select(s => s.GetAdjustedItemSellPrice(prefab)).DefaultIfEmpty(0).Max();
        return best > 0 ? best : (int)Math.Round((prefab.DefaultPrice?.Price ?? 0) * Harvest.DefaultSellShare);
    }

    internal static void Save(XElement root)
    {
        root.SetAttributeValue("round", Round);
        foreach (var p in Payouts)
            root.Add(new XElement("payout", new XAttribute("name", p.Donor), new XAttribute("value", p.BodyValue), new XAttribute("left", p.Left)));
        foreach (var (name, round) in DonatedInRound) root.Add(new XElement("donated", new XAttribute("name", name), new XAttribute("round", round)));
    }

    internal static void Load(XElement? root)
    {
        Round = 0;
        Payouts.Clear();
        DonatedInRound.Clear();
        if (root is null) return;
        Round = int.TryParse(root.Attribute("round")?.Value, out var r) ? r : 0;
        foreach (var e in root.Elements("payout"))
            if (int.TryParse(e.Attribute("value")?.Value, out var v) && int.TryParse(e.Attribute("left")?.Value, out var l))
                Payouts.Add(new Payout(e.Attribute("name")?.Value ?? "", v, l));
        foreach (var e in root.Elements("donated"))
            if (int.TryParse(e.Attribute("round")?.Value, out var dr)) DonatedInRound[e.Attribute("name")?.Value ?? ""] = dr;
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"стоянок у аванпостов (счёт для доноров): {Round}";
        foreach (var p in Payouts) yield return $"  донор {p.Donor}: стоимость тела {p.BodyValue} мк, осталось выплатить {p.Left} мк";
    }
}
