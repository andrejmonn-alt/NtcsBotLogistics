using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Barter. A player puts something into a crew bot's inventory (not the medic's — he buys for the medical fund; not a drink or a
/// smoke — that is a gift): a couple of seconds later the bot answers with something of his own of about the same price.
/// <list type="bullet">
/// <item>What he gives depends on what he thinks of the player and on the captain: a friend gives as much or a little more (now and
/// then much more), a stranger a little less, a man he dislikes clearly less; under a respected captain the crew deals more honestly.</item>
/// <item>He thinks poorly of the player (−10 or worse): he gives the thing back.</item>
/// <item>He thinks badly of him (−20 or worse) while the captain is well thought of (+20): he may report the attempt — the player is
/// arrested for 3 minutes (by an officer of the guard, or cuffed on the spot), and the bot keeps the goods.</item>
/// <item>He is outraged (−40 or worse): he may hit the player once with whatever tool he has, and throws the thing back.</item>
/// </list>
/// No money in it: thing for thing.
/// </summary>
internal static class Barter
{
    private sealed class Offer
    {
        public Character Giver = null!, Bot = null!;
        public readonly List<Item> Items = new();
        public double At;
    }

    private sealed class Detention
    {
        public Character Player = null!;
        public double Asked, Until = double.MaxValue;
    }

    private static readonly Random random = new();
    private static readonly List<Offer> pending = new();
    private static readonly List<Detention> detained = new();
    private static readonly Dictionary<(ushort, ushort), double> smacks = new();
    private static Action<string, Color?> log = (_, _) => { };

    /// <summary>The bot hit this player over a barter a moment ago: no "attack" on the books for it.</summary>
    internal static bool Smacked(Character attacker, Character victim) =>
        smacks.TryGetValue((attacker.ID, victim.ID), out var at) && Timing.TotalTime - at < 6;

    /// <summary>A player handed this bot an item (from the ledger's hand-over watch).</summary>
    internal static void Hand(Character giver, Character bot, Item item)
    {
        // A revolver round to an officer is no barter: the order to clear the site nearby (Sweep).
        if (item.Prefab.Identifier == Storm.Signal && bot.HasJob("securityofficer") && bot.IsOurCrew() && giver.IsOurCrew()) { Sweep.OnHandover(giver, bot); return; }
        if (!bot.IsOurCrew() || !giver.IsOurCrew()) return;
        // What he asked for, what he had lent, a birthday present: no barter either.
        if (Favours.Received(giver, bot, item) || Feasts.Present(giver, bot, item) || Moods.Treat(item)) return;
        var offer = pending.FirstOrDefault(p => p.Giver == giver && p.Bot == bot);
        if (offer is null) pending.Add(offer = new Offer { Giver = giver, Bot = bot });
        if (!offer.Items.Contains(item)) offer.Items.Add(item);
        offer.At = Timing.TotalTime;   // a few things in a row make one offer
    }

