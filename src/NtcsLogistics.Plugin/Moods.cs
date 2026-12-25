using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The rest of the crew's inner life:
///   stress (0–100) — scares raise it (flooding, attack outside, near death, a friend lost, the abyss, husks…), each outpost stop
///   (−15), a drink or a smoke (−10), music nearby and a talk lower it; above 70 they say they cannot take it;
///   the abyss — a sub below the abyss line or one of its creatures near is a heavy scare (once a round);
///   a husk near — a scare, and may grow a fear of husks;
///   rarely, a sailor at the end of his tether (stress 90+, after the abyss or with heavy fears) takes his own life with cyanide —
///   at most once a round, never for players; the crew mourns him and blames nobody;
///   what they see through the window in each biome, said aloud once or twice a level;
///   beer and cigars: given by a player — +10 for him from that sailor, taken away — −10; a sailor keeps what he was given and drinks
///   or smokes one each stop; friends share at outposts;
///   the medic scolds anyone he sees drinking or smoking, with a lecture on what organs cost;
///   a sailor with a grudge goes to that person's room and tells him to his face.
/// </summary>
internal static class Moods
{
    private static readonly Random random = new();
    private static readonly Dictionary<string, float> stress = new();
    private static readonly HashSet<string> suicides = new();
    private static readonly Dictionary<Item, Character?> owner = new();
    private static readonly Dictionary<Item, float> lastCondition = new();
    private static readonly Dictionary<ushort, double> lectured = new(), complained = new();
    private static readonly HashSet<(string, string)> grievances = new();
    private static bool abyssSeen, suicideThisRound;
    internal static bool AbyssSeen => abyssSeen;
    private static float timer, biomeTimer = 120, grudgeTimer = 60;
    private static int biomeSaid;
    private static Action<string, Color?> log = (_, _) => { };

    internal static float Stress(string name) => stress.GetValueOrDefault(name);
    internal static bool IsSuicide(Character c) => suicides.Contains(c.Name);

    internal static void AddStress(Character c, float amount)
    {
        if (!c.IsBot) return;
        if (amount > 0) amount *= Nature.StressFactor(c);
        stress[c.Name] = Math.Clamp(stress.GetValueOrDefault(c.Name) + amount, 0, 100);
    }

    internal static void Reset()
    {
        abyssSeen = false;
        suicideThisRound = false;
        biomeTimer = 90 + random.Next(120);
        biomeSaid = 0;
        owner.Clear();
        lastCondition.Clear();
        grievances.Clear();
    }

    /// <summary>An outpost stop: everyone breathes out a little.</summary>
    internal static void Stop()
    {
        foreach (var k in stress.Keys.ToList()) stress[k] = Math.Max(0, stress[k] - 15);
    }

    internal static void Update(float deltaTime, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        timer -= deltaTime;
        if (timer > 0) return;
        // Every 3 s, from the shared cache (tester's fix; was every 2 s with a scan of the character list).
        timer = 3;
        var bots = SubCache.GetOurBots();
        Abyss(sub, bots);
        Husks(bots);
        Strain(bots);
        Gifts();
        Lectures();
        Biome(sub, 3);
        Grudges(3);
    }

    // ---------------------------------------------------------------- the abyss, husks, stress

    private static bool AbyssCreature(Character m) => AbyssWatch.Is(m);

    private static void Abyss(Submarine sub, List<Character> bots)
    {
        if (abyssSeen || Level.Loaded is not { } level) return;
        var deep = sub.WorldPosition.Y < level.AbyssStart;
        var creature = Character.CharacterList.FirstOrDefault(m => AbyssCreature(m) && Vector2.Distance(m.WorldPosition, sub.WorldPosition) < 5000);
        if (!deep && creature is null) return;
        abyssSeen = true;
        foreach (var b in bots) AddStress(b, 20);
        if (bots.OrderBy(_ => random.Next()).FirstOrDefault() is { } who)
            who.Speak(Talk.Pick(random, creature is not null ? TalkMoods.AbyssCreature : TalkMoods.AbyssDepth),
                identifier: "ntcslogistics.abyss".ToIdentifier(), minDurationBetweenSimilar: 120);
        log($"настроение: {(creature is not null ? $"из бездны — {creature.DisplayName}" : "мы в бездне")} — стресс экипажа +20", Color.Orange);
    }

    private static readonly HashSet<ushort> huskScared = new();

