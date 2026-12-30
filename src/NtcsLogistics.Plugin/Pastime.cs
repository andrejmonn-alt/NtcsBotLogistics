using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>Common ground of <see cref="Favours"/>, <see cref="Games"/>, <see cref="Feasts"/> and <see cref="Nicknames"/>.</summary>
internal static class Pastime
{
    internal static readonly Random Dice = new();

    internal static string Line(string[] lines, params object[] args) => string.Format(Talk.Pick(Dice, lines), args);

    internal static void Say(Character c, string text, float delay = 0) =>
        c.Speak(text, delay: delay, identifier: $"ntcslogistics.pastime.{c.ID}.{delay}".ToIdentifier(), minDurationBetweenSimilar: 3);

    internal static bool Campaign => GameMain.GameSession?.Campaign is not null;

    internal static Character? ByKey(string key) => Life.Crew().FirstOrDefault(c => Life.Key(c) == key);

    /// <summary>Players aboard with their hands free: not at a console, not tending anyone.</summary>
    internal static IEnumerable<Character> IdlePlayers(Submarine sub) => Life.Crew().Where(c => !c.IsBot && Life.Able(c) && c.Submarine == sub
        && c.CurrentHull is not null && c.SelectedItem is null && c.SelectedCharacter is null);

    internal static bool FreeAboard(Character b, Submarine sub) => Morale.Free(b) && b.Submarine == sub && b.CurrentHull is not null;

    /// <summary>Walks up to someone and does it there. False: he cannot.</summary>
    internal static bool GoTo(Character bot, Character target, Action onArrive, float maxTime = 90)
    {
        if (bot.AIController is not HumanAIController ai) return false;
        var obj = new GatherObjective(bot, ai.ObjectiveManager, null, target, priority: 20, maxTime: maxTime);
        obj.OnArrive = () => { obj.ReleaseAt(Timing.TotalTime + 8); if (!target.Removed && Life.Able(target)) onArrive(); };
        ai.ObjectiveManager.AddObjective(obj);
        return true;
    }

    /// <summary>In a pocket and of no use for his work or in a fight: not worn, not in hand, not stolen, no weapon, tool, air or medicine.</summary>
    internal static bool Trifle(Character bot, Item i) => Barter.Spare(bot, i) && !Barter.Loot(bot, i) && !i.Illegitimate && i.Condition > 0
        && !i.HasTag("weapon".ToIdentifier()) && !i.HasTag("oxygensource".ToIdentifier()) && !i.HasTag("mobileradio".ToIdentifier())
        && !i.Prefab.Category.HasFlag(MapEntityCategory.Medical) && !i.Prefab.Category.HasFlag(MapEntityCategory.Weapon)
        && (!i.HasTag("tool".ToIdentifier()) || Lent.Contains(i.Prefab.Identifier.Value));

    /// <summary>A sailor's own small things, fit to lend.</summary>
    internal static readonly string[] Lent = ["flashlight", "toolbelt", "harmonica"];

    /// <summary>A smoke or a drink from his own pocket.</summary>
    internal static Item? OwnTreat(Character c, bool smokesOnly = false) => c.Inventory?.FindItem(i => i.Condition > 1 && !Leisure.Taken.Contains(i)
        && (Leisure.Smokes.Contains(i.Prefab.Identifier.Value) || !smokesOnly && Leisure.Drinks.Contains(i.Prefab.Identifier.Value)), recursive: false);

    /// <summary>From hand to hand, by agreement (so nobody takes it for a gift or a robbery).</summary>
    internal static bool Pass(Item item, Character to)
    {
        if (to.Inventory is null || !to.Inventory.TryPutItem(item, to, CharacterInventory.AnySlot)) return false;
        Moods.Given(item, to);
        return true;
    }

    /// <summary>At an outpost. A moment undocked while the game changes the level is not a departure: 20 s of it are.</summary>
    internal static bool AtStop { get; private set; }
    private static float away;

    internal static void Tick(float step)
    {
        if (Outpost.Docked()) { AtStop = true; away = 0; }
        else if ((away += step) >= 20) AtStop = false;
    }

    internal static void Reset()
    {
        away = 0;
        Favours.Reset();
        Games.Reset();
        Feasts.Reset();
    }
}

/// <summary>
/// Nicknames, given for what a man did: monsters killed, rocks hit, sailors saved — bots and players alike. Counted over the campaign; a
/// weightier one takes the place of a lighter. The crew announces it, and from then on bots say it instead of his name about every
/// second time (in talk only: the radio and the list of the crew keep the name).
/// </summary>
[KeepNames]
internal static class Nicknames
{
    private static readonly Dictionary<string, int> counts = new();
    private static readonly Dictionary<string, (string Nick, int Weight, string Why)> given = new();
    private static readonly Queue<string> news = new();

    internal static string? Of(Character c) => given.TryGetValue(Life.Key(c), out var g) ? g.Nick : null;

    internal static void OnKill(Character killer, Character dead)
    {
        var species = dead.SpeciesName.Value.ToLowerInvariant();
        if (species.Contains("baby")) return;
        foreach (var k in NickBook.Kills)
            if (species.Contains(k.Kind) && !(k.Kind == "mine" && species.Contains("mineral"))) { Count(killer, k); return; }
    }

    internal static void OnDeed(Character subject, string kind)
    {
        foreach (var k in NickBook.Deeds)
            if (k.Kind == kind) { Count(subject, k); return; }
    }

    private static void Count(Character c, (string Kind, int Need, int Weight, string[] Nicks) k)
    {
        var key = Life.Key(c);
        var id = $"{key}#{k.Kind}";
        var n = counts[id] = counts.GetValueOrDefault(id) + 1;
        if (n >= k.Need) Give(key, k.Nicks, k.Weight, k.Kind);
    }

