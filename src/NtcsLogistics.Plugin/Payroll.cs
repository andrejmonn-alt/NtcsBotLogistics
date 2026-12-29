using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Pay and fines for the players who are engineers, at the helm, or the captain — the roles that had none. Watched during the
/// crossing, settled at the next outpost stop; every player gets his own «табель» on screen. Players only (bots have no wallets).
///
/// Pay is a share of the bank above its 3 000 mk reserve, never of the reserve itself: 1% for doing the job, up to 2% more for doing
/// it well — at most 3%. A bank at or below the reserve pays no salaries (fines still apply).
/// - Engineer: +2% for 300 percent of electrical condition he restored himself (less — in proportion).
///   Fines: a total blackout away from an outpost (every junction box dead) — 20 mk per minute; at the stop, 10 mk for each
///   electrical device still broken (mechanics pay the same for mechanical ones).
/// - Helmsman (the player longest at the navigation terminal, at least a minute): 1% + 1% for the stop reached + 1% with no
///   impacts. An impact (hull damage with no attacker, no enemy near, the sub moving) costs whoever is at the helm the shipyard's
///   price of that damage plus 10 mk — and that damage no longer counts in the mechanics' hull fine.
/// - Captain: 1% + 2% × the share of the crossing's missions completed.
/// </summary>
internal static class Payroll
{
    internal const int Reserve = 3000;
    internal const double BasePct = 0.01, BonusPct = 0.02;
    internal const float FullRepair = 300;
    internal const int BlackoutPerMinute = 20, BrokenDevice = 10, ImpactFee = 10;

    // ---- the crossing's record (kept with the campaign until the stop) ----
    internal static readonly Dictionary<string, float> Restored = new();      // engineer → percent of electrical condition
    internal static readonly Dictionary<string, float> HelmSeconds = new();
    private static float botHelmSeconds;
    internal static readonly Dictionary<string, int> ImpactFines = new();      // helmsman → mk owed for impacts
    internal static readonly Dictionary<string, int> Impacts = new();
    internal static float BlackoutSeconds;
    internal static int MissionsTaken, MissionsDone;
    /// <summary>Hull damage already paid by a helmsman (mk): taken off the mechanics' hull fine at the shipyard.</summary>
    internal static int ImpactCostPaid;

    private static readonly Dictionary<Item, float> lastCondition = new();
    /// <summary>Our sub's walls watched for rock impacts, with the handler on each (taken off at round end and unload).</summary>
    private static readonly Dictionary<Structure, Structure.OnHealthChangedHandler> watchedWalls = new();
    private static float timer, blackoutCharged;
    private static double impactUntil;
    private static string? impactHelm;
    private static float impactDamage;

