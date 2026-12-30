using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Shore leave for our crew bots. At each outpost stop every bot of ours, once he is free (no work on), may with a 35% chance take
/// a drink: one bottle — beer or rum — and drink it to the bottom. If none is to be found on him or in our sub, one cigar instead,
/// smoked to the end. Only what is ours (his pockets, our sub's lockers): nothing is taken from the outpost (that would be theft).
/// One a stop at most. One beer leaves him merry (drunk ≈ 24), well short of the 40 at which the captain has him arrested.
/// The captain (a bot) has his own way: a pipe. At every stop he fills it with tobacco (which appears by itself, as does the pipe
/// if he has none), smokes it out and thinks aloud.
/// </summary>
internal static class Leisure
{
    private const double Chance = 0.35;
    private const double GuardDrinkChance = 0.05;
    internal static readonly string[] Drinks = ["beerbottle1", "beerbottle2", "rum"];
    internal static readonly string[] Smokes = ["cigarette", "cigar"];

    private static readonly HashSet<ushort> decided = new();
    internal static readonly HashSet<Item> Taken = new();
    private static readonly Random random = new();
    private static float timer = 15;
    private static bool sharedThisStop;

    internal static void Reset()
    {
        decided.Clear();
        Taken.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 10;
        if (!Logistics.RunsAi) return;
        if (!Outpost.Docked() || Submarine.MainSub is not { } sub)
        {
            // Back at sea: the next stop is a new chance for everyone.
            decided.Clear();
            sharedThisStop = false;
            Taken.RemoveWhere(i => i.Removed);
            return;
        }
        // Friends share at the stop (one gift a stop).
        if (!sharedThisStop) { sharedThisStop = true; Moods.Share(print); }
        foreach (var bot in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed
                     && c.IsOurCrew() && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle }
                     && !decided.Contains(c.ID)).ToList())
        {
            if (bot.HasJob("captain"))
            {
                if (Pipe(bot, print)) decided.Add(bot.ID);
                continue;
            }
            decided.Add(bot.ID);
            // One he was given (or keeps) he always has at a stop; otherwise a 35% chance.
            var hasOwn = bot.Inventory?.FindItem(i => !Taken.Contains(i) && (Drinks.Contains(i.Prefab.Identifier.Value) || Smokes.Contains(i.Prefab.Identifier.Value)) && i.Condition > 1, recursive: true) is not null;
            if (!hasOwn && random.NextDouble() >= Nature.DrinkChance(bot, Chance)) continue;
            // An officer of the guard drinks rarely: 5% a stop, his own bottle or not.
            if (bot.HasJob("securityofficer") && random.NextDouble() >= GuardDrinkChance) continue;
            var drink = Find(bot, sub, Drinks);
            var item = drink ?? Find(bot, sub, Smokes);
            if (item is null)
            {
                print($"досуг: {bot.Name} хотел выпить или закурить — на борту ни бутылки, ни сигары", Color.Gray);
                continue;
            }
            if (bot.AIController is not HumanAIController ai) continue;
            Taken.Add(item);
            ai.ObjectiveManager.AddObjective(new LeisureObjective(bot, ai.ObjectiveManager, item, drink is not null));
            print($"досуг: {bot.Name} — {(drink is not null ? "выпивает" : "курит")} «{item.Name}»", null);
        }
    }

    /// <summary>
    /// The captain's pipe: given to him if he has none, filled with a fresh plug of tobacco, then smoked. Spawning takes a moment,
    /// so the first call only brings the pipe and the tobacco; the smoke starts on the next round (10 s later).
    /// </summary>
    private static bool Pipe(Character captain, Action<string, Color?> print)
    {
        if (!ItemPrefab.Prefabs.TryGet("captainspipe".ToIdentifier(), out var pipePrefab)
            || !ItemPrefab.Prefabs.TryGet("pipetobacco".ToIdentifier(), out var tobaccoPrefab)) return true;
        var pipe = captain.Inventory?.FindItemByIdentifier(pipePrefab.Identifier, recursive: true);
        if (pipe is null)
        {
            Entity.Spawner?.AddItemToSpawnQueue(pipePrefab, captain.Inventory, onSpawned: p =>
            {
                if (p.OwnInventory is { } inv) Entity.Spawner?.AddItemToSpawnQueue(tobaccoPrefab, inv);
            });
            print($"досуг: капитан {captain.Name} достаёт трубку", null);
            return false;
        }
        if (pipe.OwnInventory is not { } bowl) return true;
        if (!bowl.AllItems.Any(i => i.Prefab.Identifier == tobaccoPrefab.Identifier && i.Condition > 1))
        {
            Entity.Spawner?.AddItemToSpawnQueue(tobaccoPrefab, bowl);
            return false;
        }
        if (captain.AIController is not HumanAIController ai) return true;
        ai.ObjectiveManager.AddObjective(new LeisureObjective(captain, ai.ObjectiveManager, pipe, drink: false, pipe: true));
        print($"досуг: капитан {captain.Name} закуривает трубку", null);
        return true;
    }

    /// <summary>Ashore: his own bottle or cigar, else one bought at the station's counter for him, and he has it there and then.</summary>
    internal static void Treat(Character bot, Action<string, Color?> print)
    {
        if (bot.Inventory is not { } inv || bot.AIController is not HumanAIController ai) return;
        decided.Add(bot.ID);
        void Have(Item item)
        {
            if (item.Removed || bot.IsDead || bot.Removed) return;
            Taken.Add(item);
            var drink = Drinks.Contains(item.Prefab.Identifier.Value);
            ai.ObjectiveManager.AddObjective(new LeisureObjective(bot, ai.ObjectiveManager, item, drink));
            print($"досуг: {bot.Name} на станции {(drink ? "выпивает" : "курит")} «{item.Name}»", null);
        }
        var wanted = random.NextDouble() < 0.6 ? Drinks : Smokes;
        if ((inv.FindItem(i => !Taken.Contains(i) && wanted.Contains(i.Prefab.Identifier.Value) && i.Condition > 1, recursive: true)
             ?? inv.FindItem(i => !Taken.Contains(i) && (Drinks.Contains(i.Prefab.Identifier.Value) || Smokes.Contains(i.Prefab.Identifier.Value)) && i.Condition > 1, recursive: true)) is { } own) { Have(own); return; }
        if (GameMain.GameSession?.Campaign is not { } campaign) return;
        void Bring(ItemPrefab p) => Entity.Spawner?.AddItemToSpawnQueue(p, inv, onSpawned: Have);
        if (Shop.Buy(campaign, p => wanted.Contains(p.Identifier.Value), 1, urgent: false, Bring) is not { Count: > 0 })
            Shop.Buy(campaign, p => Drinks.Contains(p.Identifier.Value) || Smokes.Contains(p.Identifier.Value), 1, urgent: false, Bring);
    }

    /// <summary>His own first, then anything of the kind lying in our sub that nobody carries.</summary>
    private static Item? Find(Character bot, Submarine sub, string[] kinds)
    {
        bool Kind(Item i) => !i.Removed && !Taken.Contains(i) && kinds.Contains(i.Prefab.Identifier.Value) && i.Condition > 1;
        if (bot.Inventory?.FindItem(Kind, recursive: true) is { } own) return own;
        return Item.ItemList.Where(i => Kind(i) && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character)
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition)).FirstOrDefault();
    }
}