    /// <summary>One of these sticks to him, if it is weightier than what he has: not one somebody already goes by, while there is another.</summary>
    private static bool Give(string key, string[] nicks, int weight, string why)
    {
        if (given.TryGetValue(key, out var has) && has.Weight >= weight) return false;
        var free = nicks.Where(n => given.Values.All(g => g.Nick != n)).ToArray();
        var from = free.Length > 0 ? free : nicks;
        given[key] = (from[Pastime.Dice.Next(from.Length)], weight, why);
        news.Enqueue(key);
        return true;
    }

    private static double looked, traitAt;

    /// <summary>
    /// What everyone sees: artificial legs and arms (weightier than most deeds), a lost limb. The nickname goes with the thing it was given for. And now
    /// and then, one a stop, somebody without a nickname gets one for his character or his fear.
    /// </summary>
    private static void Look()
    {
        var now = Timing.TotalTime;
        if (now - looked is >= 0 and < 20) return;
        looked = now;
        foreach (var c in Life.Crew().ToList())
        {
            var key = Life.Key(c);
            var body = Body(c);
            if (given.TryGetValue(key, out var has) && has.Why.StartsWith("body:") && has.Why != body?.Why) given.Remove(key);
            if (body is { } b) Give(key, b.Nicks, 7, b.Why);
        }
        if (!Outpost.Docked()) { traitAt = now + 120; return; }
        if (now < traitAt) return;
        traitAt = now + 100000;
        if (Life.Bots().Where(b => Of(b) is null && Life.Able(b)).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault() is not { } man) return;
        if (NickBook.Fears.Where(f => Morale.Fear(man, f.Fear) >= 2).Select(f => f.Nicks).FirstOrDefault() is { } afraid) { Give(Life.Key(man), afraid, 1, "fear"); return; }
        if (NickBook.Traits.Where(t => Nature.Has(man, t.Key)).OrderBy(_ => Pastime.Dice.Next()).Select(t => t.Value).FirstOrDefault() is { } like) Give(Life.Key(man), like, 1, "trait");
    }

