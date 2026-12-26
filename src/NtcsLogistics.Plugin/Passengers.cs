using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The passengers of the escort missions talk with our sailors: small talk, questions about the sub, and arguments when their sides differ.
/// The side is by who he is: the separatists' passengers (their «identifier» says so), the Church's and the clowns' pilgrims, all others —
/// the Coalition. In calm only, every 35–80 s, a free sailor and the passenger walk up to each other. Prisoners have their own voice
/// (<see cref="Convicts"/>).
/// </summary>
internal static class Passengers
{
    private static readonly Random random = new();
    private static double nextAt;
    private static bool announced;

    internal static void Reset()
    {
        nextAt = Timing.TotalTime + 45;
        announced = false;
    }

    internal static bool Is(Character? c) => c is { IsHuman: true, IsBot: true, IsEscorted: true } && !c.HasJob("prisoner") && !c.IsOurCrew();

    internal static string SideOf(Character c)
    {
        var id = $"{c.Info?.HumanPrefabIds.NpcSetIdentifier.Value} {c.Info?.HumanPrefabIds.NpcIdentifier.Value}".ToLowerInvariant();
        return id.Contains("separatist") ? "separatists" : id.Contains("husk") || id.Contains("cult") ? "huskcult" : id.Contains("clown") ? "clowns" : "coalition";
    }

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        if (Timing.TotalTime < nextAt) return;
        nextAt = Timing.TotalTime + 8;
        if (Morale.Busy || !Life.Calm(sub) || Level.IsLoadedOutpost) return;
        var all = Character.CharacterList.Where(c => Is(c) && !c.IsDead && !c.Removed && c.Submarine == sub).ToList();
        if (all.Count == 0) return;
        if (!announced)
        {
            announced = true;
            print($"пассажиры: {string.Join(", ", all.Select(c => $"{c.Name} ({Talk.SideName(SideOf(c))})"))}", Color.LightBlue);
        }
        var p = all.Where(c => Life.Able(c) && !Morale.Talking.Contains(c.ID) && !c.IsFriendlyNPCTurnedHostile && c.CurrentHull is not null
            && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle }).OrderBy(_ => random.Next()).FirstOrDefault();
        if (p is null) return;
        // A word to a player standing by.
        if (random.NextDouble() < 0.15 && Pastime.IdlePlayers(sub).FirstOrDefault(c => Life.SameRoom(p, c, 500)) is { } player)
        {
            nextAt = Timing.TotalTime + 40 + random.Next(40);
            Pastime.Say(p, string.Format(Talk.Pick(random, ToPlayer), Ranks.Surname(player)));
            return;
        }
        var bot = Life.Bots().Where(b => Pastime.FreeAboard(b, sub) && !b.HasJob("captain"))
            .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, p.WorldPosition) * (0.5 + random.NextDouble())).FirstOrDefault();
        if (bot?.AIController is not HumanAIController ai || p.AIController is not HumanAIController own) return;
        nextAt = Timing.TotalTime + 35 + random.Next(45);
        var stay = new GatherObjective(p, own.ObjectiveManager, null, bot, priority: 20, maxTime: 170);
        var walk = new GatherObjective(bot, ai.ObjectiveManager, null, p, priority: 20, maxTime: 150);
        stay.ReleaseAt(Timing.TotalTime + 160);
        walk.OnArrive = () =>
        {
            if (!Life.Able(p) || !Life.Able(bot)) { stay.Finish(); walk.Finish(); return; }
            var (script, what) = Script(p, bot);
            var length = Morale.Play(script, what, print);
            stay.ReleaseAt(Timing.TotalTime + length + 2);
            walk.ReleaseAt(Timing.TotalTime + length + 2);
        };
        own.ObjectiveManager.AddObjective(stay);
        ai.ObjectiveManager.AddObjective(walk);
    }

    private static (List<(Character, string)>, string) Script(Character p, Character bot)
    {
        var side = SideOf(p);
        var his = Morale.Of(bot).Side;
        var roll = random.NextDouble();
        var first = random.NextDouble() < 0.6;
        if (his != "none" && his != side && roll < 0.55)
            return (first ? Talk.Debate(random, p, side, bot, his) : Talk.Debate(random, bot, his, p, side),
                $"пассажир спорит с матросом: «{Talk.SideName(side)}» против «{Talk.SideName(his)}»");
        if (roll < 0.75 && Own.TryGetValue(side, out var own))
        {
            var (a, b, c) = own[random.Next(own.Length)];
            return ([(p, a), (bot, b), (p, c)], $"пассажир ({Talk.SideName(side)}) беседует с матросом");
        }
        var (x, y, z) = Common[random.Next(Common.Length)];
        return ([(p, x), (bot, y), (p, z)], "пассажир беседует с матросом");
    }

    private static readonly string[] ToPlayer =
    [
        "Простите, {0}, нам ещё долго?", "{0}, а этот скрип... это нормально?", "Вы тут главный, {0}? Куда мне можно, а куда нельзя?",
        "{0}, у вас не найдётся чего-нибудь горячего?", "Хорошая у вас лодка, {0}. Тесная, но хорошая.", "{0}, если что — где мой скафандр?",
    ];

    /// <summary>Passenger — sailor — passenger.</summary>
    private static readonly (string, string, string)[] Common =
    [
        ("Долго нам ещё идти?", "Сколько надо, столько и пройдём. Быстро только тонут.", "Вы умеете успокоить."),
        ("Простите, а что это скрипит?", "Корпус. Вот когда перестанет скрипеть — пугайтесь.", "Я лучше буду пугаться заранее."),
        ("Где мне сидеть, чтобы никому не мешать?", "Где сухо. И подальше от реактора.", "А где тут сухо?"),
        ("Вы не боитесь здесь работать?", "Боюсь. Каждый день. Потом иду и работаю.", "Уважаю. Я бы не смог."),
        ("А кормят у вас чем?", "Паёк. Серый, квадратный, питательный.", "Я просил еду, а вы описали переборку."),
        ("У меня на той станции дочь. Третий год не виделись.", "Довезём. Для того и плывём.", "Спасибо. Правда, спасибо."),
        ("Это правда, что там, внизу, водятся такие, что лодку глотают?", "Правда. Но нас они пока не распробовали.", "Зачем я спросил..."),
        ("Можно я тут постою? В каюте стены давят.", "Стой. Только рычаги не трогай.", "Даже дышать на них не буду."),
        ("Сколько вы уже в море?", "Перестал считать, когда счёт пошёл на пробоины.", "И сколько пробоин?"),
        ("Я заплатил за билет как за первый класс!", "Это он и есть. Во втором классе вода по колено.", "Возмутительно. И убедительно."),
    ];

    private static readonly Dictionary<string, (string, string, string)[]> Own = new()
    {
        ["coalition"] =
        [
            ("У вас документы на груз в порядке? На станции спросят.", "У нас порядок в отсеках. А бумаги у капитана.", "Вот с бумаг порядок и начинается."),
            ("На коалиционных судах у пассажиров отдельная палуба.", "А у нас отдельное ведро. На случай течи.", "Я напишу об этом в отзыве."),
            ("Говорят, на Европе неспокойно. Патрулей надо больше.", "Патрулей хватает. Фильтров не хватает.", "Без патрулей и фильтры разворуют."),
            ("Пошлины опять подняли. Но это временно, нам объяснили.", "Десятый год временно.", "Зато стабильно."),
            ("Я из администрации. Мелкий чиновник, ничего особенного.", "Главное, чтобы на лодке не командовали.", "Что вы, я только замечу, что огнетушитель просрочен."),
        ],
        ["separatists"] =
        [
            ("Коалиционных на борту нет? Можно говорить свободно?", "Говори. У нас и переборки свои.", "Хорошо у вас. На станции и переборки доносят."),
            ("Мой брат погиб в Тормсдейле. Его так и не нашли.", "Земля... то есть лёд ему пухом.", "Вот за него я и еду."),
            ("Окраина кормит всю Европу, а сама сидит на водорослях.", "Знаем. Мы туда грузы возим.", "Возите чаще. И не через их таможню."),
            ("Меня уже дважды снимали с рейса. Фамилия не понравилась.", "Нам фамилии без разницы. Лишь бы в реактор не лез.", "Первые нормальные люди за месяц."),
            ("Когда-нибудь станции сами будут решать, кому открывать шлюз.", "Когда-нибудь и лодки будут не течь.", "Одно другому не мешает, товарищ."),
        ],
        ["huskcult"] =
        [
            ("Вы слышите, как она поёт? Бездна.", "Это компрессор.", "Для неверующего и гимн — компрессор."),
            ("Не бойтесь перемены, моряк. Тело — лишь скафандр.", "Мой меня устраивает. И не лижите мне перчатку.", "Время придёт."),
        ],
        ["clowns"] =
        [
            ("А почему вы все такие серьёзные? Тонем?", "Нет.", "Тогда улыбайтесь! А если да — тем более!"),
            ("Хотите, я гудну?", "Не надо.", "Гудок не спрашивает. Он случается."),
        ],
    };
}
