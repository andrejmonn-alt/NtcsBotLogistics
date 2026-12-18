using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// The highest measure and voluntary donation (Neurotrauma body parts):
/// <list type="bullet">
/// <item>the medic passes the sentence himself: for murder (a crewmate dies within a minute of being hurt by another) or for unpaid
/// fines above 2000 mk; it is carried out once the convict lies in the medical bay handcuffed or unconscious;</item>
/// <item>anyone may give himself to medicine by handing the medic his own ID card, once per 10 rounds;</item>
/// <item>the body is sold by phone; sentence: a third each to the bank, the fund and the victims (rest to the bank), at once;
/// voluntary: half to the donor, 10% of the value per round, the other half shared by the fund and the bank.</item>
/// </list>
/// Everything here is kept with the campaign save.
/// </summary>
internal static class Justice
{
    internal sealed record Sentence(string Convict, string Reason, IReadOnlyList<string> Victims);
    internal sealed record Escrow(string Donor, int BodyValue, int Left);

    internal static int Round { get; private set; }
    internal static readonly Dictionary<string, int> Debt = new();
    internal static readonly Dictionary<string, Sentence> Sentences = new();
    internal static readonly List<Escrow> Escrows = new();
    internal static readonly Dictionary<string, int> DonatedInRound = new();
    /// <summary>Whom each person has hurt (for the victims' share of a debt sentence).</summary>
    internal static readonly Dictionary<string, HashSet<string>> Hurt = new();

    /// <summary>Raised when a sentence is passed (for the medic's announcement).</summary>
    internal static Action<Sentence>? Passed;

    private static readonly Dictionary<string, (string Attacker, double At)> lastHit = new();
    private static readonly HashSet<string> knownDead = new();
    private static double clock;