    private static (string[] Nicks, string Why)? Body(Character c)
    {
        if (c.Inventory is not { } inv || c.AnimController is not { } body) return null;
        Item? On(InvSlotType slot) => inv.GetItemInLimbSlot(slot);
        bool Lost(LimbType limb) => body.GetLimb(limb, excludeSevered: false) is { IsSevered: true };
        Item? legR = On(InvSlotType.RightLegProsthetic), legL = On(InvSlotType.LeftLegProsthetic), armR = On(InvSlotType.RightHandProsthetic), armL = On(InvSlotType.LeftHandProsthetic);
        int legs = (legR is null ? 0 : 1) + (legL is null ? 0 : 1), arms = (armR is null ? 0 : 1) + (armL is null ? 0 : 1);
        bool Is(Item? i, string id) => i?.Prefab.Identifier.Value.Equals(id, StringComparison.OrdinalIgnoreCase) == true;
        if (legs + arms >= 3) return (NickBook.AllLimbs, "body:all");
        if (legs == 2) return (NickBook.TwoLegs, "body:legs");
        if (Is(armR, "prostheticbikehornarm") || Is(armL, "prostheticbikehornarm")) return (NickBook.Horn, "body:horn");
        if (Is(armR, "hook") || Is(armL, "hook")) return (NickBook.Hook, "body:hook");
        if (arms == 2) return (NickBook.TwoArms, "body:arms");
        if (legs == 1 && arms == 1) return (NickBook.ArmAndLeg, "body:mixed");
        if (Is(legR, "woodenleg") || Is(legL, "woodenleg")) return (NickBook.WoodenLeg, "body:wood");
        if (legs == 1) return (NickBook.OneLeg, "body:leg");
        if (arms == 1) return (NickBook.OneArm, "body:arm");
        if (Lost(LimbType.RightLeg) || Lost(LimbType.LeftLeg)) return (NickBook.NoLeg, "body:noleg");
        if (Lost(LimbType.RightForearm) || Lost(LimbType.LeftForearm)) return (NickBook.NoArm, "body:noarm");
        return null;
    }

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        Look();
        if (news.Count == 0 || Morale.Busy || !Life.Calm(sub)) return;
        if (Pastime.ByKey(news.Peek()) is not { } man || Of(man) is null) { news.Dequeue(); return; }
        var nick = Of(man)!;
        // By someone near him; the word waits until there is one.
        var herald = Life.Bots().Where(b => b != man && Morale.Free(b) && Life.SameRoom(b, man, 1500)).OrderBy(b => Nature.Has(b, "joker") ? 0 : 1).FirstOrDefault();
        if (herald is null) return;
        news.Dequeue();
        var script = new List<(Character, string)> { (herald, Pastime.Line(TalkPastime.NickGiven, Ranks.Bare(man), nick)) };
        if (man.IsBot) script.Add((man, Pastime.Line(TalkPastime.NickTaken, nick)));
        Morale.Play(script, $"прозвище: {man.Name} — «{nick}»", print);
        if (!man.IsBot) Ustav.Notice(man, $"Экипаж прозвал вас «{nick}».");
    }

    /// <summary>In a bot's talk (not on the radio), the nickname for the name, every second time.</summary>
    internal static string Apply(Character speaker, string message)
    {
        if (given.Count == 0 || !speaker.IsBot || !speaker.IsOurCrew() || Pastime.Dice.Next(2) == 0) return message;
        foreach (var c in Life.Crew())
            if (c != speaker && Of(c) is { } nick && message.Contains(c.Name, StringComparison.Ordinal)) message = message.Replace(c.Name, nick);
        return message;
    }

    internal static IEnumerable<string> Describe()
    {
        if (given.Count == 0) yield break;
        yield return "прозвища:";
        foreach (var (k, g) in given) yield return $"  {k}: «{g.Nick}»";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("nicknames");
        foreach (var (k, n) in counts) e.Add(new XElement("n", new XAttribute("id", k), new XAttribute("count", n)));
        foreach (var (k, g) in given) e.Add(new XElement("g", new XAttribute("key", k), new XAttribute("nick", g.Nick), new XAttribute("weight", g.Weight), new XAttribute("why", g.Why)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        counts.Clear();
        given.Clear();
        news.Clear();
        looked = traitAt = 0;
        if (root?.Element("nicknames") is not { } e) return;
        foreach (var x in e.Elements("n")) counts[(string?)x.Attribute("id") ?? ""] = (int?)x.Attribute("count") ?? 0;
        foreach (var x in e.Elements("g")) given[(string?)x.Attribute("key") ?? ""] = ((string?)x.Attribute("nick") ?? "", (int?)x.Attribute("weight") ?? 1, (string?)x.Attribute("why") ?? "");
    }
}

/// <summary>
/// What bots ask of players, and what they lend them.
/// <list type="bullet">
/// <item>A request, in a quiet time: bring him some small thing lying aboard, or repair a device he worries about. Done within 10
/// minutes (of quiet): he thinks better of the player (+8); forgotten: a little worse (−3).</item>
/// <item>A loan (campaign only): one who likes the player lends him a small thing; at the next outpost he comes to ask for it. Given
/// back — +5; the sub casts off and it is not — −12, and the crew hears of it.</item>
/// </list>
/// The medic asks for nothing: whatever is handed to him he buys for the medical fund.
/// </summary>
[KeepNames]
internal static class Favours
{
    private sealed class Request
    {
        internal string Bot = "", Player = "", Name = "";
        internal string[] Things = [];
        internal Item? Device;
        internal bool Fixed, Stake;
        internal double Until;
    }

    private sealed class Debt
    {
        internal string Bot = "", Player = "", Thing = "", Name = "";
        internal bool Asked;
    }

    private static readonly string[] Wishes = ["beerbottle1", "beerbottle2", "rum", "cigar", "cigarette", "flashlight", "antibleeding1"];
    private static readonly List<Request> requests = new();
    private static readonly List<Debt> debts = new();
    private static float askTimer = 300, lendTimer = 700, dueTimer;
    private static bool docked;

    internal static void Reset()
    {
        requests.Clear();
        askTimer = 240 + Pastime.Dice.Next(240);
        lendTimer = 500 + Pastime.Dice.Next(600);
        dueTimer = 45;
    }

    /// <summary>Every 2 s: who is at the device he asked to repair.</summary>
    internal static void Watch()
    {
        foreach (var r in requests)
            if (r.Device is { Removed: false } d && d.Repairables.Any(x => x.CurrentFixer is { IsBot: false } f && Life.Key(f) == r.Player)) r.Fixed = true;
    }

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        var calm = Life.Calm(sub);
        Requests(step, calm, print);
        var now = Pastime.AtStop;
        if (docked && !now) CastOff(print);
        if (now && !docked) dueTimer = 45;
        docked = now;
        if (now && (dueTimer -= step) <= 0 && !Morale.Busy) { dueTimer = 20; Ask(sub); }
        if (!calm || Morale.Busy) return;
        if ((askTimer -= step) <= 0) askTimer = TryRequest(sub, print) ? 480 + Pastime.Dice.Next(420) : 45;
        if (Pastime.Campaign && !now && (lendTimer -= step) <= 0) lendTimer = TryLend(sub, print) ? 1200 + Pastime.Dice.Next(900) : 60;
    }

    // ---------------------------------------------------------------- requests

    private static bool TryRequest(Submarine sub, Action<string, Color?> print)
    {
        var player = Pastime.IdlePlayers(sub).Where(p => requests.All(r => r.Player != Life.Key(p))).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        if (player is null) return false;
        var bot = Life.Bots().Where(b => Pastime.FreeAboard(b, sub) && !b.HasJob("medicaldoctor") && !b.HasJob("captain") && Esteem.Of(b.Name, player.Name) > -20)
            .OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        if (bot is null) return false;
        var request = new Request { Bot = Life.Key(bot), Player = Life.Key(player) };
        var broken = SubCache.GetRepairables(sub).Where(r => !r.Item.Removed && r.Rep.IsBelowRepairThreshold && r.Rep.CurrentFixer is null)
            .Select(r => r.Item).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        string text;
        if (broken is not null && Pastime.Dice.Next(2) == 0)
        {
            request.Device = broken;
            request.Name = broken.Name;
            text = Pastime.Line(TalkPastime.AskFix, player.Name, broken.Name);
        }
        else
        {
            var guard = bot.HasJob("securityofficer");
            var thing = Item.ItemList.Where(i => Wishes.Contains(i.Prefab.Identifier.Value) && !(guard && Leisure.Drinks.Contains(i.Prefab.Identifier.Value))
                    && i.ConditionPercentage > 90 && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character && !i.Illegitimate && !Leisure.Taken.Contains(i)
                    && bot.Inventory?.FindItemByIdentifier(i.Prefab.Identifier, recursive: true) is null)
                .OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
            if (thing is null) return false;
            request.Things = [thing.Prefab.Identifier.Value];
            request.Name = thing.Prefab.Name.Value;
            text = Pastime.Line(TalkPastime.AskThing, player.Name, request.Name);
        }
        return Pastime.GoTo(bot, player, () =>
        {
            Pastime.Say(bot, text);
            request.Until = Timing.TotalTime + 600;
            requests.Add(request);
            Ustav.Notice(player, request.Device is not null ? $"{Ranks.Bare(bot)} просит починить: «{request.Name}»." : $"{Ranks.Bare(bot)} просит принести: «{request.Name}». Положите ему в инвентарь.");
            print($"просьба: {bot.Name} → {player.Name}: «{request.Name}»", null);
        });
    }

    /// <summary>A lost game: the player owes a smoke.</summary>
    internal static void Stake(Character bot, Character player)
    {
        if (bot.HasJob("medicaldoctor")) return;
        requests.Add(new Request { Bot = Life.Key(bot), Player = Life.Key(player), Things = Leisure.Smokes, Name = "сигарета", Stake = true, Until = Timing.TotalTime + 900 });
        Ustav.Notice(player, $"Вы проиграли {Ranks.Bare(bot)} сигарету или сигару. Положите ему в инвентарь.");
    }

    private static void Requests(float step, bool calm, Action<string, Color?> print)
    {
        for (var i = requests.Count - 1; i >= 0; i--)
        {
            var r = requests[i];
            if (Pastime.ByKey(r.Bot) is not { } bot || Pastime.ByKey(r.Player) is not { } player) { requests.RemoveAt(i); continue; }
            // Trouble aboard: his small matter waits.
            if (!calm || !Life.Able(player)) r.Until += step;
            if (r.Device is { } d)
            {
                if (d.Removed) { requests.RemoveAt(i); continue; }
                if (!d.Repairables.Any(x => x.IsBelowRepairThreshold) && d.ConditionPercentage > 80 && !d.Repairables.Any(x => x.CurrentFixer is not null))
                {
                    requests.RemoveAt(i);
                    if (r.Fixed) Thank(bot, player, r, print);
                    else Pastime.Say(bot, Pastime.Line(TalkPastime.FixedByOthers, player.Name, r.Name));
                    continue;
                }
            }
            if (Timing.TotalTime < r.Until) continue;
            requests.RemoveAt(i);
            Esteem.Adjust(bot.Name, player.Name, r.Stake ? -6 : -3);
            Pastime.Say(bot, Pastime.Line(r.Stake ? TalkPastime.StakeUnpaid : TalkPastime.Forgotten, player.Name, r.Name));
            print($"просьба: {player.Name} забыл о просьбе {bot.Name} («{r.Name}»)", Color.Orange);
        }
    }

    private static void Thank(Character bot, Character player, Request r, Action<string, Color?>? print)
    {
        Esteem.Adjust(bot.Name, player.Name, r.Stake ? 4 : 8);
        Moods.AddStress(bot, -5);
        Pastime.Say(bot, Pastime.Line(r.Stake ? TalkPastime.StakePaid : TalkPastime.Thanks, player.Name, r.Name), 1.5f);
        print?.Invoke($"просьба: {player.Name} выполнил просьбу {bot.Name} («{r.Name}»)", Color.LightGreen);
    }

    /// <summary>A player put something into this bot's inventory: was it what he asked for, or what he had lent? (Then it is no barter.)</summary>
    internal static bool Received(Character giver, Character bot, Item item)
    {
        string g = Life.Key(giver), b = Life.Key(bot), id = item.Prefab.Identifier.Value;
        if (debts.FirstOrDefault(d => d.Bot == b && d.Player == g && d.Thing == id) is { } debt)
        {
            debts.Remove(debt);
            Esteem.Adjust(bot.Name, giver.Name, 5);
            Pastime.Say(bot, Pastime.Line(TalkPastime.DebtBack, giver.Name, debt.Name), 1);
            return true;
        }
        if (requests.FirstOrDefault(r => r.Bot == b && r.Player == g && r.Things.Contains(id)) is { } request)
        {
            requests.Remove(request);
            Thank(bot, giver, request, null);
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- loans

    private static bool TryLend(Submarine sub, Action<string, Color?> print)
    {
        var player = Pastime.IdlePlayers(sub).Where(p => debts.All(d => d.Player != Life.Key(p))).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        if (player?.Inventory is null) return false;
        var bot = Life.Bots().Where(b => Pastime.FreeAboard(b, sub) && !b.HasJob("medicaldoctor") && !b.HasJob("captain") && Esteem.Of(b.Name, player.Name) >= 15)
            .OrderByDescending(b => Esteem.Of(b.Name, player.Name) + Pastime.Dice.Next(30)).FirstOrDefault();
        if (bot is null) return false;
        // Something the player does not have already (his own would pass for it).
        var ids = Pastime.Lent.Where(id => player.Inventory.FindItemByIdentifier(id.ToIdentifier(), recursive: true) is null && ItemPrefab.Prefabs.ContainsKey(id.ToIdentifier())).ToList();
        if (ids.Count == 0) return false;
        var own = bot.Inventory?.FindItem(i => ids.Contains(i.Prefab.Identifier.Value) && Pastime.Trifle(bot, i), recursive: false);
        var prefab = own?.Prefab ?? ItemPrefab.Prefabs[ids[Pastime.Dice.Next(ids.Count)].ToIdentifier()];
        return Pastime.GoTo(bot, player, () =>
        {
            if (own is not null) { if (own.Removed || !Pastime.Pass(own, player)) return; }
            else
            {
                // Out of his sea chest.
                if (player.Inventory.IsFull(takeStacksIntoAccount: true)) return;
                Entity.Spawner?.AddItemToSpawnQueue(prefab, player.Inventory);
            }
            debts.Add(new Debt { Bot = Life.Key(bot), Player = Life.Key(player), Thing = prefab.Identifier.Value, Name = prefab.Name.Value });
            Pastime.Say(bot, Pastime.Line(TalkPastime.Lend, player.Name, prefab.Name.Value));
            Ustav.Notice(player, $"{Ranks.Bare(bot)} одолжил вам «{prefab.Name.Value}» до следующей стоянки.");
            print($"долг: {bot.Name} одолжил {player.Name} «{prefab.Name.Value}»", null);
        });
    }

    /// <summary>At the outpost: he comes for his thing.</summary>
    private static void Ask(Submarine sub)
    {
        foreach (var d in debts.Where(d => !d.Asked))
        {
            if (Pastime.ByKey(d.Bot) is not { } bot || Pastime.ByKey(d.Player) is not { } player || !Morale.Free(bot) || !Life.Able(player)) continue;
            Pastime.GoTo(bot, player, () =>
            {
                if (!debts.Contains(d)) return;
                d.Asked = true;
                Pastime.Say(bot, Pastime.Line(TalkPastime.DebtDue, player.Name, d.Name));
                Ustav.Notice(player, $"{Ranks.Bare(bot)} просит вернуть «{d.Name}» до отхода. Положите ему в инвентарь.");
            }, 150);
            return;
        }
    }

    /// <summary>Cast off: whoever was asked and did not give it back is in his bad books. Not asked (no occasion): it waits for the next stop.</summary>
    private static void CastOff(Action<string, Color?> print)
    {
        foreach (var d in debts.Where(d => d.Asked).ToList())
        {
            if (Pastime.ByKey(d.Player) is not { } player) continue;   // not in the game now: later
            debts.Remove(d);
            if (Pastime.ByKey(d.Bot) is not { } bot) continue;
            Esteem.Adjust(bot.Name, player.Name, -12);
            Esteem.Deed(player, -2, "debt", $"взял в долг «{d.Name}» и не вернул", bot.WorldPosition);
            Pastime.Say(bot, Pastime.Line(TalkPastime.DebtLost, player.Name, d.Name), 3);
            print($"долг: {player.Name} не вернул {bot.Name} «{d.Name}»", Color.Orange);
        }
    }

    internal static IEnumerable<string> Describe()
    {
        foreach (var r in requests) yield return $"просьба: {r.Bot} → {r.Player}: «{r.Name}», ещё {Math.Max(0, r.Until - Timing.TotalTime) / 60:0} мин";
        foreach (var d in debts) yield return $"долг: {d.Player} должен {d.Bot} «{d.Name}»{(d.Asked ? " — просил вернуть" : "")}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("debts");
        foreach (var d in debts)
            e.Add(new XElement("d", new XAttribute("bot", d.Bot), new XAttribute("player", d.Player), new XAttribute("thing", d.Thing), new XAttribute("name", d.Name), new XAttribute("asked", d.Asked)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        debts.Clear();
        docked = false;
        if (root?.Element("debts") is not { } e) return;
        foreach (var x in e.Elements("d"))
            debts.Add(new Debt
            {
                Bot = (string?)x.Attribute("bot") ?? "", Player = (string?)x.Attribute("player") ?? "", Thing = (string?)x.Attribute("thing") ?? "",
                Name = (string?)x.Attribute("name") ?? "", Asked = (bool?)x.Attribute("asked") ?? false,
            });
    }
}

/// <summary>
/// Dominoes and wagers.
/// <list type="bullet">
/// <item>Dominoes: in a quiet time at sea two to four bots with nothing to do sit down together and play for a smoke. A player who
/// takes a seat in that room is dealt in: he wins one from a bot, or owes one.</item>
/// <item>A wager: one says the sub will make the crossing without a breach (or without a monster at the hull), the other that it will
/// not. Settled at the next stop (in the mission mode after 15 minutes): the loser comes and pays with a smoke or a drink.</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Games
{
    private static float dominoTimer = 500, betTimer = 200;
    private static (Hull Place, List<Character> Bots, double End)? table;
    /// <summary>Called to the table and not sat down yet (at most until then).</summary>
    private static double gathering;

    private sealed class Bet
    {
        internal string Yes = "", No = "", YesName = "", NoName = "", Kind = "";
        internal bool Broken, Due;
        internal double Since;
    }

    private static Bet? bet;
    private static bool docked;

    internal static void Reset()
    {
        table = null;
        gathering = 0;
        dominoTimer = 360 + Pastime.Dice.Next(400);
        betTimer = 90 + Pastime.Dice.Next(240);
        // A new clock with every round: the wager's time counts anew.
        if (bet is not null) bet.Since = Timing.TotalTime;
    }

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        WatchBet(sub, print);
        if (table is { } t && Timing.TotalTime >= t.End) { table = null; Score(t.Place, t.Bots, sub, print); }
        if (Pastime.AtStop || !Life.Calm(sub) || Morale.Busy) return;
        if (bet is null && (betTimer -= step) <= 0) betTimer = TryBet(sub, print) ? 900 : 40;
        if (table is null && Timing.TotalTime > gathering && (dominoTimer -= step) <= 0) dominoTimer = TryDomino(sub, print) ? 1100 + Pastime.Dice.Next(700) : 60;
    }

    // ---------------------------------------------------------------- dominoes

    private static bool TryDomino(Submarine sub, Action<string, Color?> print)
    {
        var free = Life.Bots().Where(b => Pastime.FreeAboard(b, sub) && !b.HasJob("captain")).OrderBy(_ => Pastime.Dice.Next()).ToList();
        if (free.Count < 2) return false;
        var players = free.Take(1).ToList();
        foreach (var b in free.Skip(1)) if (players.Count < 4 && players.All(p => !Bonds.Enemies(p, b))) players.Add(b);
        if (players.Count < 2) return false;
        // Always someone left with nothing better to do on watch.
        if (players.Count > 2 && players.Count == free.Count) players.RemoveAt(players.Count - 1);
        var seats = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.CurrentHull is { WaterPercentage: < 20 } && Collective.IsMeetingSeat(i)
            && !Character.CharacterList.Any(c => c.IsAnySelectedItem(i))).GroupBy(i => i.CurrentHull!).Where(g => g.Count() >= players.Count).ToList();
        var medbay = Logistics.FindMedbay(players[0]);
        var place = seats.Where(g => g.Key != medbay).OrderBy(g => Vector2.DistanceSquared(g.Key.WorldPosition, players[0].WorldPosition)).FirstOrDefault()?.Key
            ?? Collective.MeetingHall(sub);
        if (place is null) return false;
        gathering = Timing.TotalTime + 150;
        Pastime.Say(players[0], Pastime.Line(TalkPastime.DominoCall));
        Collective.Call(place, players, "домино", here => { gathering = 0; Play(place, here, print); }, sit: true);
        return true;
    }

    private static void Play(Hull place, List<Character> here, Action<string, Color?> print)
    {
        if (here.Count < 2 || Morale.Busy) return;
        var script = new List<(Character, string)>();
        if (Life.Crew().FirstOrDefault(c => !c.IsBot && Life.Able(c) && c.CurrentHull == place) is { } guest) script.Add((here[0], Pastime.Line(TalkPastime.DominoInvite, guest.Name)));
        for (var i = 0; i < 8; i++) script.Add((here[i % here.Count], Pastime.Line(i == 0 ? TalkPastime.DominoStart : TalkPastime.DominoMove)));
        var length = Morale.Play(script, "домино", print);
        Collective.Hold(length + 20);
        table = (place, here, Timing.TotalTime + length + 3);
    }

    private static void Score(Hull place, List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        var at = bots.Where(b => Life.Able(b) && b.CurrentHull == place).ToList();
        if (!Life.Calm(sub) || at.Count < 2)
        {
            if (at.Count > 0) Pastime.Say(at[0], Pastime.Line(TalkPastime.DominoBroken));
            return;
        }
        var all = at.Concat(Life.Crew().Where(c => !c.IsBot && Life.Able(c) && c.CurrentHull == place && Seats.Sitting(c))).OrderBy(_ => Pastime.Dice.Next()).ToList();
        var winner = all[0];
        // Two players at the table do not settle between themselves: the loser or the winner is a bot.
        var loser = all.Skip(1).First(c => c.IsBot || winner.IsBot);
        foreach (var b in at) Moods.AddStress(b, -6);
        if (winner.IsBot) Pastime.Say(winner, Pastime.Line(TalkPastime.DominoWon, loser.Name));
        else Pastime.Say(loser, Pastime.Line(TalkPastime.DominoPlayerWon, winner.Name));
        if (loser.IsBot)
        {
            var paid = Pay(loser, winner);
            var sore = Nature.Has(loser, "grumbler") || Esteem.Of(loser.Name, winner.Name) < -10;
            Pastime.Say(loser, Pastime.Line(sore ? TalkPastime.DominoSore : paid ? TalkPastime.DominoPay : TalkPastime.NothingToPay, winner.Name), 4);
            Esteem.Adjust(loser.Name, winner.Name, sore ? -4 : 1);
        }
        else Favours.Stake(winner, loser);
        print($"домино: выиграл {winner.Name}, проиграл {loser.Name}", null);
    }

    private static bool Pay(Character from, Character to) => Pastime.OwnTreat(from) is { } treat && Pastime.Pass(treat, to);

    // ---------------------------------------------------------------- wagers

    private static bool Breached(Submarine sub) => SubCache.GetOuterGaps(sub).Any(g => Leaks.Real(g, sub));
    private static bool Besieged(Submarine sub) => SubCache.GetHostiles().Any(c => !c.IsDead && c.Submarine is null && Mechanic.DistanceToHull(sub, c.WorldPosition) < 800);

    private static bool TryBet(Submarine sub, Action<string, Color?> print)
    {
        if (Breached(sub) || Besieged(sub)) return false;
        foreach (var a in Life.Bots().Where(b => Pastime.FreeAboard(b, sub)).OrderBy(_ => Pastime.Dice.Next()))
        {
            var b = Life.Bots().FirstOrDefault(o => o != a && Pastime.FreeAboard(o, sub) && Life.SameRoom(a, o) && !Bonds.Enemies(a, o));
            if (b is null) continue;
            var kind = Pastime.Dice.Next(2) == 0 ? "breach" : "monster";
            bet = new Bet { Yes = Life.Key(a), No = Life.Key(b), YesName = Ranks.Bare(a), NoName = Ranks.Bare(b), Kind = kind, Since = Timing.TotalTime };
            Morale.Play([(a, Pastime.Line(kind == "breach" ? TalkPastime.BetBreach : TalkPastime.BetMonster, b.Name)), (b, Pastime.Line(TalkPastime.BetTaken, a.Name))], $"спор ({kind})", print);
            return true;
        }
        return false;
    }

    private static void WatchBet(Submarine sub, Action<string, Color?> print)
    {
        var now = Pastime.AtStop;
        var arrived = now && !docked;
        docked = now;
        if (bet is not { } b) return;
        if (!now && !b.Broken && !b.Due && (b.Kind == "breach" ? Breached(sub) : Besieged(sub))) b.Broken = true;
        if (arrived || !Pastime.Campaign && Timing.TotalTime - b.Since > 900) b.Due = true;
        if (!b.Due || Morale.Busy || !Life.Calm(sub)) return;
        var (yes, no) = (Pastime.ByKey(b.Yes), Pastime.ByKey(b.No));
        if (yes is null || no is null)
        {
            bet = null;
            if ((yes ?? no) is { } left && Life.Able(left)) Pastime.Say(left, Pastime.Line(TalkPastime.BetWidowed, yes is null ? b.YesName : b.NoName));
            return;
        }
        var (winner, loser) = b.Broken ? (no, yes) : (yes, no);
        if (!Morale.Free(loser) || !Life.Able(winner)) return;
        bet = null;
        betTimer = 300;
        Pastime.GoTo(loser, winner, () =>
        {
            var paid = Pay(loser, winner);
            Morale.Play([(loser, Pastime.Line(paid ? TalkPastime.BetPay : TalkPastime.NothingToPay, winner.Name)), (winner, Pastime.Line(TalkPastime.BetWon, loser.Name))],
                $"спор решён: выиграл {winner.Name}", print);
            Esteem.Adjust(loser.Name, winner.Name, 1);
            Esteem.Adjust(winner.Name, loser.Name, paid ? 3 : -2);
        }, 150);
    }

    internal static IEnumerable<string> Describe()
    {
        if (bet is { } b) yield return $"спор: {b.YesName} — «дойдём {(b.Kind == "breach" ? "без пробоин" : "без тварей у борта")}», {b.NoName} против{(b.Broken ? "; уже ясно, что нет" : "")}";
    }
}

/// <summary>
/// Birthdays and pranks.
/// <list type="bullet">
/// <item>A birthday every 6–14 stops of a bot's (campaign only): the crew gathers, congratulates him, his best friend gives him a smoke
/// or a drink, all cheer up. Anything a player hands him until the sub casts off is a present (+10).</item>
/// <item>A prank: a joker takes a trifle out of another's pocket and gives it back a minute later, or tells him the captain wants him.
/// The victim laughs, or (a grumbler, or one who dislikes him) quarrels. Trouble aboard: the thing goes back at once.</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Feasts
{
    private static readonly Dictionary<string, int> stopsLeft = new();
    private static string? today;
    private static bool docked, celebrated;
    private static float feastTimer = 60, prankTimer = 900;
    private static (Character Joker, Character Victim, Item? Thing, int Stage, double At)? prank;

    internal static void Reset()
    {
        prank = null;
        feastTimer = 60;
        prankTimer = 500 + Pastime.Dice.Next(600);
    }

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        var now = Pastime.AtStop;
        if (Pastime.Campaign && now && !docked) Arrived();
        if (!now && docked && celebrated) today = null;
        docked = now;
        Prank(sub, print);
        if (!Life.Calm(sub) || Morale.Busy) return;
        if (today is not null && !celebrated && (feastTimer -= step) <= 0) { feastTimer = 60; Celebrate(print); }
        if (prank is null && !now && (prankTimer -= step) <= 0) prankTimer = StartPrank(sub, print) ? 1200 + Pastime.Dice.Next(900) : 60;
    }

    // ---------------------------------------------------------------- birthdays

    private static void Arrived()
    {
        if (today is not null && !celebrated) return;   // put off (a fight, no time): still to come
        today = null;
        foreach (var b in Life.Bots())
        {
            var key = Life.Key(b);
            var left = stopsLeft[key] = stopsLeft.GetValueOrDefault(key, 3 + Pastime.Dice.Next(12)) - 1;
            if (left > 0 || today is not null) continue;   // two on one day: the other at the next stop
            today = key;
            celebrated = false;
            feastTimer = 60;
            stopsLeft[key] = 6 + Pastime.Dice.Next(9);
        }
    }

    private static void Celebrate(Action<string, Color?> print)
    {
        if (Pastime.ByKey(today!) is not { } man) { today = null; return; }
        if (!Morale.Free(man)) return;
        var guests = Life.Bots().Where(b => b != man && Morale.Free(b) && b.Submarine == man.Submarine && Esteem.Of(b.Name, man.Name) > -20)
            .OrderByDescending(b => Esteem.Of(b.Name, man.Name)).Take(5).ToList();
        if (guests.Count == 0 || man.Submarine is not { } where) return;
        var place = where == Submarine.MainSub ? Collective.MeetingHall(where) : man.CurrentHull;
        if (place is null) return;
        celebrated = true;
        Collective.Call(place, guests.Prepend(man), $"день рождения {man.Name}", here =>
        {
            var there = here.Where(h => h != man).ToList();
            if (!here.Contains(man) || there.Count == 0) { celebrated = false; return; }
            var friend = there.OrderByDescending(b => Esteem.Of(b.Name, man.Name)).First();
            var present = Pastime.OwnTreat(friend);
            var given = present is not null && Pastime.Pass(present, man);
            var script = new List<(Character, string)> { (friend, Pastime.Line(TalkPastime.Birthday, man.Name)) };
            foreach (var g in there.Where(g => g != friend).Take(2)) script.Add((g, Pastime.Line(TalkPastime.BirthdayWish, man.Name)));
            if (given) script.Add((friend, Pastime.Line(TalkPastime.BirthdayGift, man.Name, present!.Name)));
            script.Add((man, Pastime.Line(TalkPastime.BirthdayReply)));
            script.Add((friend, Pastime.Line(TalkPastime.BirthdayToast, man.Name)));
            Collective.Hold(Morale.Play(script, $"день рождения: {man.Name}", print));
            foreach (var h in here) Moods.AddStress(h, h == man ? -25 : -10);
            foreach (var g in there) { Esteem.Adjust(man.Name, g.Name, 3); Esteem.Adjust(g.Name, man.Name, 2); }
            // (The medic buys whatever is handed to him: no presents to him.)
            if (!man.HasJob("medicaldoctor"))
                foreach (var p in Life.Crew().Where(c => !c.IsBot)) Ustav.Notice(p, $"У {Ranks.Bare(man)} сегодня день рождения: подарок можно положить ему в инвентарь.");
        });
    }

    /// <summary>A player's present to the one whose day it is.</summary>
    internal static bool Present(Character giver, Character bot, Item item)
    {
        if (today is null || !celebrated || Life.Key(bot) != today) return false;
        Esteem.Adjust(bot.Name, giver.Name, 10);
        Pastime.Say(bot, Pastime.Line(TalkPastime.PresentThanks, giver.Name, item.Name), 1);
        return true;
    }

    // ---------------------------------------------------------------- pranks

    private static bool StartPrank(Submarine sub, Action<string, Color?> print)
    {
        var joker = Life.Bots().Where(b => Pastime.FreeAboard(b, sub) && Nature.Has(b, "joker")).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        if (joker is null) return false;
        var victim = Life.Bots().Where(b => b != joker && Pastime.FreeAboard(b, sub) && !b.HasJob("captain") && !Bonds.Enemies(joker, b))
            .OrderBy(b => Nature.Has(b, "grumbler") ? 0 : 1).ThenBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        if (victim is null) return false;
        var thing = victim.Inventory?.AllItems.Where(i => Pastime.Trifle(victim, i)).OrderBy(_ => Pastime.Dice.Next()).FirstOrDefault();
        return Pastime.GoTo(joker, victim, () =>
        {
            if (!Morale.Free(victim)) return;
            if (thing is { Removed: false } && thing.ParentInventory == victim.Inventory && Pastime.Pass(thing, joker))
            {
                prank = (joker, victim, thing, 1, Timing.TotalTime + 25);
                print($"розыгрыш: {joker.Name} стащил у {victim.Name} «{thing.Name}»", null);
                return;
            }
            // Nothing in his pockets: «the captain wants you».
            var boss = Captain.Bot() is { } cap && Life.Able(cap) && cap.Submarine == sub ? cap
                : Life.Bots().FirstOrDefault(b => b != joker && b != victim && Pastime.FreeAboard(b, sub) && !Life.SameRoom(b, victim));
            if (boss is null) return;
            Pastime.Say(joker, Pastime.Line(TalkPastime.PrankCalled, victim.Name, boss.Name));
            Pastime.GoTo(victim, boss, () =>
            {
                Pastime.Say(victim, Pastime.Line(TalkPastime.PrankCame, boss.Name));
                Pastime.Say(boss, Pastime.Line(TalkPastime.PrankNoCall, victim.Name), 3);
                prank = (joker, victim, null, 2, Timing.TotalTime + 12);
            }, 120);
        });
    }

    private static void Prank(Submarine sub, Action<string, Color?> print)
    {
        if (prank is not { } p) return;
        if (!Life.Able(p.Joker) || !Life.Able(p.Victim) || !Life.Calm(sub))
        {
            Return(p.Joker, p.Victim, p.Thing);
            prank = null;
            return;
        }
        if (Timing.TotalTime < p.At) return;
        switch (p.Stage)
        {
            case 1:
                Pastime.Say(p.Victim, Pastime.Line(TalkPastime.PrankWhere, p.Thing?.Name ?? ""));
                prank = p with { Stage = 2, At = Timing.TotalTime + 25 };
                break;
            case 3:
                prank = null;
                Return(p.Joker, p.Victim, p.Thing);
                break;
            default:
                prank = null;
                // The one who was sent for goes back to have it out; the one with the thing brings it.
                var (goes, stays) = p.Thing is not null ? (p.Joker, p.Victim) : (p.Victim, p.Joker);
                if (!Pastime.GoTo(goes, stays, () => End(p.Joker, p.Victim, p.Thing, print), 60)) Return(p.Joker, p.Victim, p.Thing);
                else if (p.Thing is not null) prank = p with { Stage = 3, At = Timing.TotalTime + 70 };   // did not get there: given back all the same
                break;
        }
    }

    private static void Return(Character joker, Character victim, Item? thing)
    {
        if (thing is not { Removed: false } || thing.ParentInventory != joker.Inventory) return;
        if (!Pastime.Pass(thing, victim)) thing.Drop(joker);
    }

    private static void End(Character joker, Character victim, Item? thing, Action<string, Color?> print)
    {
        prank = null;
        Return(joker, victim, thing);
        var sour = Nature.Has(victim, "grumbler") && Pastime.Dice.Next(10) < 6 || Esteem.Of(victim.Name, joker.Name) < 0 && Pastime.Dice.Next(2) == 0;
        var script = new List<(Character, string)>();
        if (thing is not null) script.Add((joker, Pastime.Line(TalkPastime.PrankGive, victim.Name, thing.Name)));
        script.Add((victim, Pastime.Line(sour ? TalkPastime.PrankSour : TalkPastime.PrankLaugh, joker.Name)));
        script.Add((joker, Pastime.Line(sour ? TalkPastime.PrankSorry : TalkPastime.PrankFriends, victim.Name)));
        Morale.Play(script, $"розыгрыш: {joker.Name} над {victim.Name} — {(sour ? "ссора" : "посмеялись")}", print);
        Esteem.Adjust(victim.Name, joker.Name, sour ? -6 : 3);
        if (!sour) Moods.AddStress(victim, -6);
        Moods.AddStress(joker, -4);
    }

    internal static IEnumerable<string> Describe()
    {
        if (today is not null) yield return $"день рождения: {today}{(celebrated ? " — отпраздновали" : "")}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("birthdays", new XAttribute("today", today ?? ""), new XAttribute("done", celebrated));
        foreach (var (k, n) in stopsLeft) e.Add(new XElement("b", new XAttribute("key", k), new XAttribute("left", n)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        stopsLeft.Clear();
        today = null;
        celebrated = false;
        if (root?.Element("birthdays") is not { } e) return;
        today = (string?)e.Attribute("today") is { Length: > 0 } t ? t : null;
        celebrated = (bool?)e.Attribute("done") ?? false;
        foreach (var x in e.Elements("b")) stopsLeft[(string?)x.Attribute("key") ?? ""] = (int?)x.Attribute("left") ?? 8;
    }
}