    private static void Husks(List<Character> bots)
    {
        var husks = SubCache.GetHusks();
        if (husks.Count == 0) return;
        for (int i = 0; i < bots.Count; i++)
        {
            var b = bots[i];
            if (huskScared.Contains(b.ID)) continue;
            for (int j = 0; j < husks.Count; j++)
            {
                if (Vector2.DistanceSquared(husks[j].WorldPosition, b.WorldPosition) >= 1200 * 1200) continue;
                if (huskScared.Add(b.ID))
                {
                    AddStress(b, 10);
                    Morale.NoteHusk(b);
                }
                break;
            }
        }
    }

    private static readonly Dictionary<ushort, double> lastStrained = new();
    /// <summary>One voice at a time: the next strained bot speaks at least 15 s after the last one.</summary>
    private static double lastAnyStrained;
    /// <summary>Music nearby soothes; at 70+ they say it aloud; at the very end of their tether, rarely, the worst.</summary>
    private static void Strain(List<Character> bots)
    {
        var now = Timing.TotalTime;
        var musicians = SubCache.GetMusicians();
        for (int i = 0; i < bots.Count; i++)
        {
            var b = bots[i];
            for (int j = 0; j < musicians.Count; j++)
            {
                var o = musicians[j];
                if (o == b || Vector2.DistanceSquared(o.WorldPosition, b.WorldPosition) >= 700 * 700) continue;
                stress[b.Name] = Math.Max(0, Stress(b.Name) - 0.3f);
                break;
            }
            var s = Stress(b.Name);
            // Each on his own clock (2–4 minutes) and never two at once: they all crossed 70 together and then spoke in chorus, five
            // in the same second every two minutes.
            if (s >= 70 && (!lastStrained.TryGetValue(b.ID, out var at) || now > at) && now - lastAnyStrained >= 15 && !b.IsIncapacitated)
            {
                lastStrained[b.ID] = now + 120 + random.Next(120);
                lastAnyStrained = now;
                b.Speak(Talk.Pick(random, TalkMoods.Breaking), identifier: $"ntcslogistics.breaking.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 90);
            }
            if (s >= 90 && !suicideThisRound && !b.IsIncapacitated && !b.IsHandcuffed && (abyssSeen || Morale.FearTotal(b) >= 5)
                && random.NextDouble() < 0.004)
                Despair(b);
        }
    }

    /// <summary>He cannot go on. Cyanide.</summary>
    private static void Despair(Character b)
    {
        if (!ItemPrefab.Prefabs.TryGet("cyanide".ToIdentifier(), out var poison) || b.Inventory is null) return;
        suicideThisRound = true;
        suicides.Add(b.Name);
        b.Speak(Talk.Pick(random, TalkMoods.LastWords), identifier: $"ntcslogistics.lastwords.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 600);
        Entity.Spawner?.AddItemToSpawnQueue(poison, b.Inventory, onSpawned: item =>
        {
            if (b.IsDead || b.Removed) return;
            item.ApplyTreatment(b, b, b.AnimController.GetLimb(LimbType.Torso));
        });
        log($"настроение: {b.Name} не выдержал (стресс {Stress(b.Name):0}) — цианид", Color.OrangeRed);
    }

    // ---------------------------------------------------------------- beer and cigars: gifts, keeping, sharing

    private static HashSet<string>? treatIds;

    /// <summary>Beer or a cigar (one set, built once; tester's fix).</summary>
    internal static bool Treat(Item i)
    {
        if (treatIds == null)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in Leisure.Drinks) ids.Add(d);
            foreach (var m in Leisure.Smokes) ids.Add(m);
            treatIds = ids;
        }
        return treatIds.Contains(i.Prefab.Identifier.Value);
    }

    /// <summary>Handed over by agreement (a stake, a present between bots): neither a gift nor a robbery.</summary>
    internal static void Given(Item item, Character to) { if (Treat(item)) owner[item] = to; }

