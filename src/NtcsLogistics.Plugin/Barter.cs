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
        if (Moods.Treat(item) || !bot.IsOurCrew() || !giver.IsOurCrew()) return;
        var offer = pending.FirstOrDefault(p => p.Giver == giver && p.Bot == bot);
        if (offer is null) pending.Add(offer = new Offer { Giver = giver, Bot = bot });
        if (!offer.Items.Contains(item)) offer.Items.Add(item);
        offer.At = Timing.TotalTime;   // a few things in a row make one offer
    }

    internal static void Update(Action<string, Color?> print)
    {
        log = print;
        Detentions();
        foreach (var offer in pending.Where(p => Timing.TotalTime - p.At > 2).ToList())
        {
            pending.Remove(offer);
            try { Resolve(offer); }
            catch (Exception ex) { log($"мена: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red); }
        }
    }

    private static int Price(Item i)
    {
        var own = (i.Prefab.DefaultPrice?.Price ?? 0) * Math.Clamp(i.ConditionPercentage / 100f, 0.3f, 1f);
        return (int)own + (i.OwnInventory?.AllItems.Sum(Price) ?? 0);
    }

    /// <summary>What a bot can part with: not his ID card, not what he wears, not what is in his hands.</summary>
    private static bool Spare(Character bot, Item i)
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
        var best = bot.Inventory.AllItems.Distinct().Where(i => !items.Contains(i) && Spare(bot, i) && Price(i) > 0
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
        var share = Price(best) / (float)Math.Max(1, value);
        Say(bot, P(share > 1.1f ? Generous : share < 0.85f ? Stingy : Fair, giver.Name, best.Name));
        Esteem.Adjust(bot.Name, giver.Name, 2);
        log($"мена: {giver.Name} дал {bot.Name} «{what}» ({value} мк) — получил «{best.Name}» ({Price(best)} мк, отношение {op:0})", Color.LightGreen);
    }

    // ---------------------------------------------------------------- between bots

    /// <summary>
    /// Two bots off duty: <paramref name="a"/> offers something he can spare, <paramref name="b"/> answers by the same rule as with a
    /// player (his opinion of <paramref name="a"/> sets the price; −10 or worse, no deal). Returns whether they talked.
    /// </summary>
    internal static bool Swap(Character a, Character b)
    {
        if (a.Inventory is null || b.Inventory is null) return false;
        var offer = a.Inventory.AllItems.Distinct().Where(i => Spare(a, i) && Price(i) > 0 && !Moods.Treat(i)).OrderBy(_ => random.Next()).FirstOrDefault();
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
        var back = b.Inventory.AllItems.Distinct().Where(i => Spare(b, i) && Price(i) >= value * 0.4 && Price(i) <= value * 1.6 && i.Prefab != offer.Prefab)
            .OrderBy(i => Math.Abs(Price(i) - value * ratio)).FirstOrDefault();
        if (back is null)
        {
            Say(b, P(Nothing, a.Name), 3);
            return true;
        }
        // Each takes the other's thing: whoever has no room keeps his own.
        if (!b.Inventory.TryPutItem(offer, b, CharacterInventory.AnySlot)) { Say(b, "Некуда мне класть, извини.", 3); return true; }
        if (!a.Inventory.TryPutItem(back, a, CharacterInventory.AnySlot)) back.Drop(b);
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
    internal static Item? Loot(Character bot)
    {
        if (Level.Loaded?.Type != LevelData.LevelType.Outpost && !Outpost.Docked()) return null;
        var locals = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine is { Info.IsOutpost: true }).ToList();
        return Item.ItemList.Where(i => !i.Removed && i.Submarine is { Info.IsOutpost: true } && i.ParentInventory is ItemInventory { Owner: Item box }
                && !box.HasTag("locked".ToIdentifier()) && !box.HasTag("secure".ToIdentifier()) && i.GetComponent<Pickable>() is not null
                && (i.Prefab.DefaultPrice?.Price ?? 0) is >= 10 and <= 200 && !box.NonInteractable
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
        CoroutineManager.Invoke(() =>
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
    private static readonly string[] AfterBlow = ["Вот тебе и мена.", "Ещё раз сунешься — получишь больше.", "Запомни, {0}.", "Заслужил."];
}

/// <summary>Takes one small thing from an outpost container where nobody of the outpost sees, quietly, and goes on.</summary>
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
        if (elapsed > 90 || item.Removed || item.GetRootInventoryOwner() is Character) { Abandon = true; return; }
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
        }
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
