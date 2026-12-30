using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Those who ask to join us at a station, for nothing: on a tenth of the stops a refugee of the Coalition or the separatists, of any trade —
/// or a clown, or a man of the Church of Husk, in their own clothes. Take the clown, and at the next station a churchman asks to join, for
/// certain; take the churchman — a clown. With both aboard they quarrel on the first crossing together, worse on the second, and from the
/// third on one of them may go for the other with whatever he finds.
/// </summary>
[KeepNames]
internal static class Guests
{
    private const double Chance = 0.10;
    private static readonly Random random = new();
    private static Action<string, Color?> log = (_, _) => { };

    // ---- kept with the campaign
    /// <summary>The clown and the churchman taken aboard, by their keys (<see cref="Life.Key"/>).</summary>
    private static string clown = "", church = "";
    /// <summary>Who comes at the next station for certain ("clown", "cult" or nobody), and the station where that was settled.</summary>
    private static string due = "";
    private static int settledAt = -1, lastStop = -1;
    /// <summary>Crossings the two have made together; the feud is done with (one is dead).</summary>
    private static int together;
    private static bool over;

    // ---- this round
    private static float since;
    private static bool decided, counted;
    private static Character? guest;
    private static double quarrelAt, strikeAt = -1;
    private static (Character Killer, Character Victim, string Weapon, double Since, bool Going)? plot;

    internal static void Reset()
    {
        since = 0;
        decided = counted = false;
        guest = null;
        quarrelAt = 0;
        strikeAt = -1;
        plot = null;
    }

    internal static void Save(XElement root) => root.Add(new XElement("guests", new XAttribute("clown", clown), new XAttribute("church", church),
        new XAttribute("due", due), new XAttribute("settled", settledAt), new XAttribute("stop", lastStop), new XAttribute("together", together), new XAttribute("over", over)));

    internal static void Load(XElement? root)
    {
        var e = root?.Element("guests");
        clown = (string?)e?.Attribute("clown") ?? "";
        church = (string?)e?.Attribute("church") ?? "";
        due = (string?)e?.Attribute("due") ?? "";
        settledAt = (int?)e?.Attribute("settled") ?? -1;
        lastStop = (int?)e?.Attribute("stop") ?? -1;
        together = (int?)e?.Attribute("together") ?? 0;
        over = (bool?)e?.Attribute("over") ?? false;
    }

    /// <summary>He keeps his own clothes: no uniform is put on him.</summary>
    internal static bool Costumed(Character c) => Life.Key(c) is { Length: > 0 } k && (k == clown || k == church);

    private static Character? Aboard(string key) => key.Length == 0 ? null : Life.Bots().FirstOrDefault(b => Life.Key(b) == key);