    internal static void Update(float deltaTime)
    {
        clock += deltaTime;
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsHuman || !c.IsOnPlayerTeam || c.Removed) continue;
            if (!c.IsDead)
            {
                knownDead.Remove(c.Name);
                continue;
            }
            if (!knownDead.Add(c.Name)) continue;
            if (lastHit.TryGetValue(c.Name, out var hit) && clock - hit.At <= Harvest.MurderWindowSeconds && hit.Attacker != c.Name)
                Pass(hit.Attacker, $"убийство {c.Name}", [c.Name]);
        }
    }

    internal static void OnHit(string victim, string attacker)
    {
        lastHit[victim] = (attacker, clock);
        if (!Hurt.TryGetValue(attacker, out var set)) Hurt[attacker] = set = new HashSet<string>();
        set.Add(victim);
    }

    /// <summary>A fine was only partly collected: the rest becomes debt; above the limit, the sentence.</summary>
    internal static void AddDebt(string payer, int unpaid)
    {
        if (unpaid <= 0) return;
        Debt[payer] = Debt.GetValueOrDefault(payer) + unpaid;
        if (Debt[payer] > Harvest.DebtLimit)
            Pass(payer, $"долг медфонду {Debt[payer]} мк", Hurt.TryGetValue(payer, out var hurt) ? hurt.ToList() : []);
    }

    private static void Pass(string convict, string reason, IReadOnlyList<string> victims)
    {
        if (Sentences.ContainsKey(convict)) return;
        var sentence = new Sentence(convict, reason, victims);
        Sentences[convict] = sentence;
        Passed?.Invoke(sentence);
    }

    internal static bool Pardon(string name) => Sentences.Remove(name);

    /// <summary>May this person give himself to medicine now? Null when yes, else why not.</summary>
    internal static string? CannotDonate(string name) =>
        DonatedInRound.TryGetValue(name, out var round) && Round - round < Harvest.DonationCooldownRounds
            ? $"ещё рано: можно раз в {Harvest.DonationCooldownRounds} раундов, следующий раз через {Harvest.DonationCooldownRounds - (Round - round)}"
            : null;

    /// <summary>
    /// Takes every part still there, sells it by phone and shares the money. Returns the console line.
    /// The body parts are taken as Neurotrauma's afflictions (organ removed, limb amputated); heart and brain loss are fatal.
    /// </summary>
    internal static string Carry(Character medic, Character person, Harvest.Mode mode, IReadOnlyList<string> victims)
    {
        var value = 0;
        var taken = new List<string>();
        foreach (var part in Harvest.Parts)
        {
            if (!ItemPrefab.Prefabs.TryGet(part.ItemId.ToIdentifier(), out var prefab)) continue;
            if (part.RemovedAffliction is { } removed)
            {
                if (Blood.Strength(person, removed) > 0) continue;
                var damage = part.DamageAffliction is { } d ? Blood.Strength(person, d) : 0;
                value += Harvest.Worth(SalePrice(prefab), part.Count, damage);
                Blood.AddAffliction(person, removed, 100, medic);
            }
            else if (part.Limb is { } limbName && Enum.TryParse<LimbType>(limbName, out var limbType)
                     && person.AnimController.GetLimb(limbType) is { } limb
                     && AfflictionPrefab.Prefabs.TryGet("amputation_nt".ToIdentifier(), out var amputation))
            {
                value += Harvest.Worth(SalePrice(prefab), part.Count, 0);
                person.CharacterHealth.ApplyAffliction(limb, amputation.Instantiate(100, medic));
            }
            else continue;
            taken.Add(prefab.Name.Value);
        }
        Blood.AddAffliction(person, "brainremoved", 100, medic);

        var shares = Harvest.Split(value, mode);
        var campaign = GameMain.GameSession?.Campaign;
        campaign?.Bank.Give(shares.Bank);
        Ledger.Fund += shares.Fund;
        string personPart;
        if (mode == Harvest.Mode.Sentence)
        {
            Sentences.Remove(person.Name);
            Debt.Remove(person.Name);
            personPart = PayVictims(campaign, victims, shares.Person);
        }
        else
        {
            DonatedInRound[person.Name] = Round;
            Escrows.Add(new Escrow(person.Name, value, shares.Person));
            personPart = $"{person.Name} получит {shares.Person} мк: по {Harvest.Installment(value, shares.Person)} мк каждый раунд";
        }
        var what = taken.Count > 0 ? string.Join(", ", taken) : "ничего пригодного";
        return $"{person.Name}: изъято — {what}; продано по телефону за {value} мк: общий банк {shares.Bank}, медфонд {shares.Fund}, {personPart}";
    }

    /// <summary>The victims' third, equally; whatever cannot be paid to a person goes to the bank.</summary>
    private static string PayVictims(CampaignMode? campaign, IReadOnlyList<string> victims, int amount)
    {
        if (amount <= 0) return "пострадавшим 0 мк";
        if (victims.Count == 0)
        {
            campaign?.Bank.Give(amount);
            return $"пострадавших нет — {amount} мк в общий банк";
        }
        var each = amount / victims.Count;
        var lines = new List<string>();
        var toBank = amount - each * victims.Count;
        foreach (var victim in victims)
        {
            if (PayPerson(campaign, victim, each)) lines.Add($"{victim} {each} мк");
            else toBank += each;
        }
        if (toBank > 0) campaign?.Bank.Give(toBank);
        return lines.Count > 0 ? $"пострадавшим: {string.Join(", ", lines)}" + (toBank > 0 ? $", остаток {toBank} мк в общий банк" : "")
                               : $"пострадавшим платить некому — {amount} мк в общий банк";
    }

    /// <summary>
    /// Pays a person. Multiplayer: into their own wallet, when they are on the server. Single player: there is one purse, the bank.
    /// </summary>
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

    /// <summary>Round start: the round counter, and this round's payments to donors. Returns console lines.</summary>
    internal static List<string> OnRoundStarted()
    {
        Round++;
        lastHit.Clear();
        knownDead.Clear();
        var lines = new List<string>();
        var campaign = GameMain.GameSession?.Campaign;
        for (var i = Escrows.Count - 1; i >= 0; i--)
        {
            var escrow = Escrows[i];
            var pay = Harvest.Installment(escrow.BodyValue, escrow.Left);
            if (pay <= 0 || !PayPerson(campaign, escrow.Donor, pay))
            {
                if (pay > 0) lines.Add($"донору {escrow.Donor}: {pay} мк не выплачено (нет на сервере) — в следующий раунд");
                continue;
            }
            var left = escrow.Left - pay;
            if (left <= 0) Escrows.RemoveAt(i);
            else Escrows[i] = escrow with { Left = left };
            lines.Add($"донору {escrow.Donor}: выплачено {pay} мк, осталось {Math.Max(0, left)} мк");
        }
        return lines;
    }

    /// <summary>Sale price of a part: the best price of the outpost's stores when docked, else the usual station price.</summary>
    private static int SalePrice(ItemPrefab prefab)
    {
        var stores = Outpost.Docked() ? GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Stores?.Values : null;
        var best = stores is null ? 0 : stores.Select(s => s.GetAdjustedItemSellPrice(prefab)).DefaultIfEmpty(0).Max();
        return best > 0 ? best : (int)Math.Round((prefab.DefaultPrice?.Price ?? 0) * Harvest.DefaultSellShare);
    }

    internal static void Save(XElement root)
    {
        root.SetAttributeValue("round", Round);
        foreach (var (name, amount) in Debt) root.Add(new XElement("debt", new XAttribute("name", name), new XAttribute("amount", amount)));
        foreach (var s in Sentences.Values)
            root.Add(new XElement("sentence", new XAttribute("name", s.Convict), new XAttribute("reason", s.Reason), new XAttribute("victims", string.Join("|", s.Victims))));
        foreach (var e in Escrows)
            root.Add(new XElement("escrow", new XAttribute("name", e.Donor), new XAttribute("value", e.BodyValue), new XAttribute("left", e.Left)));
        foreach (var (name, round) in DonatedInRound) root.Add(new XElement("donated", new XAttribute("name", name), new XAttribute("round", round)));
    }

    internal static void Load(XElement? root)
    {
        Round = 0;
        Debt.Clear();
        Sentences.Clear();
        Escrows.Clear();
        DonatedInRound.Clear();
        Hurt.Clear();
        if (root is null) return;
        Round = int.TryParse(root.Attribute("round")?.Value, out var r) ? r : 0;
        foreach (var e in root.Elements("debt"))
            if (int.TryParse(e.Attribute("amount")?.Value, out var a)) Debt[e.Attribute("name")?.Value ?? ""] = a;
        foreach (var e in root.Elements("sentence"))
        {
            var name = e.Attribute("name")?.Value ?? "";
            var victims = (e.Attribute("victims")?.Value ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
            Sentences[name] = new Sentence(name, e.Attribute("reason")?.Value ?? "", victims);
        }
        foreach (var e in root.Elements("escrow"))
            if (int.TryParse(e.Attribute("value")?.Value, out var v) && int.TryParse(e.Attribute("left")?.Value, out var l))
                Escrows.Add(new Escrow(e.Attribute("name")?.Value ?? "", v, l));
        foreach (var e in root.Elements("donated"))
            if (int.TryParse(e.Attribute("round")?.Value, out var dr)) DonatedInRound[e.Attribute("name")?.Value ?? ""] = dr;
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"раунд кампании: {Round}";
        foreach (var (name, amount) in Debt) yield return $"  долг {name}: {amount} мк (высшая мера при > {Harvest.DebtLimit})";
        foreach (var s in Sentences.Values) yield return $"  ПРИГОВОР {s.Convict}: {s.Reason}";
        foreach (var e in Escrows) yield return $"  донору {e.Donor}: осталось выплатить {e.Left} мк";
    }
}