    /// <summary>
    /// Treats changing hands between crewmates. Tester's fix: only the crew's inventories are looked through (not every item in the
    /// world), and the record forgets removed items once it holds more than 128.
    /// </summary>
    private static void Gifts()
    {
        var crew = SubCache.GetOurCrew();
        for (int k = 0; k < crew.Count; k++)
        {
            var now = crew[k];
            if (now.Inventory == null) continue;
            foreach (var item in now.Inventory.AllItems)
            {
                if (item == null || item.Removed || !Treat(item)) continue;
                if (!owner.TryGetValue(item, out var was)) { owner[item] = now; continue; }
                if (was == now) continue;
                owner[item] = now;
                if (was is null || !was.IsOurCrew()) continue;
                if (!was.IsBot && now.IsBot)
                {
                    Esteem.Adjust(now.Name, was.Name, 10);
                    now.Speak(string.Format(Talk.Pick(random, TalkMoods.Thanks), was.Name, item.Name), identifier: $"ntcslogistics.gift.{now.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
                    log($"настроение: {was.Name} подарил {now.Name} «{item.Name}» — +10 к отношению", Color.LightGreen);
                }
                else if (was.IsBot && !now.IsBot && Vector2.DistanceSquared(was.WorldPosition, now.WorldPosition) < 300 * 300)
                {
                    Esteem.Adjust(was.Name, now.Name, -10);
                    was.Speak(string.Format(Talk.Pick(random, TalkMoods.Robbed), now.Name), identifier: $"ntcslogistics.robbed.{was.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
                    log($"настроение: {now.Name} отобрал у {was.Name} «{item.Name}» — −10 к отношению", Color.Orange);
                }
            }
        }
        if (owner.Count <= 128) return;
        List<Item>? gone = null;
        foreach (var key in owner.Keys)
            if (key.Removed) (gone ??= new List<Item>()).Add(key);
        if (gone != null)
            for (int j = 0; j < gone.Count; j++) owner.Remove(gone[j]);
    }

    /// <summary>At an outpost: a sailor with two or more gives one to a friend who has none.</summary>
    internal static void Share(Action<string, Color?> print)
    {
        var bots = Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew()).ToList();
        foreach (var giver in bots)
        {
            var mine = giver.Inventory?.AllItems.Where(Treat).ToList() ?? new List<Item>();
            if (mine.Count < 2) continue;
            // Friends — and first of all anyone respected aboard (a player too).
            var friend = Character.CharacterList.Where(f => f != giver && f.IsHuman && !f.IsDead && f.IsOurCrew()
                    && (Esteem.Of(giver.Name, f.Name) >= 15 || Esteem.Respected(f)) && Vector2.Distance(f.WorldPosition, giver.WorldPosition) < 600
                    && f.Inventory?.AllItems.Any(Treat) != true)
                .OrderByDescending(f => (Esteem.Respected(f) ? 100 : 0) + Esteem.Of(giver.Name, f.Name)).FirstOrDefault();
            if (friend?.Inventory is null) continue;
            var gift = mine[0];
            if (!friend.Inventory.TryPutItem(gift, friend, CharacterInventory.AnySlot)) continue;
            owner[gift] = friend;
            Esteem.Adjust(friend.Name, giver.Name, 3);
            giver.Speak(string.Format(Talk.Pick(random, TalkMoods.Share), friend.Name), identifier: $"ntcslogistics.share.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            friend.Speak(Talk.Pick(random, TalkMoods.ShareThanks), delay: 3, identifier: $"ntcslogistics.sharethx.{friend.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"настроение: {giver.Name} поделился с {friend.Name} — «{gift.Name}»", null);
            return;   // one a stop is enough
        }
    }

    // ---------------------------------------------------------------- the medic's lectures

    private static void Lectures()
    {
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => !c.IsDead && c.IsHuman && c.IsOurCrew()))
        {
            var treat = c.HeldItems.FirstOrDefault(Treat);
            if (treat is null) continue;
            var before = lastCondition.GetValueOrDefault(treat, treat.Condition);
            lastCondition[treat] = treat.Condition;
            if (treat.Condition >= before - 0.01f) continue;   // only while actually drinking or smoking
            Moods.AddStress(c, -10);
            if (lectured.TryGetValue(c.ID, out var at) && now - at < 180) continue;
            var medic = Character.CharacterList.Where(m => m != c && m.IsBot && !m.IsDead && !m.IsIncapacitated && m.IsOurCrew() && m.HasJob("medicaldoctor")
                    && Vector2.Distance(m.WorldPosition, c.WorldPosition) < 1200)
                .OrderBy(m => Vector2.DistanceSquared(m.WorldPosition, c.WorldPosition)).FirstOrDefault();
            if (medic is null) continue;
            lectured[c.ID] = now;
            var smoke = Leisure.Smokes.Contains(treat.Prefab.Identifier.Value);
            int Price(string id) => ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p) ? p.DefaultPrice?.Price ?? 0 : 0;
            var organ = smoke ? ("лёгкие", Price("lungtransplant")) : ("печень", Price("livertransplant"));
            var lines = new[]
            {
                string.Format(Talk.Pick(random, smoke ? TalkMoods.ScoldSmoke : TalkMoods.ScoldDrink), c.Name),
                organ.Item2 > 0 ? string.Format(Talk.Pick(random, TalkMoods.OrganPrice), organ.Item1, organ.Item2) : Talk.Pick(random, TalkMoods.Lecture),
                Talk.Pick(random, TalkMoods.Lecture),
            };
            var delay = 0f;
            foreach (var line in lines.Distinct())
            {
                medic.Speak(line, delay: delay, identifier: $"ntcslogistics.lecture.{medic.ID}.{delay}".ToIdentifier(), minDurationBetweenSimilar: 1);
                delay += 5;
            }
            log($"настроение: медик {medic.Name} отчитал {c.Name} за {(smoke ? "курение" : "выпивку")}", null);
        }
    }

    // ---------------------------------------------------------------- the window

    internal static string BiomeKey()
    {
        var id = Level.Loaded?.LevelData?.Biome?.Identifier.Value.ToLowerInvariant() ?? "";
        return id.Contains("cold") ? "cold" : id.Contains("ridge") ? "ridge" : id.Contains("aphotic") ? "aphotic"
            : id.Contains("great") ? "great" : id.Contains("hydro") ? "hydro" : id.Contains("end") || id.Contains("eye") ? "eye" : "";
    }

    private static void Biome(Submarine sub, float step)
    {
        if (Level.Loaded is not { Type: LevelData.LevelType.LocationConnection } || biomeSaid >= 2) return;
        biomeTimer -= step;
        if (biomeTimer > 0) return;
        biomeTimer = 240 + random.Next(240);
        if (!TalkMoods.Window.TryGetValue(BiomeKey(), out var lines)) return;
        var talkers = Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.Submarine == sub
            && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle }).OrderBy(_ => random.Next()).Take(2).ToList();
        if (talkers.Count == 0) return;
        biomeSaid++;
        talkers[0].Speak(Talk.Pick(random, lines), identifier: $"ntcslogistics.window.{talkers[0].ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        if (talkers.Count > 1 && Vector2.Distance(talkers[0].WorldPosition, talkers[1].WorldPosition) < 800)
            talkers[1].Speak(Talk.Pick(random, TalkMoods.WindowReply), delay: 5, identifier: $"ntcslogistics.windowre.{talkers[1].ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    // ---------------------------------------------------------------- grudges told to one's face

    private static void Grudges(float step)
    {
        grudgeTimer -= step;
        if (grudgeTimer > 0) return;
        grudgeTimer = 45 + random.Next(45);
        var now = Timing.TotalTime;
        foreach (var b in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed && c.IsOurCrew()
                     && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle }).OrderBy(_ => random.Next()))
        {
            if (complained.TryGetValue(b.ID, out var at) && now - at < 300) continue;
            var target = Character.CharacterList.Where(t => t != b && !t.IsDead && t.IsHuman && t.IsOurCrew() && t.Submarine == b.Submarine
                    && Esteem.Of(b.Name, t.Name) <= -30 && Esteem.FullDeedOf(t.Name) is { } d && Esteem.IsBad(d.Kind) && !grievances.Contains((b.Name, t.Name)))
                .OrderBy(t => Esteem.Of(b.Name, t.Name)).FirstOrDefault();
            if (target is null || b.AIController is not HumanAIController ai) continue;
            grievances.Add((b.Name, target.Name));
            complained[b.ID] = now;
            ai.ObjectiveManager.AddObjective(new GrievanceObjective(b, ai.ObjectiveManager, target));
            log($"настроение: {b.Name} идёт высказать {target.Name} — {Esteem.DeedOf(target.Name)}", null);
            return;
        }
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"стресс экипажа (бездна в этом раунде: {(abyssSeen ? "да" : "нет")}):";
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.IsOurCrew()).OrderByDescending(c => Stress(c.Name)))
            yield return $"  {c.Name}: {Stress(c.Name):0}";
    }

    internal static void Save(System.Xml.Linq.XElement root)
    {
        var e = new System.Xml.Linq.XElement("moods");
        foreach (var (n, s) in stress) e.Add(new System.Xml.Linq.XElement("stress", new System.Xml.Linq.XAttribute("name", n), new System.Xml.Linq.XAttribute("value", (int)s)));
        root.Add(e);
    }

    internal static void Load(System.Xml.Linq.XElement? root)
    {
        stress.Clear();
        if (root?.Element("moods") is not { } e) return;
        foreach (var x in e.Elements("stress")) stress[x.Attribute("name")?.Value ?? ""] = (int?)x.Attribute("value") ?? 0;
    }
}