    // ---------------------------------------------------------------- at the station

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        since += step;
        if (GameMain.GameSession?.Campaign is not { Map: { } map }) return;
        if (Level.IsLoadedOutpost) AtStation(map, sub);
        else if (Level.Loaded is { Type: LevelData.LevelType.LocationConnection }) UnderWay(sub);
    }

    internal static Submarine? Station() => Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost && s.TeamID == CharacterTeamType.FriendlyNPC);

    private static void AtStation(Map map, Submarine sub)
    {
        if (since < 20 || !Outpost.Docked() || Station() is not { } station) return;
        // Nobody of the players to answer: the captain settles it after a minute.
        if (guest is { } waiting && Dialogs.Has(waiting) && since > 90 && !Life.Crew().Any(c => !c.IsBot) && Captain.Bot() is { } captain)
        {
            Dialogs.Drop(waiting);
            Answer(waiting, kinds.GetValueOrDefault(waiting.ID, "coalition"), Life.Bots().Count() < 20 && random.Next(100) < 70, captain, map.CurrentLocationIndex);
        }
        if (decided) return;
        var here = map.CurrentLocationIndex;
        // A station without living people of its own (abandoned) has nobody to come from.
        if (!Character.CharacterList.Any(c => c.IsHuman && !c.IsDead && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine == station)) return;
        decided = true;
        // Dead or left behind since: his place is free for another of his kind some day.
        if (Aboard(clown) is null) clown = "";
        if (Aboard(church) is null) church = "";
        var again = here == lastStop;
        lastStop = here;
        string? kind = null;
        if (due.Length > 0 && here != settledAt)
        {
            // Only while the other one is still with us.
            if (Aboard(due == "cult" ? clown : church) is not null) kind = due;
            due = "";
        }
        if (kind is null && !again && random.NextDouble() < Chance)
        {
            var roll = random.Next(100);
            kind = roll < 14 && clown.Length == 0 ? "clown" : roll is >= 14 and < 28 && church.Length == 0 ? "cult" : random.Next(2) == 0 ? "coalition" : "separatists";
        }
        if (kind is not null) Bring(kind, station, sub, here);
    }

    private static readonly Dictionary<ushort, string> kinds = new();

    private static readonly (string Job, string Name, string Coalition, string Separatist)[] Trades =
    [
        ("mechanic", "механик", "bluejumpsuit1", "mechanicseparatistsuniform1"), ("engineer", "инженер", "orangejumpsuit1", "engineerseparatistsuniform1"),
        ("securityofficer", "боец охраны", "securitypatrolclothes", "securityseparatistsuniform1"), ("medicaldoctor", "медик", "doctorsuniform1", "medicseparatistsuniform1"),
        ("assistant", "разнорабочий", "commonerclothes1", "commonerclothes2"),
    ];

    private static void Bring(string kind, Submarine station, Submarine sub, int here)
    {
        var costume = kind is "clown" or "cult";
        // In costume they come as deckhands: the uniform of a guard or a medic does not go over a clown's.
        var trade = costume ? Trades[random.Next(2) == 0 ? 0 : 4] : Trades[random.Next(Trades.Length)];
        if (!JobPrefab.Prefabs.TryGet(trade.Job.ToIdentifier(), out var job)) return;
        var spots = WayPoint.WayPointList.Where(w => w.Submarine == station && w.SpawnType == SpawnType.Human && w.CurrentHull is not null)
            .OrderBy(w => Vector2.DistanceSquared(w.WorldPosition, sub.WorldPosition)).Take(6).ToList();
        if (spots.Count == 0) return;
        var info = new CharacterInfo(CharacterPrefab.HumanSpeciesName, jobOrJobPrefab: job) { TeamID = CharacterTeamType.FriendlyNPC };
        Entity.Spawner?.AddCharacterToSpawnQueue(CharacterPrefab.HumanSpeciesName, spots[random.Next(spots.Count)].WorldPosition, info, c =>
        {
            c.TeamID = CharacterTeamType.FriendlyNPC;
            guest = c;
            kinds[c.ID] = kind;
            Outfit.Wear(c, c.Inventory, (kind switch { "clown" => "clowncostume", "cult" => "cultistrobes", "separatists" => trade.Separatist, _ => trade.Coalition }).ToIdentifier(), InvSlotType.InnerClothes);
            if (kind == "clown") Outfit.Wear(c, c.Inventory, "clownmask".ToIdentifier(), InvSlotType.Head);
            if (c.AIController is HumanAIController ai && ai.ObjectiveManager.GetObjective<AIObjectiveIdle>() is { } idle) idle.Behavior = AIObjectiveIdle.BehaviorType.StayInHull;
            var name = c.Name;
            var text = string.Format(Talk.Pick(random, Pleas[kind]), name, trade.Name);
            Dialogs.Ask(c, text, ["Берём. Собирай вещи и на борт.", "Нет. Место занято, ищи другую лодку."],
                (n, by) => Answer(c, kind, n == 0, by, here));
            Ustav.Banner($"На станции кто-то просится к вам в экипаж: {name}, {(kind switch { "clown" => "клоун", "cult" => "из Церкви Хаска", "separatists" => "беженец от сепаратистов", _ => "беженец Коалиции" })}. Над ним горит значок разговора.");
            log($"станция: {name} ({trade.Name}, {kind}) просится в экипаж", Color.LightGreen);
        });
    }

    private static void Answer(Character c, string kind, bool yes, Character? by, int here)
    {
        if (c.IsDead || c.Removed) return;
        if (!yes)
        {
            c.Speak(Talk.Pick(random, Refused[kind]), identifier: $"ntcslogistics.guest.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 1);
            log($"станция: {c.Name} ({kind}) — отказали{(by is null ? "" : $" ({by.Name})")}", null);
            return;
        }
        if (GameMain.GameSession?.CrewManager is not { } crew || Submarine.MainSub is not { } sub || c.Info is not { } info) return;
        c.SetOriginalTeamAndChangeTeam(CharacterTeamType.Team1, processImmediately: true);
        info.TeamID = CharacterTeamType.Team1;
        var job = info.Job?.Prefab;
        var point = job is null ? null : WayPoint.GetRandom(SpawnType.Human, job, sub) ?? WayPoint.GetRandom(SpawnType.Human, null, sub);
        c.GiveJobItems(isPvPMode: false, point);
        c.GiveIdCardTags(point, createNetworkEvent: true);
        info.StartItemsGiven = true;
        crew.AddCharacter(c, changeItemTeams: true, createNetworkEvent: true);
        var key = Life.Key(c);
        if (kind == "clown") { clown = key; NewPair("cult", church, here); }
        else if (kind == "cult") { church = key; NewPair("clown", clown, here); }
        Ranks.NameNow(c);
        c.Speak(Talk.Pick(random, Accepted[kind]), identifier: $"ntcslogistics.guest.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 1);
        if (c.AIController is HumanAIController ai)
        {
            if (ai.ObjectiveManager.GetObjective<AIObjectiveIdle>() is { } idle && job is not null) idle.Behavior = job.IdleBehavior;
            ai.ObjectiveManager.AddObjective(new EvacuateObjective(c, ai.ObjectiveManager, sub));
        }
        // He remembers who took him in.
        if (by is not null) Esteem.Adjust(c.Name, by.Name, 25);
        log($"станция: {c.Name} ({info.Job?.Name.Value}, {kind}) принят в экипаж бесплатно", Color.LightGreen);
    }

    /// <summary>One of the two joined: with the other already here the feud starts afresh, else the other comes at the next station.</summary>
    private static void NewPair(string other, string otherKey, int here)
    {
        together = 0;
        over = false;
        settledAt = here;
        due = Aboard(otherKey) is null ? other : "";
    }

    // ---------------------------------------------------------------- the feud

    private static void UnderWay(Submarine sub)
    {
        if (over || Aboard(clown) is not { } a || Aboard(church) is not { } b)
        {
            // One of them is gone for good: his place is free for another of his kind some day.
            if (since > 60 && !over && clown.Length > 0 && church.Length > 0 && plot is null) End();
            return;
        }
        var now = Timing.TotalTime;
        if (!counted)
        {
            if (since < 40) return;
            counted = true;
            together++;
            quarrelAt = now + 20;
            // From the third crossing on: an even chance each time that one of them has had enough.
            if (together >= 3 && random.Next(2) == 0) strikeAt = now + 120 + random.Next(360);
            log($"вражда: {a.Name} (клоун) и {b.Name} (Церковь Хаска) — переход вместе {together}-й{(strikeAt > 0 ? ", один из них решился" : "")}", Color.Orange);
        }
        if (plot is not null) { Strike(sub); return; }
        if (strikeAt > 0 && now >= strikeAt && Life.Able(a) && Life.Able(b)) { strikeAt = -1; Plan(sub, a, b); return; }
        if (now < quarrelAt || Morale.Busy) return;
        if (!Life.Able(a) || !Life.Able(b) || !Life.Calm(sub) || Morale.Talking.Contains(a.ID) || Morale.Talking.Contains(b.ID)) { quarrelAt = now + 15; return; }
        quarrelAt = now + (together == 1 ? 80 : 45) + random.Next(40);
        var (from, to) = random.Next(2) == 0 ? (a, b) : (b, a);
        if (Life.SameRoom(from, to)) { Quarrel(from, to); return; }
        // He goes and finds the other: they cannot leave each other alone.
        if (from.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is GatherObjective)) return;
        var walk = new GatherObjective(from, ai.ObjectiveManager, null, to, priority: together == 1 ? 24 : 32, maxTime: 60);
        walk.OnArrive = () => { Quarrel(from, to); walk.ReleaseAt(Timing.TotalTime + 12); };
        ai.ObjectiveManager.AddObjective(walk);
    }

    private static void Quarrel(Character from, Character to)
    {
        if (Morale.Busy || !Life.Able(from) || !Life.Able(to)) return;
        var harsh = together >= 2;
        var fromClown = Life.Key(from) == clown;
        var script = new List<(Character, string)>
        {
            (from, Talk.Pick(random, fromClown ? harsh ? ClownHarsh : ClownMild : harsh ? ChurchHarsh : ChurchMild)),
            (to, Talk.Pick(random, fromClown ? harsh ? ChurchHarsh : ChurchMild : harsh ? ClownHarsh : ClownMild)),
        };
        if (harsh || random.Next(2) == 0) script.Add((from, Talk.Pick(random, together >= 3 ? Threats : harsh ? LastWord : ShortWord)));
        if (Morale.Play(script, $"вражда: клоун и Церковь Хаска, переход {together}-й", log) <= 0) return;
        Esteem.Adjust(from.Name, to.Name, harsh ? -4 : -2);
        Esteem.Adjust(to.Name, from.Name, harsh ? -4 : -2);
        // From the second crossing it comes to shoving.
        if (harsh && random.Next(3) == 0)
            Later.Invoke(() =>
            {
                if (!Life.Able(to) || !Life.SameRoom(from, to)) return;
                to.SetStun(1.5f, allowStunDecrease: false, isNetworkMessage: false);
                log($"вражда: {from.Name} толкнул {to.Name}", null);
            }, 9f);
    }

    private static readonly (string Id, string Ammo, int Count, string Say)[] Weapons =
    [
        ("revolver", "revolverround", 6, "револьвер"), ("divingknife", "", 0, "нож"), ("crowbar", "", 0, "лом"), ("smg", "smgmagazine", 1, "пистолет-пулемёт"),
        ("harpoongun", "spear", 1, "гарпунное ружьё"), ("wrench", "", 0, "гаечный ключ"), ("shotgun", "shotgunshell", 4, "дробовик"),
    ];

    private static void Plan(Submarine sub, Character a, Character b)
    {
        var (killer, victim) = random.Next(2) == 0 ? (a, b) : (b, a);
        if (killer.AIController is not HumanAIController ai) return;
        // What lies about the sub, any sort as likely as another; nothing at all — a knife out of his boot.
        (Item Item, string Say)? found = null;
        foreach (var w in Weapons.OrderBy(_ => random.Next()))
        {
            var item = Item.ItemList.FirstOrDefault(i => !i.Removed && i.Condition > 0 && i.Submarine == sub && i.Prefab.Identifier == w.Id
                && (i.GetRootInventoryOwner() is not Character holder || holder == killer));
            if (item is null) continue;
            found = (item, w.Say);
            plot = (killer, victim, w.Id, Timing.TotalTime, false);
            break;
        }
        if (found is { } f)
        {
            if (f.Item.GetRootInventoryOwner() != killer) ai.ObjectiveManager.AddObjective(new AIObjectiveGetItem(killer, f.Item, ai.ObjectiveManager, equip: true));
            log($"вражда: {killer.Name} решил убить {victim.Name}, идёт за оружием — {f.Say}", Color.OrangeRed);
        }
        else
        {
            plot = (killer, victim, "divingknife", Timing.TotalTime - 100, false);
            log($"вражда: {killer.Name} решил убить {victim.Name}", Color.OrangeRed);
        }
        killer.Speak(Talk.Pick(random, Resolve), identifier: $"ntcslogistics.feud.{killer.ID}".ToIdentifier(), minDurationBetweenSimilar: 1);
    }

    private static void Strike(Submarine sub)
    {
        if (plot is not { } p) return;
        var now = Timing.TotalTime;
        if (p.Victim.IsDead || p.Victim.Removed)
        {
            log($"вражда: {p.Victim.Name} мёртв, {p.Killer.Name} своего добился", Color.OrangeRed);
            End();
            return;
        }
        if (p.Killer.IsDead || p.Killer.Removed) { End(); return; }
        // Stopped, bound or beaten: not this time.
        if (p.Killer.IsHandcuffed || p.Killer.IsIncapacitated || now - p.Since > 300)
        {
            log($"вражда: {p.Killer.Name} не довёл дело до конца", Color.LightGreen);
            plot = null;
            return;
        }
        if (p.Killer.AIController is not HumanAIController ai) return;
        var weapon = p.Killer.Inventory?.FindItemByIdentifier(p.Weapon.ToIdentifier(), recursive: true);
        if (weapon is null)
        {
            if (now - p.Since < 60) return;
            // Could not get at it: a knife of his own.
            if (ItemPrefab.Prefabs.TryGet("divingknife".ToIdentifier(), out var knife)) Entity.Spawner?.AddItemToSpawnQueue(knife, p.Killer.Inventory);
            plot = p with { Weapon = "divingknife", Since = now };
            return;
        }
        if (ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveCombat c && c.Enemy == p.Victim)) return;
        if (Weapons.First(w => w.Id == p.Weapon) is { Ammo.Length: > 0 } gun && weapon.OwnInventory is { } mag && !mag.AllItems.Any(i => i.Condition > 0)
            && ItemPrefab.Prefabs.TryGet(gun.Ammo.ToIdentifier(), out var round))
            for (var n = 0; n < gun.Count; n++) Entity.Spawner?.AddItemToSpawnQueue(round, mag);
        if (!p.Going)
        {
            plot = p with { Going = true, Since = now };
            p.Killer.Speak(string.Format(Talk.Pick(random, Attack), Ranks.Bare(p.Victim)), identifier: $"ntcslogistics.feudgo.{p.Killer.ID}".ToIdentifier(), minDurationBetweenSimilar: 1);
            log($"вражда: {p.Killer.Name} бросился на {p.Victim.Name}, оружие — {Weapons.First(w => w.Id == p.Weapon).Say}", Color.OrangeRed);
        }
        ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(p.Killer, p.Victim, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
    }

    private static void End()
    {
        plot = null;
        over = true;
        together = 0;
        due = "";
        if (Aboard(clown) is null) clown = "";
        if (Aboard(church) is null) church = "";
    }

    // ---------------------------------------------------------------- the words

    private static readonly Dictionary<string, string[]> Pleas = new()
    {
        ["coalition"] =
        [
            "Вы с подлодки? Я {0}, {1}. Нашу станцию списали вместе с людьми, Коалиция вывезла только начальство. Денег не прошу. Возьмите на борт, работать умею.",
            "Подождите! {0}, {1}. Лодка ушла без меня, а здесь я никому не нужен. Возьмите к себе, хоть за еду и койку.",
            "Меня зовут {0}, по профессии {1}. Служба в Коалиции кончилась приговором за чужую вину. Возьмите, пока не нашли. Платить не надо.",
        ],
        ["separatists"] =
        [
            "Тише... Я {0}, {1}. От сепаратистов сюда, назад дороги нет. Заберите с собой, работать буду бесплатно.",
            "Вы ведь уходите дальше? {0}, {1}. Наших накрыли, остальных нет в живых. Мне бы только место на борту.",
            "Я {0}, {1}. Воевать за чужие слова надоело. Возьмите к себе: руки на месте, голова тоже.",
        ],
        ["clown"] =
        [
            "Хонк! Я {0}! Умею смешить, жонглировать и немного {1}. Возьмите к себе, у вас такие грустные лица! Бесплатно! Хонк!",
            "Дамы и господа, перед вами {0}! Цирк уехал, а я остался. Возьмите на борт, скучно не будет, честное клоунское!",
        ],
        ["cult"] =
        [
            "Мир вам. Я {0}. Голос из глубины велел мне ждать именно вашу лодку. Возьмите меня, я буду служить без платы.",
            "Вы тоже слышите, как она зовёт? Нет? Ещё услышите. {0}, смиренный слуга Церкви Святого Хаска. Позвольте плыть с вами.",
        ],
    };

    private static readonly Dictionary<string, string[]> Refused = new()
    {
        ["coalition"] = ["Понимаю... Удачи вам там.", "Ну что ж. Буду ждать следующую лодку."],
        ["separatists"] = ["Ладно. Вы меня не видели.", "Значит, не судьба."],
        ["clown"] = ["Хонк... Грустный хонк.", "Вот так всегда. Смеются, а на борт не берут."],
        ["cult"] = ["Глубина запомнит это.", "Вы ещё придёте к нам. Все приходят."],
    };

    private static readonly Dictionary<string, string[]> Accepted = new()
    {
        ["coalition"] = ["Спасибо! Не пожалеете. Иду на борт.", "Век не забуду. Где моя койка?"],
        ["separatists"] = ["Спасибо, товарищи. Уже иду.", "Я ваш должник. На борт!"],
        ["clown"] = ["ХОНК! Представление начинается!", "Ура! Держитесь за животы, я иду на борт!"],
        ["cult"] = ["Глубина благословит вашу лодку.", "Она была права. Иду с вами."],
    };

    private static readonly string[] ClownMild =
    [
        "Хонк! Опять наш монах с лицом утопленника! Улыбнись, тебе не идёт!", "Эй, святоша, а твой хаск умеет жонглировать? Нет? То-то же.",
        "У тебя халат наизнанку. А, он всегда такой страшный.", "Молишься червяку? А я молюсь носу. Мой хотя бы пищит!",
        "Скажи что-нибудь радостное. Хоть раз. Ну? Нет, «все умрут» не считается.",
    ];
    private static readonly string[] ChurchMild =
    [
        "Убери свой гудок, шут. Ты оскорбляешь тишину глубины.", "Твой смех пуст, как твоя голова.", "Под краской у тебя нет лица. Глубина это видит.",
        "Клоуны не слышат зова. Им шумно от самих себя.", "Замолчи. Из-за тебя я не слышу её голоса.",
    ];
    private static readonly string[] ClownHarsh =
    [
        "Ещё раз тронешь мои шары, и я завяжу тебя узлом, червеуст!", "От тебя воняет дохлым хаском! Экипаж, вы чуете? Это он!",
        "Я засуну тебе этот гудок так глубоко, что будешь хонкать на молитве!", "Твоя церковь жрёт людей, а мне говорят не шуметь?!",
        "Я видел, что вы делаете с теми, кто вам верит. Урод в рясе!",
    ];
    private static readonly string[] ChurchHarsh =
    [
        "Когда она придёт, тебя выпотрошат первым, размалёванная тварь.", "Я вырежу эту улыбку с твоего лица и отдам глубине.",
        "Ты плесень на этой лодке. Плесень счищают ножом.", "Смейся, шут. Скоро будешь булькать.", "Каждую ночь я прошу глубину забрать тебя. Она обещала.",
    ];
    private static readonly string[] ShortWord = ["Тьфу на тебя.", "Не о чем с тобой говорить.", "Иди куда шёл."];
    private static readonly string[] LastWord = ["Подойди ещё раз, и пожалеешь.", "Держитесь от меня подальше оба: ты и твоя вера.", "Когда-нибудь никто не услышит, как ты кричишь."];
    private static readonly string[] Threats = ["Спи с открытыми глазами.", "Одному из нас на этой лодке места нет.", "Я считаю дни. Твои.", "Ещё одно слово, и это слово станет последним."];
    private static readonly string[] Resolve = ["Хватит. Сегодня это кончится.", "Всё. Терпение вышло.", "Сегодня станет тихо. Навсегда."];
    private static readonly string[] Attack = ["{0}! Вот и всё!", "Сдохни, {0}!", "Молись, {0}, если успеешь!"];
}