/// <summary>Fetches the bottle (or cigar), takes it in hand and drinks (smokes) it to the end: the item's own use, held down.</summary>
internal sealed class LeisureObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics leisure".ToIdentifier();
    // On the station too: the crew comes to at its airlock, and there the game had them do nothing of it.
    protected override bool AllowInAnySub => true;

    private static readonly string[] DrinkLines =
        ["Ну, за стоянку.", "За флот! По одной.", "Пропущу бутылочку, пока стоим.", "За тех, кто в море."];
    private static readonly string[] SmokeLines =
        ["Перекур.", "Пять минут — покурить.", "Пока стоим — подымлю.", "Огонька не найдётся? А, сам."];

    /// <summary>What the captain thinks about over his pipe, a thought every few puffs.</summary>
    private static readonly string[] Thoughts =
    [
        "Хм... Море — оно как история. Сверху тихо, а внизу давление копится.",
        "Каждый рейс думаю: кому на самом деле принадлежит эта лодка? Тем, кто её ведёт, — вот кому.",
        "Топливо дорожает, а жалованье — нет. Странная арифметика у Коалиции.",
        "Команда устала. Надо будет дать людям отдохнуть на следующей станции.",
        "Бездна не прощает ошибок. Значит, и мне нельзя.",
        "Маркс писал: бытие определяет сознание. Тут, на глубине, это особенно видно.",
        "Интересно, сколько ещё таких лодок, как наша, ходит сейчас подо льдом...",
        "Прибавочная стоимость... Вот мы привезли груз, а кто снял сливки? Не мы.",
        "Хороший экипаж — это не приказы. Это доверие.",
        "Европа большая, а людей на ней мало. И всё равно друг друга грызут.",
        "Надо проверить балласт. И реактор. И людей. Людей — в первую очередь.",
        "Когда-нибудь эти станции будут общими. Не компаний — людей.",
        "Табак нынче не тот... Хотя на Европе всё не то. Кроме моря.",
        "Кто не помнит, откуда пришёл, тот не знает, куда плывёт.",
        "Один капитан — ничто. Капитан с командой — сила.",
        "Тише... Слышно, как лёд над нами поёт.",
    ];

    private readonly Item item;
    private readonly bool drink, pipe;
    private float nextThought = 6;
    private AIObjectiveGoTo? walk;
    private float using_, elapsed;
    private bool said;

    internal LeisureObjective(Character character, AIObjectiveManager manager, Item item, bool drink, bool pipe = false) : base(character, manager, priorityModifier: 1)
    {
        this.item = item;
        this.drink = drink;
        this.pipe = pipe;
    }

    private bool BowlEmpty => item.OwnInventory?.AllItems.Any(i => i.Prefab.Identifier == "pipetobacco" && i.Condition > 0) != true;

    /// <summary>Just above idling, like the music: any real work comes first.</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // The captain's pipe before his bunk (22).
        Priority = Abandon || IsCompleted ? 0 : pipe ? 23 : 21;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        // Drunk or smoked away: the game removes the empty bottle and the stub itself.
        if (item.Removed || using_ > 0 && (pipe ? BowlEmpty : item.Condition <= 0)) { Done(); return; }
        if (elapsed > (pipe ? 180 : 120) || item.GetRootInventoryOwner() is Character other && other != character) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        if (!character.HeldItems.Contains(item))
        {
            if (item.GetRootInventoryOwner() != character && Vector2.Distance(character.WorldPosition, item.WorldPosition) > 100)
            {
                TryAddSubObjective(ref walk,
                    constructor: () => new AIObjectiveGoTo(item, character, objectiveManager) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref walk),
                    onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
                return;
            }
            if (!character.Inventory.TryPutItem(item, character, new List<InvSlotType> { InvSlotType.RightHand })
                && !character.Inventory.TryPutItem(item, character, new List<InvSlotType> { InvSlotType.LeftHand }))
                Abandon = true;
            return;
        }
        if (!said)
        {
            said = true;
            var lines = pipe ? ["Набью-ка трубочку, пока стоим.", "Трубку. И тишины минут на пять."] : drink ? DrinkLines : SmokeLines;
            character.Speak(lines[new Random().Next(lines.Length)], identifier: $"ntcslogistics.leisure.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
        }
        // Held down like the right mouse button: the bottle empties (≈4 s), the cigar burns down (≈25 s).
        character.SetInput(InputType.Aim, false, true);
        using_ += deltaTime;
        if (pipe && using_ > nextThought)
        {
            // Smokes and thinks.
            nextThought = using_ + 9;
            character.Speak(Thoughts[new Random().Next(Thoughts.Length)], identifier: $"ntcslogistics.pipe.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 8);
        }
        if (using_ > (pipe ? 90 : 60)) Done();
    }

    private void Done()
    {
        if (pipe)
        {
            // The pipe is kept: back into a pocket. A smoke settles his nerves.
            if (!item.Removed && character.HeldItems.Contains(item))
                character.Inventory.TryPutItem(item, character, new List<InvSlotType> { InvSlotType.Any });
            Moods.AddStress(character, -15);
            // A respected captain smoking calmly on the deck: the whole crew breathes easier.
            if (Esteem.Respected(character))
                foreach (var b in Character.CharacterList.Where(b => b.IsBot && !b.IsDead && b.IsOurCrew() && b != character)) Moods.AddStress(b, -5);
        }
        else if (!item.Removed && character.HeldItems.Contains(item)) item.Drop(character);
        IsCompleted = true;
    }

    protected override void OnAbandon()
    {
        Leisure.Taken.Remove(item);
        base.OnAbandon();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