/// <summary>Walks up to the one he holds a grudge against and tells him so; a bot answers by what he thinks of the speaker.</summary>
internal sealed class GrievanceObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics grievance".ToIdentifier();
    private static readonly Random random = new();
    private readonly Character target;
    private AIObjectiveGoTo? walk;
    private float elapsed;

    internal GrievanceObjective(Character character, AIObjectiveManager manager, Character target) : base(character, manager, priorityModifier: 1) => this.target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 22;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target.IsDead || target.Removed) Abandon = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 120) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        if (Vector2.Distance(character.WorldPosition, target.WorldPosition) > 180 || target.CurrentHull != character.CurrentHull)
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 150 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        var deed = Esteem.DeedOf(target.Name) ?? "делает что хочет";
        var view = Esteem.Of(character.Name, target.Name);
        character.Speak(string.Format(Talk.Pick(random, view <= -60 ? TalkMoods.GrudgeHard : TalkMoods.Grudge), target.Name, deed),
            identifier: $"ntcslogistics.grudge.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        if (target.IsBot)
        {
            var back = Esteem.Of(target.Name, character.Name);
            target.Speak(Talk.Pick(random, back >= 0 ? TalkMoods.Sorry : TalkMoods.SnapBack), delay: 5,
                identifier: $"ntcslogistics.grudgere.{target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        }
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}

/// <summary>The lines of <see cref="Moods"/>.</summary>
internal static class TalkMoods
{
    internal static readonly string[] AbyssDepth =
    [
        "Мы ниже черты. Это уже бездна... Чувствуете, как давит?", "Сонар молчит, а мне кажется, что кто-то там внизу смотрит на нас.",
        "Отсюда не возвращаются, говорили старики. Я тогда смеялся.",
    ];
    internal static readonly string[] AbyssCreature =
    [
        "Вы это слышали?! Это не эхо. Это что-то огромное, из бездны!", "Господи... Оно больше нашей лодки. Оно больше всего, что я видел.",
        "Не шевелитесь. Не шумите. Пусть оно проплывёт мимо...",
    ];
    internal static readonly string[] Breaking =
    [
        "Я больше не могу. Каждый скрип — и у меня сердце останавливается.", "Мне нужно на станцию. Просто постоять под светом. Хоть минуту.",
        "Не трогайте меня. Я в порядке. Я... нет, я не в порядке.", "Сколько ещё? Сколько ещё нам здесь торчать?",
    ];
    internal static readonly string[] LastWords =
    [
        "Простите, ребята. Я не могу больше слышать это дно.", "Передайте моим... нет, ничего не передавайте.", "Всё. Хватит. Пусть хоть тишина.",
    ];
    internal static readonly string[] Thanks =
    [
        "Спасибо, {0}! «{1}» — сохраню до стоянки.", "Вот это по-товарищески, {0}. Выпью за тебя на берегу.", "{0}, ты человек! Должен буду.",
    ];
    internal static readonly string[] Robbed = ["Эй! {0}, это моё! Отдай!", "{0}, ты что, совсем? Это мне подарили!", "Ну и забирай, {0}. Запомню."];
    internal static readonly string[] Share = ["Держи, {0}, у меня лишняя.", "{0}, бери. Вместе веселее.", "На, {0}. За дружбу."];
    internal static readonly string[] ShareThanks = ["Спасибо, браток!", "Вот это друг.", "За нас!"];
    internal static readonly string[] ScoldDrink =
    [
        "{0}, опять?! Ты хоть знаешь, что от этого печень делается как губка?", "{0}, убери бутылку. Я тебя потом с того света вытаскивать не буду.",
    ];
    internal static readonly string[] ScoldSmoke =
    [
        "{0}, брось эту дрянь! Ты под водой, тут воздух на вес золота!", "{0}, ещё одна сигара — и я твои лёгкие увижу на своём столе.",
    ];
    internal static readonly string[] OrganPrice =
    [
        "Новые {0} на станции стоят {1} мк. Ты столько за три рейса не заработаешь.", "Знаешь, сколько стоят {0}? {1} марок! И это если повезёт найти донора.",
    ];
    internal static readonly string[] Lecture =
    [
        "Я не для того учился, чтобы вы себя травили.", "Каждый день вас латаю, а вы сами себя гробите.",
        "Ладно, твоё здоровье — твоё дело. Но органы потом из твоего жалования вычтут.",
    ];
    internal static readonly Dictionary<string, string[]> Window = new()
    {
        ["cold"] =
        [
            "Смотри, лёд светится. Красиво, как будто внутри огонь.", "Холодные пещеры... Тут хоть твари поменьше. Пока что.",
            "Иней на иллюминаторе изнутри. Ничего себе холодина за бортом.",
        ],
        ["ridge"] =
        [
            "Хребет. Скалы как зубы. Штурман, не зевай.", "Видишь эти столбы? Говорят, это остатки древних построек.",
            "Тут течение сильное. Чувствуешь, как лодку ведёт?",
        ],
        ["aphotic"] =
        [
            "Ни лучика. Афотическое плато — тут даже свет боится заходить.", "Опять эти светящиеся штуки во тьме. Лучше бы не светились.",
            "Тут кораллы как живые. Иногда кажется, что они шевелятся.",
        ],
        ["great"] =
        [
            "Великое море. Простор — и ни одной стены. Почему-то от этого ещё страшнее.", "Тут водятся большие. Очень большие. Не шумите.",
            "Смотри, косяк светящихся рыб. Хоть что-то живое и не голодное.",
        ],
        ["hydro"] =
        [
            "Гидротермальные пустоши. Вода кипит у трещин — не лезьте туда.", "Чуешь серу? Даже сквозь фильтры пробивает.",
            "Корпус греется. Термометр за бортом зашкаливает.",
        ],
        ["eye"] =
        [
            "Мы у самого конца... Говорят, отсюда видно то, что не должен видеть человек.", "Тут всё не так. Даже вода другая на вид.",
        ],
    };
    internal static readonly string[] WindowReply = ["Да уж. Европа красивая, пока не пытается тебя съесть.", "Не смотри долго. Затягивает.", "Работай давай, романтик."];
    internal static readonly string[] Grudge =
    [
        "{0}, на два слова. Ты {1}. Я молчать не буду.", "Слушай, {0}. Мы все видели, как ты {1}. Ещё раз — и разговор будет другой.",
        "{0}, я тебе прямо скажу: ты {1}. Мне за тебя стыдно перед экипажем.",
    ];
    internal static readonly string[] GrudgeHard =
    [
        "{0}! Ты {1}. Я тебе этого не прощу, слышишь? Никогда.", "Смотри мне в глаза, {0}. Ты {1}. Ещё одна такая выходка — и я за себя не отвечаю.",
    ];
    internal static readonly string[] Sorry = ["Прости. Я понимаю. Больше не повторится.", "Ты прав. Виноват.", "Знаю. Самому тошно."];
    internal static readonly string[] SnapBack = ["Не тебе меня учить.", "Иди своей дорогой.", "Ты на себя посмотри."];
    internal static readonly string[] ShotAt = ["Ты что творишь?! Не стреляй!", "Убери оружие! Ты с ума сошёл?!", "Свои! Свои, чёрт тебя дери!"];
    internal static readonly string[] Hit = ["Эй! Руки убрал!", "Ты чего?! Совсем озверел?", "Ещё раз тронешь — пожалеешь."];
    internal static readonly string[] FriendlyFire = ["Эй! По своим не стреляй!", "Ай! Ты в кого целишься?!", "Чуть меня не задел! Смотри, куда палишь!", "Ладно, ладно, в бою бывает..."];
    internal static readonly string[] Weld = ["Ай! Аккуратнее со сваркой!", "Ой! Куда светишь горелкой?", "Ну ты сварщик... Ладно, бывает."];
    internal static readonly string[] OutsiderKilled =
    [
        "Ты зачем его убил?! Он же ничего не сделал!", "Он его застрелил... Средь бела дня!", "Это был человек! Живой человек!",
    ];
}