    internal static void Update(Action<string, Color?> print)
    {
        log = print;
        var now = Timing.TotalTime;
        // Tester's fix: detentions are checked twice a second, and only while someone is detained; no list copies every frame.
        if (detained.Count > 0 && now >= nextDetentionCheck)
        {
            nextDetentionCheck = now + 0.5;
            Detentions();
        }
        if (proposals.Count > 0)
        {
            List<(ushort, ushort)>? due = null;
            foreach (var (key, p) in proposals)
                if (now >= p.Until) (due ??= new List<(ushort, ushort)>()).Add(key);
            if (due != null)
                for (int i = 0; i < due.Count; i++)
                {
                    var key = due[i];
                    var p = proposals[key];
                    proposals.Remove(key);
                    if (!p.Bot.IsDead) Say(p.Bot, P(NoDeal, p.Player.Name));
                }
        }
        if (pending.Count <= 0) return;
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var offer = pending[i];
            if (now - offer.At <= 2.0) continue;
            pending.RemoveAt(i);
            try { Resolve(offer); }
            catch (Exception ex) { log($"мена: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red); }
        }
    }

    private static double nextDetentionCheck;

    private static int Price(Item i)
    {
        var own = (i.Prefab.DefaultPrice?.Price ?? 0) * Math.Clamp(i.ConditionPercentage / 100f, 0.3f, 1f);
        return (int)own + (i.OwnInventory?.AllItems.Sum(Price) ?? 0);
    }

    /// <summary>What a bot can part with: not his ID card, not what he wears, not what is in his hands.</summary>
    internal static bool Spare(Character bot, Item i)
    {
        if (i.HasTag("identitycard".ToIdentifier()) || bot.HasEquippedItem(i) || bot.HeldItems.Contains(i)) return false;
        var slot = bot.Inventory.FindIndex(i) is var at and >= 0 && at < bot.Inventory.SlotTypes.Length ? bot.Inventory.SlotTypes[at] : InvSlotType.Any;
        return slot is InvSlotType.Any;
    }

    private static string P(string[] lines, params object[] args) => string.Format(lines[random.Next(lines.Length)], args);

    private static void Say(Character bot, string text, float delay = 0) =>
        bot.Speak(text, delay: delay, identifier: $"ntcslogistics.barter.{bot.ID}.{delay}".ToIdentifier(), minDurationBetweenSimilar: 3);

    private static void GiveBack(IEnumerable<Item> items, Character to, Character from)
    {
        foreach (var i in items.Where(i => !i.Removed))
            if (to.Inventory is null || !to.Inventory.TryPutItem(i, to, CharacterInventory.AnySlot)) i.Drop(from);
    }

    private static void Resolve(Offer offer)
    {
        var (giver, bot) = (offer.Giver, offer.Bot);
        if (giver.IsDead || giver.Removed || bot.IsDead || bot.Removed || bot.IsIncapacitated || bot.Inventory is null) return;
        var items = offer.Items.Where(i => !i.Removed && i.GetRootInventoryOwner() == bot).ToList();
        if (items.Count == 0) return;
        var value = items.Sum(Price);
        var what = string.Join(", ", items.Select(i => i.Name));
        var op = Esteem.Of(bot.Name, giver.Name);
        var captain = Character.CharacterList.FirstOrDefault(c => c.HasJob("captain") && c != giver && c != bot && !c.IsDead && c.IsOurCrew());
        var cs = captain is null ? 0 : Esteem.Standing(captain.Name) ?? 0;

        // Outraged: a blow and the thing thrown back.
        if (op <= -40 && random.NextDouble() < 0.35)
        {
            Say(bot, P(Outraged, giver.Name));
            GiveBack(items, giver, bot);
            Smack(bot, giver);
            log($"мена: {bot.Name} возмущён предложением {giver.Name} ({what}) — огрел его ({op:0})", Color.OrangeRed);
            return;
        }
        // A poor opinion of him and a respected captain: reported, arrested for 3 minutes.
        if (op <= -20 && cs >= 20 && captain is not null && random.NextDouble() < Math.Clamp((-op - 10) / 60.0, 0.15, 0.8))
        {
            Say(bot, P(Report, giver.Name, captain.Name));
            if (captain.IsBot) Say(captain, P(CaptainOrders, giver.Name), 4);
            detained.Add(new Detention { Player = giver, Asked = Timing.TotalTime });
            Arrest(giver);
            Ustav.Notice(giver, $"{bot.Name} донёс капитану о попытке мены. Вы арестованы на 3 минуты.");
            log($"мена: {bot.Name} сдал {giver.Name} капитану ({what}) — арест на 3 минуты ({op:0}, капитан {cs:0})", Color.Orange);
            return;
        }
        if (op < -10)
        {
            Say(bot, P(Refuse, giver.Name));
            GiveBack(items, giver, bot);
            log($"мена: {bot.Name} не стал меняться с {giver.Name} ({op:0})", null);
            return;
        }
        // The deal: a friend gives as much or more, a stranger less; a respected captain keeps the crew honest.
        var ratio = op >= 40 ? 1.0 + random.NextDouble() * 0.3 : op >= 10 ? 0.85 + random.NextDouble() * 0.25 : 0.65 + random.NextDouble() * 0.25;
        ratio += cs >= 40 ? 0.1 : cs <= -30 ? -0.1 : 0;
        if (op >= 0 && random.NextDouble() < 0.1) ratio *= 1.3;   // now and then, generosity
        var target = value * ratio;
        // He came to offer something himself: that thing, if what he was given is worth it.
        if (proposals.Remove((bot.ID, giver.ID), out var asked) && !asked.Item.Removed && asked.Item.GetRootInventoryOwner() == bot
            && Price(asked.Item) <= value * (ratio + 0.4))
        {
            if (giver.Inventory is null || !giver.Inventory.TryPutItem(asked.Item, giver, CharacterInventory.AnySlot)) asked.Item.Drop(bot);
            Release(asked.Item, bot);
            Say(bot, P(Fair, giver.Name, asked.Item.Name));
            Esteem.Adjust(bot.Name, giver.Name, 2);
            log($"мена по предложению {bot.Name}: {giver.Name} дал «{what}» ({value} мк) — получил «{asked.Item.Name}» ({Price(asked.Item)} мк)", Color.LightGreen);
            return;
        }
        var best = bot.Inventory.AllItems.Distinct().Where(i => !items.Contains(i) && Loot(bot, i) && Spare(bot, i) && Price(i) > 0
                && Price(i) >= value * 0.4 && Price(i) <= value * 1.6)
            .OrderBy(i => Math.Abs(Price(i) - target)).FirstOrDefault();
        if (best is null || value <= 0)
        {
            Say(bot, P(Nothing, giver.Name));
            GiveBack(items, giver, bot);
            log($"мена: у {bot.Name} нет ничего подходящего за «{what}» ({value} мк)", null);
            return;
        }
        if (giver.Inventory is null || !giver.Inventory.TryPutItem(best, giver, CharacterInventory.AnySlot)) best.Drop(bot);
        Release(best, bot);
        var share = Price(best) / (float)Math.Max(1, value);
        Say(bot, P(share > 1.1f ? Generous : share < 0.85f ? Stingy : Fair, giver.Name, best.Name));
        Esteem.Adjust(bot.Name, giver.Name, 2);
        log($"мена: {giver.Name} дал {bot.Name} «{what}» ({value} мк) — получил «{best.Name}» ({Price(best)} мк, отношение {op:0})", Color.LightGreen);
    }

    // ---------------------------------------------------------------- goods that do not move

    /// <summary>
    /// Trade goods are only what was stolen at an outpost (and changes hands between bots): his own kit, a player's gift and the
    /// sub's stores are never bartered. Before, a bot would trade away the plasma cutter he worked with.
    /// </summary>
    internal static bool Loot(Character bot, Item i) => goods.ContainsKey((bot.Name, i.Prefab.Identifier.Value));

    /// <summary>He carries something stolen at an outpost (for the talk ashore).</summary>
    internal static bool HasLoot(Character bot) => bot.Inventory?.AllItems.Any(i => Loot(bot, i)) == true;

    /// <summary>
    /// What bots stole at outposts (and swapped among themselves), and for how many rounds each has lain unused in their pockets (by man and kind of thing,
    /// kept in the save). After three rounds a medicine goes to the medic and anything else to the deconstructor.
    /// </summary>
    private static readonly Dictionary<(string Bot, string Item), int> goods = new();

    internal static void Acquired(Character bot, Item item)
    {
        if (bot.IsBot) goods[(bot.Name, item.Prefab.Identifier.Value)] = 0;
    }

    private static void Release(Item item, Character from) => goods.Remove((from.Name, item.Prefab.Identifier.Value));

    /// <summary>A new round: one more round for every thing still in the same pockets; the rest are struck off.</summary>
    internal static void NewRound()
    {
        foreach (var key in goods.Keys.ToList())
        {
            var bot = Character.CharacterList.FirstOrDefault(c => c.Name == key.Bot && !c.IsDead);
            if (bot?.Inventory?.FindItemByIdentifier(key.Item.ToIdentifier(), recursive: true) is null) goods.Remove(key);
            else goods[key]++;
        }
    }

    /// <summary>A thing a bot has kept unused for three rounds or more (the oldest first), or null.</summary>
    internal static (Character Bot, Item Item)? Stale()
    {
        foreach (var ((name, id), rounds) in goods.OrderByDescending(g => g.Value))
        {
            if (rounds < 3) break;
            var bot = Character.CharacterList.FirstOrDefault(c => c.Name == name && c.IsBot && !c.IsDead && !c.IsIncapacitated);
            var item = bot?.Inventory?.FindItemByIdentifier(id.ToIdentifier(), recursive: true);
            goods.Remove((name, id));
            if (bot is not null && item is not null) return (bot, item);
        }
        return null;
    }

    /// <summary>A thing a bot can offer (his trade goods first).</summary>
    internal static Item? Offerable(Character bot) =>
        bot.Inventory?.AllItems.Distinct().Where(i => Loot(bot, i) && Spare(bot, i) && Price(i) > 0 && !Moods.Treat(i))
            .OrderBy(_ => random.Next()).FirstOrDefault();

    internal static bool Medical(Item i) => i.Prefab.Category.HasFlag(MapEntityCategory.Medical);

    internal static void Save(System.Xml.Linq.XElement root)
    {
        var el = new System.Xml.Linq.XElement("barter");
        foreach (var ((bot, item), rounds) in goods)
            el.Add(new System.Xml.Linq.XElement("goods", new System.Xml.Linq.XAttribute("bot", bot), new System.Xml.Linq.XAttribute("item", item), new System.Xml.Linq.XAttribute("rounds", rounds)));
        root.Add(el);
    }

    internal static void Load(System.Xml.Linq.XElement? root)
    {
        goods.Clear();
        proposals.Clear();
        foreach (var g in root?.Element("barter")?.Elements("goods") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            goods[((string?)g.Attribute("bot") ?? "", (string?)g.Attribute("item") ?? "")] = (int?)g.Attribute("rounds") ?? 0;
    }

    // ---------------------------------------------------------------- a bot offers a player

    private static readonly Dictionary<(ushort Bot, ushort Player), (Character Bot, Character Player, Item Item, double Until)> proposals = new();

    /// <summary>The bot has come up to the player: says what he offers and waits 15 s for something in exchange.</summary>
    internal static void Propose(Character bot, Character player, Item item)
    {
        proposals[(bot.ID, player.ID)] = (bot, player, item, Timing.TotalTime + 15);
        Say(bot, P(OfferPlayer, player.Name, item.Name));
        log($"мена: {bot.Name} предлагает {player.Name} «{item.Name}» — ждёт 15 с", null);
    }

    // ---------------------------------------------------------------- between bots

    /// <summary>
    /// Two bots off duty: <paramref name="a"/> offers something he can spare, <paramref name="b"/> answers by the same rule as with a
    /// player (his opinion of <paramref name="a"/> sets the price; −10 or worse, no deal). Returns whether they talked.
    /// </summary>
    internal static bool Swap(Character a, Character b)
    {
        if (a.Inventory is null || b.Inventory is null) return false;
        var offer = a.Inventory.AllItems.Distinct().Where(i => Loot(a, i) && Spare(a, i) && Price(i) > 0 && !Moods.Treat(i)).OrderBy(_ => random.Next()).FirstOrDefault();
        if (offer is null) return false;
        var value = Price(offer);
        var op = Esteem.Of(b.Name, a.Name);
        Say(a, P(BotOffer, b.Name, offer.Name));
        if (op < -10)
        {
            Say(b, P(Refuse, a.Name), 3);
            log($"мена: {b.Name} не стал меняться с {a.Name} ({op:0})", null);
            return true;
        }
        var ratio = op >= 40 ? 1.0 + random.NextDouble() * 0.3 : op >= 10 ? 0.85 + random.NextDouble() * 0.25 : 0.65 + random.NextDouble() * 0.25;
        var back = b.Inventory.AllItems.Distinct().Where(i => Loot(b, i) && Spare(b, i) && Price(i) >= value * 0.4 && Price(i) <= value * 1.6 && i.Prefab != offer.Prefab)
            .OrderBy(i => Math.Abs(Price(i) - value * ratio)).FirstOrDefault();
        if (back is null)
        {
            Say(b, P(Nothing, a.Name), 3);
            return true;
        }
        // Each takes the other's thing: whoever has no room keeps his own.
        if (!b.Inventory.TryPutItem(offer, b, CharacterInventory.AnySlot)) { Say(b, "Некуда мне класть, извини.", 3); return true; }
        if (!a.Inventory.TryPutItem(back, a, CharacterInventory.AnySlot)) back.Drop(b);
        Release(offer, a); Release(back, b);
        Acquired(b, offer); Acquired(a, back);
        var share = Price(back) / (float)Math.Max(1, value);
        Say(b, P(share > 1.1f ? Generous : share < 0.85f ? Stingy : Fair, a.Name, back.Name), 3);
        Esteem.Adjust(a.Name, b.Name, 1);
        Esteem.Adjust(b.Name, a.Name, 1);
        log($"мена: {a.Name} ↔ {b.Name}: «{offer.Name}» ({value} мк) на «{back.Name}» ({Price(back)} мк)", null);
        return true;
    }

    // ---------------------------------------------------------------- pilfering at an outpost

    /// <summary>
    /// Something small worth taking at the outpost, where none of its people stand near: in an open container (not a locked or secure
    /// one), cheap (10–200 mk), something one can pick up.
    /// </summary>
    /// <summary>Whose the outpost is (at a stop): "separatists", "coalition", … or "".</summary>
    internal static string OutpostFaction() =>
        GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value.ToLowerInvariant() ?? "";

    /// <summary>
    /// Whether his convictions let him steal here: a separatist never steals from the separatists; an RKKF man neither from the
    /// separatists nor from the RKKF. A medic never steals at all.
    /// </summary>
    internal static bool Willing(Character bot)
    {
        if (bot.HasJob("medicaldoctor")) return false;
        var side = Morale.Of(bot).Side;
        var here = OutpostFaction();
        return !(side == here && side is "separatists" or "coalition") && !(side == "rkkf" && here is "separatists" or "rkkf");
    }

    internal static Item? Loot(Character bot)
    {
        if (Level.Loaded?.Type != LevelData.LevelType.Outpost && !Outpost.Docked()) return null;
        var locals = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine is { Info.IsOutpost: true }).ToList();
        // An officer of the guard, now and then (10%): a weapon from a locked rack or safe.
        var guns = bot.HasJob("securityofficer") && random.NextDouble() < 0.1;
        return Item.ItemList.Where(i => !i.Removed && i.Submarine is { Info.IsOutpost: true } && i.ParentInventory is ItemInventory { Owner: Item box }
                && (guns ? i.GetComponent<RangedWeapon>() is not null || i.Components.Any(c => c.GetType().Name == "MeleeWeapon")
                         : !box.HasTag("locked".ToIdentifier()) && !box.HasTag("secure".ToIdentifier()) && (i.Prefab.DefaultPrice?.Price ?? 0) is >= 10 and <= 200)
                && i.GetComponent<Pickable>() is not null && !box.NonInteractable
                && !locals.Any(l => Vector2.Distance(l.WorldPosition, box.WorldPosition) < 700))
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition) + random.Next(4_000_000))
            .FirstOrDefault();
    }

    // ---------------------------------------------------------------- a blow, an arrest

    /// <summary>One swing with whatever he has (a wrench, a crowbar, a fist), then he stops.</summary>
    private static void Smack(Character bot, Character target)
    {
        if (bot.AIController is not HumanAIController ai) return;
        var tool = bot.Inventory.AllItems.FirstOrDefault(i => i.Components.Any(c => c.GetType().Name == "MeleeWeapon") && !bot.HeldItems.Contains(i));
        if (tool is not null) bot.Inventory.TryPutItem(tool, bot, new List<InvSlotType> { InvSlotType.RightHand });
        smacks[(bot.ID, target.ID)] = Timing.TotalTime;
        var fight = new AIObjectiveCombat(bot, target, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager);
        ai.ObjectiveManager.AddObjective(fight);
        Later.Invoke(() =>
        {
            ai.ObjectiveManager.Objectives.Remove(fight);
            if (!bot.IsDead) Say(bot, P(AfterBlow, target.Name));
        }, 3f);
    }

    /// <summary>An officer of the guard makes the arrest (stun, handcuffs); with none free, the cuffs go on at once.</summary>
    private static void Arrest(Character player)
    {
        var officer = Character.CharacterList.FirstOrDefault(c => c.IsBot && c.HasJob("securityofficer") && !c.IsDead && !c.IsIncapacitated
            && c.IsOurCrew() && c.Submarine == player.Submarine);
        if (officer?.AIController is HumanAIController ai)
        {
            ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(officer, player, AIObjectiveCombat.CombatMode.Arrest, ai.ObjectiveManager));
            Say(officer, $"{player.Name}, вы задержаны по приказу капитана. Три минуты — подумаете.", 6);
        }
        else Cuff(player);
    }

    private static void Cuff(Character player)
    {
        if (player.IsHandcuffed || player.Inventory is null || !ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var prefab)) return;
        var inv = player.Inventory;
        Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: item => inv.TryPutItem(item, player, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }));
    }

    private static void Detentions()
    {
        if (detained.Count == 0) return;
        foreach (var d in detained.ToList())
        {
            var p = d.Player;
            if (p.IsDead || p.Removed) { detained.Remove(d); continue; }
            if (d.Until == double.MaxValue)
            {
                if (p.IsHandcuffed) d.Until = Timing.TotalTime + 180;          // the three minutes run from the cuffs
                else if (Timing.TotalTime - d.Asked > 60) Cuff(p);             // the officer could not get to him
                continue;
            }
            if (Timing.TotalTime < d.Until) continue;
            detained.Remove(d);
            foreach (var cuffs in p.HeldItems.Where(i => i.HasTag(Tags.HandLockerItem)).ToList()) Entity.Spawner?.AddEntityToRemoveQueue(cuffs);
            Ustav.Notice(p, "Три минуты прошли. Вы свободны — и больше не спекулируйте.");
            log($"мена: {p.Name} отбыл 3 минуты — наручники сняты", null);
        }
    }

    // ---------------------------------------------------------------- lines

    private static readonly string[] Fair =
    [
        "Справедливо, {0}. Держи «{1}».", "Идёт. Вот тебе «{1}» — по-честному.", "Меняемся, {0}. «{1}» твоё.",
        "Годится. Бери «{1}», мне оно ни к чему.",
    ];
    private static readonly string[] Generous =
    [
        "Для тебя, {0}, не жалко — бери «{1}», и без сдачи.", "Ты свой, {0}. Держи «{1}», оно дороже, но мне не жалко.",
        "Эх, щедрость меня погубит... «{1}» — твоё, {0}.",
    ];
    private static readonly string[] Stingy =
    [
        "Больше не дам, {0}. «{1}» — и то много.", "Ну... «{1}». Не нравится — забирай своё обратно.",
        "Себе в убыток не меняюсь. Вот «{1}», {0}.",
    ];
    private static readonly string[] Nothing =
    [
        "Мне нечего тебе за это дать, {0}. Забирай обратно.", "Хорошая вещь, но у меня за неё ничего нет. Держи.",
        "Пусто у меня в карманах, {0}. Не обессудь.",
    ];
    private static readonly string[] Refuse =
    [
        "С тобой, {0}, я дел не имею. Забирай.", "Не нужно мне твоё, {0}.", "Ищи другого дурака, {0}.",
        "После всего — ещё и меняться? Нет уж.",
    ];
    private static readonly string[] Report =
    [
        "Капитан {1}! {0} тут спекуляцией занимается — казённое на своё меняет!",
        "Товарищ капитан {1}, докладываю: {0} пытается меня купить. Прошу принять меры.",
        "{1}, полюбуйтесь: {0} барыжит на борту.",
    ];
    private static readonly string[] CaptainOrders =
    [
        "{0} — под арест. Три минуты на гауптвахте.", "Спекуляции на моём корабле не будет. {0}, три минуты в наручниках.",
        "Взять {0}. Посидит — подумает.",
    ];
    private static readonly string[] Outraged =
    [
        "Ты мне ЭТО суёшь, {0}?! После всего?!", "Издеваешься, {0}?!", "Да я тебя сейчас этим же и...!",
        "{0}, ты совсем совесть потерял?!",
    ];
    private static readonly string[] BotOffer =
    [
        "{0}, махнёмся? У меня «{1}».", "Слушай, {0}, тебе «{1}» не нужно? Поменяю.", "{0}, глянь — «{1}». Что дашь?",
        "Есть «{1}», {0}. Меняю на что-нибудь полезное.",
    ];
    private static readonly string[] OfferPlayer =
    [
        "{0}, есть дело. У меня «{1}» — махнёмся? Положи мне что-нибудь, жду пятнадцать секунд.",
        "Слушай, {0}, не нужна «{1}»? Давай меняться — клади, что не жалко. Пятнадцать секунд.",
        "{0}, глянь: «{1}». Отдам за что-нибудь стоящее. Думай быстро.",
    ];
    private static readonly string[] NoDeal = ["Не хочешь — как хочешь, {0}.", "Ну и ладно. Другого найду.", "Эх, {0}... Упустил ты своё счастье."];

    /// <summary>Someone of ours stole at an outpost his convictions protect: an ideological row with the thief.</summary>
    internal static void Row(Character thief, Vector2 where, string what)
    {
        var here = OutpostFaction();
        var accuser = Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c != thief && c.IsOurCrew()
                && Vector2.Distance(c.WorldPosition, where) < 1500
                && (Morale.Of(c).Side == here && here is "separatists" or "coalition" || Morale.Of(c).Side == "rkkf" && here is "separatists" or "rkkf"))
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, where)).FirstOrDefault();
        if (accuser is null) return;
        var side = Morale.Of(accuser).Side;
        var red = side == "rkkf";
        var script = new List<(Character, string)> { (accuser, P(red ? RowRed : side == "coalition" ? RowCoal : RowSep, thief.Name, what)) };
        if (thief.IsBot) script.Add((thief, P(RowReply, accuser.Name)));
        script.Add((accuser, P(red ? RowRed2 : side == "coalition" ? RowCoal2 : RowSep2, thief.Name)));
        if (thief.IsBot) script.Add((thief, P(RowReply2, accuser.Name)));
        Morale.Play(script, $"ссора из-за кражи у {here}: {accuser.Name} и {thief.Name}", log);
        Esteem.Adjust(accuser.Name, thief.Name, -6);
        if (thief.IsBot) Esteem.Adjust(thief.Name, accuser.Name, -3);
    }

    private static readonly string[] RowRed =
    [
        "{0}, ты что творишь?! Это союзники! У трудящихся станции воруешь «{1}»?!", "{0}, положи «{1}» на место! Мы с ними за одно дело!",
        "Ты обворовываешь товарищей, {0}! Так и до Коалиции недалеко!",
    ];
    private static readonly string[] RowRed2 =
    [
        "Классовая солидарность для тебя пустой звук, {0}?", "Позор, {0}. Своих не грабят.", "Ещё раз — и разговор будет на собрании, {0}.",
    ];
    private static readonly string[] RowSep =
    [
        "{0}, это наша станция! Наши люди! Положи «{1}»!", "Ты у кого крадёшь, {0}?! У своих?!", "{0}, «{1}» — не твоё. И не трогай.",
    ];
    private static readonly string[] RowCoal =
    [
        "{0}! Это собственность Коалиции! Положи «{1}» на место!", "Воровство у Коалиции — это преступление, {0}. «{1}» — верни.",
        "{0}, порядок для всех один. Даже для нас.",
    ];
    private static readonly string[] RowCoal2 = ["Из-за таких, как ты, {0}, нас за бандитов держат.", "Я обязан доложить, {0}.", "Закон есть закон, {0}."];
    private static readonly string[] RowSep2 = ["Здесь живут люди, которые за нас воюют, {0}.", "Позорище, {0}.", "Предатель ты, {0}."];
    private static readonly string[] RowReply = ["Да отстань ты, {0}, им не убудет!", "Тебе какое дело, {0}?", "Не ори, {0}, услышат!"];
    private static readonly string[] RowReply2 = ["Ладно-ладно... Святоша.", "Сам-то лучше?", "Всё, понял я, понял."];

    private static readonly string[] AfterBlow = ["Вот тебе и мена.", "Ещё раз сунешься — получишь больше.", "Запомни, {0}.", "Заслужил."];
}