    private static bool Wallets => GameMain.NetworkMember is not null && GameMain.GameSession?.Campaign is not null && Logistics.RunsAi;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if (!Wallets || Submarine.MainSub is not { } sub) return;
        timer -= deltaTime;
        CloseImpact(print);
        if (timer > 0) return;
        var step = 1 - timer;   // about a second
        timer = 1;
        WatchWalls(sub);
        Repairs(sub);
        Helm(sub, step);
        Blackout(sub, step, print);
    }

    private static bool OurPart(Submarine? s, Submarine sub) => s is not null && (s == sub || sub.DockedTo.Contains(s)) && s.Info.Type == SubmarineType.Player;

    private static bool AtSea => !Outpost.Docked() && Level.Loaded is { } l && l.Type != LevelData.LevelType.Outpost;

    /// <summary>Electrical items whose condition went up while a player engineer was fixing them.</summary>
    private static void Repairs(Submarine sub)
    {
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || !OurPart(item.Submarine, sub) || item.GetComponent<Repairable>() is not { } rep) continue;
            var now = item.Condition / Math.Max(1, item.MaxCondition) * 100;
            var before = lastCondition.TryGetValue(item, out var b) ? b : now;
            lastCondition[item] = now;
            if (now <= before || rep.CurrentFixer is not { IsBot: false } fixer || !fixer.HasJob("engineer") || Kind(rep) != "electrical") continue;
            Restored[fixer.Name] = Restored.GetValueOrDefault(fixer.Name) + (now - before);
        }
        lastCondition.Keys.Where(i => i.Removed).ToList().ForEach(i => lastCondition.Remove(i));
    }

    /// <summary>Electrical or mechanical: the repair skill it asks most of (a tie goes to electrical).</summary>
    internal static string Kind(Repairable rep) =>
        rep.RequiredSkills.Where(s => s is not null).OrderByDescending(s => s.Level).ThenBy(s => s.Identifier == "electrical" ? 0 : 1)
            .Select(s => s.Identifier.Value).FirstOrDefault() ?? "mechanical";

    private static Character? AtHelm(Submarine sub) => Character.CharacterList.FirstOrDefault(c => !c.IsBot && !c.IsDead && c.IsOurCrew()
        && c.SelectedItem is { } i && i.Submarine == sub && i.GetComponent<Steering>() is not null);

    private static void Helm(Submarine sub, float step)
    {
        if (!AtSea) return;
        if (AtHelm(sub) is not { } who)
        {
            if (Character.CharacterList.Any(c => c.IsBot && !c.IsDead && c.IsOurCrew() && c.SelectedItem is { } i && i.Submarine == sub && i.GetComponent<Steering>() is not null))
                botHelmSeconds += step;
            return;
        }
        HelmSeconds[who.Name] = HelmSeconds.GetValueOrDefault(who.Name) + step;
    }

    /// <summary>Every junction box of our sub without power, away from an outpost: a total blackout.</summary>
    private static void Blackout(Submarine sub, float step, Action<string, Color?> print)
    {
        if (!AtSea) return;
        var boxes = Item.ItemList.Where(i => i.Submarine == sub && !i.Removed).Select(i => i.GetComponent<PowerTransfer>())
            .Where(p => p is not null && p.GetType().Name != "RelayComponent").Select(p => p!).ToList();
        if (boxes.Count == 0 || boxes.Any(p => p.Voltage > 0.1f)) { blackoutCharged = 0; return; }
        BlackoutSeconds += step;
        blackoutCharged += step;
        if (blackoutCharged >= 60)
        {
            blackoutCharged -= 60;
            Esteem.BlackoutMinute();
            print($"табель: полная обесточка — ещё минута ({BlackoutSeconds / 60:0} мин за переход), инженерам штраф {BlackoutPerMinute} мк на стоянке", Color.Orange);
        }
    }

    private static void WatchWalls(Submarine sub)
    {
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == sub && !w.Removed && !watchedWalls.ContainsKey(w)).ToList())
        {
            Structure.OnHealthChangedHandler handler = (attacker, damage) =>
            {
                if (attacker is not null || damage <= 0 || !Wallets || Submarine.MainSub is not { } us || wall.Submarine != us || !AtSea) return;
                // A blow from the rock: no attacker, no enemy near, the sub under way.
                if (us.Velocity.Length() < 1.0f || us.AtDamageDepth) return;   // crush depth is the sea's doing, not the helm's
                if (Character.CharacterList.Any(c => c.IsHostile() && !c.IsDead && Mechanic.DistanceToHull(us, c.WorldPosition) < 3000)) return;
                if (Timing.TotalTime > impactUntil) { impactHelm = AtHelm(us)?.Name; impactDamage = 0; }
                impactUntil = Timing.TotalTime + 2;
                impactDamage += damage;
            };
            watchedWalls[wall] = handler;
            wall.OnHealthChanged += handler;
        }
        foreach (var gone in watchedWalls.Keys.Where(w => w.Removed).ToList())
        {
            try { gone.OnHealthChanged -= watchedWalls[gone]; } catch { /* removed */ }
            watchedWalls.Remove(gone);
        }
    }

    /// <summary>Takes the impact handlers off the walls (round end and unload: a handler left on a wall keeps the plugin in memory).</summary>
    internal static void ClearWalls()
    {
        foreach (var (wall, handler) in watchedWalls)
        {
            try { wall.OnHealthChanged -= handler; }
            catch { /* closing */ }
        }
        watchedWalls.Clear();
    }

    /// <summary>Damage from one impact gathered for 2 s, then charged to whoever was at the helm.</summary>
    private static void CloseImpact(Action<string, Color?> print)
    {
        if (impactDamage <= 0 || Timing.TotalTime <= impactUntil) return;
        var cost = (int)Math.Ceiling(impactDamage * CampaignMode.HullRepairCostPerDamage);
        impactDamage = 0;
        if (Submarine.MainSub is { } hit) { Esteem.Impact(hit); Reactions.Impact(hit); }
        if (impactHelm is not { } helm) { print($"табель: удар о скалы, урон на {cost} мк — у руля бот, штрафа нет", null); return; }
        ImpactFines[helm] = ImpactFines.GetValueOrDefault(helm) + cost + ImpactFee;
        Impacts[helm] = Impacts.GetValueOrDefault(helm) + 1;
        ImpactCostPaid += cost;
        print($"табель: {helm} — удар о скалы, урон на {cost} мк; штраф {cost + ImpactFee} мк на стоянке", Color.Orange);
        if (Character.CharacterList.FirstOrDefault(c => c.Name == helm && !c.Removed) is { } who)
            Ustav.Notice(who, $"Удар о скалы: штраф {cost + ImpactFee} мк (ремонт {cost} + {ImpactFee}) — на стоянке.");
    }

    /// <summary>At the end of a crossing: how many of its missions were taken and done.</summary>
    internal static void OnRoundEnded()
    {
        ClearWalls();
        Esteem.OnRoundEnded();
        if (GameMain.GameSession is not { Campaign: not null } session || Level.Loaded?.Type == LevelData.LevelType.Outpost) return;
        var missions = Ledger.Voyage(session).Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective).ToList();
        MissionsTaken += missions.Count;
        MissionsDone += missions.Count(m => m.Completed);
    }

    /// <summary>The stop: salaries, fines and every player's «табель». Returns console lines.</summary>
    internal static IEnumerable<string> Settle(CampaignMode campaign)
    {
        if (!Wallets) yield break;
        var players = Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.Removed && c.IsOurCrew()).ToList();
        var sheet = players.ToDictionary(p => p, _ => new List<string>());
        var above = Math.Max(0, campaign.Bank.Balance - Reserve);
        int Pay(Character p, double pct, string why)
        {
            var amount = (int)Math.Floor(above * pct);
            if (amount <= 0 || !campaign.Bank.TryDeduct(amount)) { sheet[p].Add($"+0 ({why}: в банке нет денег сверх резерва)"); return 0; }
            p.Wallet.Give(amount);
            sheet[p].Add($"+{amount} ({why}, {pct * 100:0.#}%)");
            return amount;
        }
        void Fine(Character p, int amount, string why)
        {
            if (amount <= 0) return;
            var taken = Math.Min(amount, p.Wallet.Balance);
            if (taken > 0 && p.Wallet.TryDeduct(taken)) campaign.Bank.Give(taken); else taken = 0;
            sheet[p].Add($"−{taken}{(taken < amount ? $" из {amount}" : "")} ({why})");
        }

        // Engineers.
        var engineers = players.Where(p => p.HasJob("engineer")).ToList();
        foreach (var e in engineers)
        {
            var done = Restored.GetValueOrDefault(e.Name);
            Pay(e, BasePct + BonusPct * Math.Min(1, done / FullRepair), $"инженер, починено {done:0}% электрики");
        }
        if (engineers.Count > 0 && BlackoutSeconds >= 60)
        {
            var total = (int)(BlackoutSeconds / 60) * BlackoutPerMinute;
            foreach (var e in engineers) Fine(e, (int)Math.Ceiling(total / (double)engineers.Count), $"обесточка {(int)(BlackoutSeconds / 60)} мин");
        }
        // Devices still broken: electrical — engineers, mechanical — mechanics.
        if (Submarine.MainSub is { } sub)
        {
            var broken = Item.ItemList.Where(i => !i.Removed && OurPart(i.Submarine, sub) && i.Condition <= 0 && i.GetComponent<Repairable>() is not null)
                .GroupBy(i => Kind(i.GetComponent<Repairable>()!)).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (kind, job, word) in new[] { ("electrical", "engineer", "электрика"), ("mechanical", "mechanic", "механика") })
            {
                var payers = players.Where(p => p.HasJob(job)).ToList();
                if (payers.Count == 0 || !broken.TryGetValue(kind, out var n) || n == 0) continue;
                foreach (var p in payers) Fine(p, (int)Math.Ceiling(n * BrokenDevice / (double)payers.Count), $"сломано к стоянке: {word} ×{n}");
            }
        }

        // The helmsman.
        // Paid for his share of the time at the helm, bots included: the whole 3% went to a player who only docked, after a bot had
        // steered all the way (andrejmonn, 28 Dec).
        var steered = HelmSeconds.Values.Sum() + botHelmSeconds;
        foreach (var (name, seconds) in HelmSeconds.Where(h => h.Value >= 60).ToList())
        {
            if (players.FirstOrDefault(p => p.Name == name) is not { } helm) continue;
            var share = steered <= 0 ? 0 : seconds / steered;
            var clean = Impacts.GetValueOrDefault(name) == 0 && !Collective.BreachThisCrossing;
            Pay(helm, (BasePct * 2 + (clean ? BasePct : 0)) * share, $"у руля {share * 100:0}% пути{(clean ? ", переход без ударов" : "")}");
        }
        foreach (var (name, owed) in ImpactFines)
            if (players.FirstOrDefault(p => p.Name == name) is { } p) Fine(p, owed, $"ударов о скалы: {Impacts.GetValueOrDefault(name)}");

        // The captain.
        foreach (var c in players.Where(p => p.HasJob("captain")))
        {
            var share = MissionsTaken == 0 ? 0 : MissionsDone / (double)MissionsTaken;
            Pay(c, BasePct + BonusPct * share, $"капитан, заданий выполнено {MissionsDone} из {MissionsTaken}");
        }

        foreach (var (p, lines) in sheet)
        {
            if (lines.Count == 0) continue;
            Ustav.Notice(p, "Табель: " + string.Join("; ", lines) + ".");
            yield return $"табель {p.Name}: " + string.Join("; ", lines);
        }
        NewCrossing();
    }

    private static void NewCrossing()
    {
        Restored.Clear();
        HelmSeconds.Clear();
        botHelmSeconds = 0;
        ImpactFines.Clear();
        Impacts.Clear();
        BlackoutSeconds = 0;
        blackoutCharged = 0;
        MissionsTaken = MissionsDone = 0;
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"табель за переход (выплата на стоянке; зарплата — % от банка сверх {Reserve} мк):";
        foreach (var (n, v) in Restored) yield return $"  инженер {n}: починено {v:0}% электрики → +{(BasePct + BonusPct * Math.Min(1, v / FullRepair)) * 100:0.#}%";
        foreach (var (n, v) in HelmSeconds) yield return $"  у руля {n}: {v / 60:0.#} мин, ударов {Impacts.GetValueOrDefault(n)}, штраф {ImpactFines.GetValueOrDefault(n)} мк";
        if (BlackoutSeconds > 0) yield return $"  обесточка: {BlackoutSeconds / 60:0.#} мин";
        yield return $"  задания: выполнено {MissionsDone} из {MissionsTaken}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("payroll", new XAttribute("blackout", BlackoutSeconds), new XAttribute("taken", MissionsTaken),
            new XAttribute("done", MissionsDone), new XAttribute("impactpaid", ImpactCostPaid),
            new XAttribute("bothelm", botHelmSeconds), new XAttribute("breach", Collective.BreachThisCrossing));
        foreach (var (n, v) in Restored) e.Add(new XElement("restored", new XAttribute("name", n), new XAttribute("v", v)));
        foreach (var (n, v) in HelmSeconds) e.Add(new XElement("helm", new XAttribute("name", n), new XAttribute("v", v)));
        foreach (var (n, v) in ImpactFines) e.Add(new XElement("impact", new XAttribute("name", n), new XAttribute("v", v), new XAttribute("n", Impacts.GetValueOrDefault(n))));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        NewCrossing();
        ImpactCostPaid = 0;
        if (root?.Element("payroll") is not { } e) return;
        float F(XElement x, string a) => float.TryParse(x.Attribute(a)?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        BlackoutSeconds = F(e, "blackout");
        MissionsTaken = (int)F(e, "taken");
        MissionsDone = (int)F(e, "done");
        ImpactCostPaid = (int)F(e, "impactpaid");
        botHelmSeconds = F(e, "bothelm");
        Collective.BreachThisCrossing = e.Attribute("breach")?.Value == "true";
        foreach (var x in e.Elements("restored")) Restored[x.Attribute("name")?.Value ?? ""] = F(x, "v");
        foreach (var x in e.Elements("helm")) HelmSeconds[x.Attribute("name")?.Value ?? ""] = F(x, "v");
        foreach (var x in e.Elements("impact"))
        {
            var n = x.Attribute("name")?.Value ?? "";
            ImpactFines[n] = (int)F(x, "v");
            Impacts[n] = (int)F(x, "n");
        }
    }
}
