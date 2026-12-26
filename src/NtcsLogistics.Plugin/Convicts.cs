using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The voices of convicts and captives aboard (the prisoners of the escort mission, and strangers our people have cuffed): angry, foul-mouthed,
/// camp talk. In the speech bubble only, one at a time, every 12–30 s, by what is happening to him — loose, in the guardhouse, being led,
/// flooded, a monster at the hull. A crewman in the same room snaps back about half the time; two in one cell talk to each other.
/// </summary>
internal static class Convicts
{
    private static readonly Random random = new();
    private static double nextAt;
    private static ushort last;

    internal static void Reset()
    {
        nextAt = Timing.TotalTime + 20;
        last = 0;
    }

    private static bool Voice(Character c, Submarine sub) => c is { IsHuman: true, IsBot: true, IsDead: false, Removed: false, IsIncapacitated: false }
        && c.Submarine == sub && !c.IsOurCrew() && !Sleep.IsAsleep(c) && c.TeamID != CharacterTeamType.Team1
        && (Prisoners.Is(c) || c.IsHandcuffed);

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        if (Timing.TotalTime < nextAt || Outpost.Docked() && Level.IsLoadedOutpost) return;
        var all = Character.CharacterList.Where(c => Voice(c, sub)).ToList();
        if (all.Count == 0) { nextAt = Timing.TotalTime + 10; return; }
        nextAt = Timing.TotalTime + 12 + random.Next(18);
        var who = all.Count == 1 ? all[0] : all.Where(c => c.ID != last).OrderBy(_ => random.Next()).First();
        last = who.ID;
        var ours = Life.Crew().Where(c => Life.SameRoom(who, c)).OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, who.WorldPosition)).ToList();
        var mate = all.FirstOrDefault(c => c != who && Life.SameRoom(who, c));
        var hull = who.CurrentHull;

        if (who.IsHandcuffed && ours.Count == 0 && mate is not null && random.NextDouble() < 0.5)
        {
            var (line, answer) = Cellmates[random.Next(Cellmates.Length)];
            Say(who, line);
            Say(mate, answer, 4);
            return;
        }
        var lines = !who.IsHandcuffed ? Loose
            : hull is not null && hull.WaterPercentage > 25 ? Flood
            : Readiness.Current >= Readiness.Grade.Повышенная ? Alarm
            : who.SelectedBy is not null ? Led
            : hull is not null && hull == Brig.Room() ? Cell
            : ours.Count > 0 ? ToGuard : Cuffed;
        var near = ours.FirstOrDefault();
        var text = Talk.Pick(random, near is null ? lines.Where(l => !l.Contains("{0}")).ToArray() : lines);
        Say(who, near is null ? text : string.Format(text, Ranks.Surname(near)));
        if (ours.FirstOrDefault(c => c.IsBot && Life.Able(c) && !Morale.Talking.Contains(c.ID)) is { } guard && random.NextDouble() < 0.5)
            Say(guard, Talk.Pick(random, guard.HasJob("securityofficer") ? GuardAnswer : guard.HasJob("medicaldoctor") ? MedicAnswer : CrewAnswer), 4);
    }

    private static void Say(Character c, string text, float delay = 0) =>
        c.Speak(text, delay: delay, identifier: $"ntcslogistics.convict.{c.ID}.{delay}".ToIdentifier(), minDurationBetweenSimilar: 5);

    private static readonly string[] Cuffed =
    [
        "Браслеты сними, сука! Руки уже не чую!", "Чё вылупились, фраера? Зэка не видели?", "Жрать давайте, бля! Вторые сутки на воде держите, твари!",
        "Лодка — параша. Экипаж — параша. Европа — одна большая параша.", "Я срок мотал, когда вы ещё под стол пешком ходили, салаги!",
        "Закурить дай, начальник. Ну дай, бля, не будь гнидой.", "Да ебал я ваш устав, вашу лодку и вашего капитана!",
        "Везут, как скот. Скот хоть кормят, бля.", "Меня за банку консервов закрыли! За банку, суки! А вы тут медали носите!",
        "Ни хера вы меня не довезёте. Сдохнете все раньше.", "Эй! Поссать выведите! Или мне прямо тут?", "Сидел в ледяном карцере на Каллисто. Ваша посудина — курорт, бля.",
    ];

    private static readonly string[] ToGuard =
    [
        "Чё смотришь, {0}? Нравлюсь? Сними браслеты — познакомимся, сука.", "{0}, ты ж такая же шестёрка, только в форме!",
        "Запомнил я твою рожу, {0}. Выйду — найду.", "Руки развяжи, {0}, и поговорим, как мужики. Чё, ссышь?",
        "{0}, дай хлеба, падла. Человек же, а не собака!", "Слышь, {0}! Ключи где? По-хорошему спрашиваю, бля!",
        "Тебе платят, {0}, чтоб ты зэков пас? Хуёвая у тебя жизнь.", "Начальник, а начальник! Ты когда спать ложишься?",
        "Не подходи, {0}! Зубами порву, мне терять нехуй!", "Вертухай ты, {0}. И дети твои будут вертухаи.",
    ];

    private static readonly string[] Cell =
    [
        "Откройте, суки! Тут мертвечиной несёт!", "Это чё, морг?! Вы меня в морг засунули, твари?!", "Воздуху дайте! Дышать нечем, бля!",
        "Ладно. Стены как стены. И не такие видал.", "Начальник! Матрас где? Или я на трупах спать буду?!",
        "Я эту дверь башкой вышибу, слышите, гады?!", "Раз, два, три, четыре... Четыре стены, сука. Опять четыре стены.",
        "Пайку, бля! Пайку несите! Права знаю!", "Тут до меня кто-то ногтями по железу писал. Нехорошо писал, бля.",
        "Сидеть — не потонуть. Хотя с вами, дебилами, хер угадаешь.", "Эй, на воле! Кто дежурный? Чтоб ты сдох, дежурный!",
    ];

    private static readonly string[] Led =
    [
        "Грабли убрал! Сам пойду!", "Не толкай, сука! Не дрова везёшь!", "Куда тащишь, мразь?! Куда, спрашиваю?!",
        "Полегче, {0}! Рёбра сломаешь, козёл!", "Ну веди, веди. Все там будем, начальник.", "Руку вывернул, падла! А-а, бля!",
        "Чё, {0}, вдвоём на одного? Герои, бля!",
    ];

    private static readonly string[] Loose =
    [
        "Свобода, сука! Ну, кто первый на перо?!", "Чё, начальнички, обосрались?!", "Назад! Назад, бля! Порву!",
        "Где оружейка?! Говори, падла!", "Хер вам, а не этап! Лодка моя!", "Ну иди сюда, {0}! Иди, сука, теперь поговорим!",
        "Живым не дамся, твари!", "Ключи, быстро! Бегом, бля!",
    ];

    private static readonly string[] Flood =
    [
        "Вода, бля! Вода! Откройте, утопите же, суки!", "Я в браслетах плавать не умею, гады! Снимите!", "Вы чё, охуели?! Зэк, значит, пусть тонет?!",
        "Мама... бля... вода холодная! Выпустите!", "Начальник! Родной! Открой, я хорошо сидеть буду!", "Чтоб вы так же захлебнулись, твари!",
    ];

    private static readonly string[] Alarm =
    [
        "Чё за вой?! Чё там жрёт нас, бля?!", "Дайте ствол! Я стрелять умею лучше ваших дебилов!", "Скрипит, сука... Слышите, как скрипит?",
        "Из-за вас, гниды, тварь меня сожрёт в наручниках!", "Стреляйте, бля! Чё вы возитесь, косорукие?!", "Скафандр зэку, конечно, никто не даст. Суки.",
        "Всю жизнь от людей бегал, а сожрёт рыба. Пиздец.",
    ];

    private static readonly (string Line, string Answer)[] Cellmates =
    [
        ("За что чалишься, братан?", "За дело, бля. А ты за чужое, что ли?"),
        ("Этих хмырей всего ничего. Ночью уделаем.", "Сиди, дебил. Лодку кто поведёт, ты?"),
        ("Говорят, на станции в карцере по трое на шконку.", "Зато там рыбы стены не жрут."),
        ("Дай закурить.", "Последняя, бля. Свои иметь надо."),
        ("Слышь, а нас точно довезут?", "Мясо всегда довозят. На то оно и мясо."),
        ("Я их капитана видел. Гнида гнидой.", "Они все такие. Форму снять — такой же зэк."),
        ("Не дыши на меня, сука.", "А ты не воняй, падаль."),
        ("Мать, поди, думает, я утонул.", "И пусть думает. Ей так легче, бля."),
    ];

    private static readonly string[] GuardAnswer =
    [
        "Рот закрой, номер. Спрашивать будут — ответишь.", "Ещё слово — и дальше поедешь спящим.", "Сидеть! Не на базаре.",
        "Гавкай, гавкай. Дверь толстая.", "Ты здесь груз. Груз молчит.", "Мне приказано довезти живым. Про довольного не говорили.",
        "Угрожай, угрожай. В рапорте место есть.",
    ];

    private static readonly string[] MedicAnswer =
    [
        "Не дёргайся, я руку твою смотреть пришёл, а не характер.", "Орёшь — значит, лёгкие целы.", "Для меня ты пациент. Остальное — не ко мне.",
    ];

    private static readonly string[] CrewAnswer =
    [
        "Да заткнись ты уже!", "Скажи спасибо, что вообще везём.", "Не разговаривай с ним. Ему только этого и надо.",
        "Сам себе дорогу выбрал.", "Ну и пасть...", "Человек человеком, а орёт как тварь за бортом.",
    ];
}