/// <summary>Takes one small thing from an outpost container where nobody of the outpost sees, quietly, then carries it aboard (<see cref="Collective.CarryHome"/>).</summary>
internal sealed class PilferObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics pilfer".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Item item;
    private AIObjectiveGoTo? walk;
    private float elapsed;

    internal PilferObjective(Character character, AIObjectiveManager manager, Item item) : base(character, manager, priorityModifier: 1) => this.item = item;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 12;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 180 || item.Removed || item.GetRootInventoryOwner() is Character) { Abandon = true; return; }
        if (Vector2.Distance(character.WorldPosition, item.WorldPosition) > 120)
        {
            if (!subObjectives.Any())
                TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(item, character, objectiveManager) { CloseEnough = 90 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        // Someone of the outpost walked up meanwhile: not now.
        if (Character.CharacterList.Any(c => c.IsHuman && !c.IsDead && c.TeamID == CharacterTeamType.FriendlyNPC && Vector2.Distance(c.WorldPosition, item.WorldPosition) < 500))
        {
            Abandon = true;
            return;
        }
        if (character.Inventory.TryPutItem(item, character, CharacterInventory.AnySlot))
        {
            // The game's own theft rules still apply (a camera, a guard who turns round).
            HumanAIController.ItemTaken(item, character);
            if (new Random().NextDouble() < 0.4)
                character.Speak(new[] { "Пригодится...", "Никто не видел.", "В хозяйстве всё сгодится.", "Тсс." }[new Random().Next(4)],
                    identifier: $"ntcslogistics.pilfer.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
            Rkkf.Log($"мена: {character.Name} тихо прихватил на станции «{item.Name}»", null);
            Barter.Acquired(character, item);
            Barter.Row(character, character.WorldPosition, item.Name);
            Collective.CarryHome(character, item);
        }
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
