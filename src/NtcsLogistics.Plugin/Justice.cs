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
    /// <param name="Owed">The donor's shares not yet paid (he was not on the server at a stop): paid when he is back.</param>
    /// <param name="Convict">Taken apart by sentence: his half goes to the bank, not to him.</param>
    internal sealed record Payout(string Donor, int BodyValue, int Left, int Owed = 0, bool Convict = false);

    internal static int Round { get; private set; }
    internal static readonly List<Payout> Payouts = new();
    internal static readonly Dictionary<string, int> DonatedInRound = new();

    /// <summary>Handed over to medicine by a card this round (<see cref="Logistics"/>): his death is nobody's failure.</summary>
    internal static readonly HashSet<Character> GivenToMedicine = new();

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
                     && donor.CharacterHealth.GetAffliction("amputation_nt".ToIdentifier(), limb) is null   // not twice (arms were taken in two passes)
                     && AfflictionPrefab.Prefabs.TryGet("amputation_nt".ToIdentifier(), out var amputation))
            {
                value += Harvest.Worth(SalePrice(prefab), part.Count, 0);
                donor.CharacterHealth.ApplyAffliction(limb, amputation.Instantiate(100, medic));
            }
            else continue;
            taken.Add(prefab.Name.Value);
        }
        Blood.AddAffliction(donor, "brainremoved", 100, medic);
        // The body does not survive it — at once, not minutes later: alive, he was handed to the medic again and again («приговор
        // передан медику снова», Moses, Klein, Bradley) until he died between two harvests.
        if (!donor.IsDead) donor.Kill(CauseOfDeathType.Unknown, null);

        DonatedInRound[donor.Name] = Round;
        var convict = Security.IsSentenced(donor);
        if (value > 0) Payouts.Add(new Payout(donor.Name, value, value, 0, convict));
        var first = Harvest.Split(Harvest.Installment(value, value));
        var what = taken.Count > 0 ? string.Join(", ", taken) : "ничего пригодного";
        return $"{donor.Name}{(convict ? " (по приговору)" : "")}: изъято — {what}; стоимость тела {value} мк, 10 стоянок по ~{first.Donor + first.Fund + first.Bank} мк: " +
               (convict ? $"медфонд {first.Fund}, общий банк {first.Bank + first.Donor} (доля осуждённого — в банк)"
                        : $"{donor.Name} {first.Donor}, медфонд {first.Fund}, общий банк {first.Bank}");
    }

    /// <summary>Pays a person: multiplayer — into their own wallet, when they are on the server; single player — the bank, the only purse.</summary>
    internal static bool PayPerson(CampaignMode? campaign, string name, int amount)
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
        Donors.PayDebts();
        var campaign = GameMain.GameSession?.Campaign;
        if (campaign is null) return lines;
        for (var i = Payouts.Count - 1; i >= 0; i--)
        {
            var payout = Payouts[i];
            var payment = payout.Left > 0 ? Harvest.Installment(payout.BodyValue, payout.Left) : 0;
            var shares = Harvest.Split(payment);
            // The fund's and the bank's quarters are paid every stop. The donor's half: a convict's goes to the bank; anyone else's
            // to him, or it waits (with whatever is already owed) until he is on the server.
            Ledger.Fund += shares.Fund;
            campaign.Bank.Give(shares.Bank);
            var owed = payout.Owed;
            string mine;
            if (payout.Convict)
            {
                campaign.Bank.Give(shares.Donor);
                mine = $"доля осуждённого {shares.Donor} — в банк";
            }
            else if (PayPerson(campaign, payout.Donor, shares.Donor + owed))
            {
                mine = $"ему {shares.Donor + owed}{(owed > 0 ? $" (с долгом {owed})" : "")}";
                owed = 0;
            }
            else
            {
                owed += shares.Donor;
                mine = $"его {shares.Donor} мк ждут (нет на сервере), долг ему {owed}";
            }
            var left = Math.Max(0, payout.Left - payment);
            if (left <= 0 && owed <= 0) Payouts.RemoveAt(i);
            else Payouts[i] = payout with { Left = left, Owed = owed };
            lines.Add($"донор {payout.Donor}: {payment} мк — {mine}, медфонд {shares.Fund}, общий банк {shares.Bank}; осталось {left} мк");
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
        Donors.Save(root);
        foreach (var p in Payouts)
            root.Add(new XElement("payout", new XAttribute("name", p.Donor), new XAttribute("value", p.BodyValue), new XAttribute("left", p.Left),
                new XAttribute("owed", p.Owed), new XAttribute("convict", p.Convict)));
        foreach (var (name, round) in DonatedInRound) root.Add(new XElement("donated", new XAttribute("name", name), new XAttribute("round", round)));
    }

    internal static void Load(XElement? root)
    {
        Round = 0;
        Payouts.Clear();
        DonatedInRound.Clear();
        Donors.Load(root);
        if (root is null) return;
        Round = int.TryParse(root.Attribute("round")?.Value, out var r) ? r : 0;
        foreach (var e in root.Elements("payout"))
            if (int.TryParse(e.Attribute("value")?.Value, out var v) && int.TryParse(e.Attribute("left")?.Value, out var l))
                Payouts.Add(new Payout(e.Attribute("name")?.Value ?? "", v, l,
                    int.TryParse(e.Attribute("owed")?.Value, out var o) ? o : 0, bool.TryParse(e.Attribute("convict")?.Value, out var cv) && cv));
        foreach (var e in root.Elements("donated"))
            if (int.TryParse(e.Attribute("round")?.Value, out var dr)) DonatedInRound[e.Attribute("name")?.Value ?? ""] = dr;
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"стоянок у аванпостов (счёт для доноров): {Round}";
        foreach (var p in Payouts)
            yield return $"  донор {p.Donor}{(p.Convict ? " (по приговору)" : "")}: стоимость тела {p.BodyValue} мк, осталось выплатить {p.Left} мк{(p.Owed > 0 ? $", долг ему {p.Owed}" : "")}";
    }
}
