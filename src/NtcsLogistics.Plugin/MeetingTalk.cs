using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// What the crew talks over at its meeting, votes or no votes: the crossing just made, the dead, the machines, the guns, the wounded, the money, whom
/// to thank and whom to scold, the way ahead, and life aboard. Each point is somebody's own report with the true figures; one or two answer him, for or
/// against as they think of him, and the chair closes it.
/// </summary>
internal static class MeetingTalk
{
    private static readonly Random random = new();
    private static int lastTopic = -1;

    private static string P(params string[] lines) => lines[random.Next(lines.Length)];

    internal static void Discuss(List<(Character, string)> script, List<Character> here, Character chair, Submarine sub, List<string> dead, int most)
    {
        var from = script.Count;
        var spoke = new Dictionary<Character, int>();
        Character? Someone(Func<Character, bool>? what = null, params Character?[] not) => here.Where(c => c != chair && !not.Contains(c) && (what is null || what(c)))
            .OrderBy(c => spoke.GetValueOrDefault(c)).ThenBy(_ => random.Next()).FirstOrDefault();
        void Say(Character? c, string line) { if (c is null || script.Count - from >= most) return; spoke[c] = spoke.GetValueOrDefault(c) + 1; script.Add((c, line)); }
        // Someone answers the speaker: a friend backs him, one who cannot stand him picks at his words.
        void Answer(Character? to, string[] yes, string[] no)
        {
            if (to is null || Someone(null, to) is not { } a) return;
            Say(a, Esteem.Of(a.Name, to.Name) <= -10 || Esteem.Of(a.Name, to.Name) < 10 && random.Next(3) == 0 ? P(no) : P(yes));
        }
        string Name(Character c) => Ranks.Bare(c);

        // The dead first.
        if (dead.Count > 0)
        {
            Say(chair, $"Сначала о погибших. {string.Join(", ", dead.Take(4))}. Не будем делать вид, что так и надо. Что могли сделать иначе?");
            var one = Someone(c => c.HasJob("medicaldoctor"));
            Say(one, P("Мы шли к раненым, но не ко всем успели. Кричите сразу, где вы и что с вами, а не через минуту.", "Скажу за медиков: до одних дошли поздно, до других вовсе не дошли. Это нам урок."));
            Say(Someone(c => c.HasJob("securityofficer"), one), P("За охраной тоже вина. Внутри лодки стрелять надо с умом, люди ближе, чем кажется.", "Тварь внутри — всем в стороны, не лезьте под стволы. А мы будем смотреть, кто за ней стоит."));
        }

        // The machines.
        var broken = Item.RepairableItems.Where(i => !i.Removed && i.Submarine == sub && i.Repairables.Any(r => r.IsBelowRepairThreshold)).Select(i => i.Name).ToList();
        var engineer = Someone(c => c.HasJob("engineer"));
        var rods = Engineer.CountFuelRods(sub);
        Say(engineer, broken.Count == 0 ? P($"По машинам: всё исправно. Стержней {rods}.", $"Электрика в порядке, стержней на борту {rods}. Впервые сплю спокойно.")
            : $"По машинам: не починено {broken.Count}, хуже всего «{broken[0]}». Стержней {rods}.{(rods < 5 ? " Этого мало, нужно закупать." : "")}");
        Answer(engineer, [rods < 5 ? "Поддерживаю, без топлива мы железная банка." : "Инженерам спасибо, свет ни разу не погас надолго.", "Видел я, как вы там бегаете. Нормально работаете."],
            ["Щитки искрят весь рейс, а у вас всё хорошо?", "На словах гладко. А кто ночью в темноте лоб расшиб? Я!"]);
        var mechanic = Someone(c => c.HasJob("mechanic"), engineer);
        var holes = RkkfVisit.Leaks(sub).Count;
        Say(mechanic, holes > 0 ? $"Корпус: пробоин {holes}, до отхода заварим, если никто не будет стоять над душой." : P("Корпус целый, трюмы сухие. Прошу только люки за собой закрывать.", "Пробоин нет. Но если штурман ещё раз приложит нас о скалу, варить пойдёт сам."));
        if (Someone(c => c.HasJob("assistant")) is { } nav)
            Say(nav, holes > 0 ? P("Скалы я не заказывал. Там проход шире лодки на ладонь.", "Учту. Но и вы кричите, если видите, что жмёт к стене.") : P("Веду как могу. Лодка большая, проходы узкие.", "Обещаю держаться середины прохода."));

        // The guns and the wounded.
        var guard = Someone(c => c.HasJob("securityofficer"));
        var empty = SubCache.GetTurrets(sub).Count(t => !Guard.Explosive(t.Item) && Ammo.NothingFor(t.Item, sub));
        Say(guard, empty > 0 ? $"По орудиям: без снарядов {empty}. С пустым стволом я людей к борту не поставлю." : P("Орудия заряжены. Прошу одного: по тревоге не бегать мимо наших постов толпой.", "Снаряды есть, расчёты сработались. Тварей ближе ста метров не подпустим."));
        Answer(guard, ["Верно говорит. Стрелкам мешать нельзя.", "При вас спокойно, это правда."], ["Не подпустим… А кто тогда внутри гулял с клешнями?", "Вы бы ещё патроны по коридорам не рассыпали."]);
        var medic = Someone(c => c.HasJob("medicaldoctor"));
        var hurt = here.Where(c => c.HealthPercentage < 85).ToList();
        Say(medic, hurt.Count > 0 ? $"По здоровью: {Name(hurt[0])} мне не нравится, после собрания — ко мне.{(hurt.Count > 1 ? $" И ещё {hurt.Count - 1}." : "")}"
            : P("Все на ногах, кровь у всех взяли, кого успели. Кто не был на осмотре — жду.", "Больных нет. Меньше рома, больше сна, и так будет дальше."));
        if (hurt.Count > 0 && hurt[0] != medic) Say(hurt[0], P("Да заживёт само.", "Приду, приду. Только не иглой в плечо."));

        // Whom to thank, whom to scold.
        var deeds = here.Select(c => (Who: c, Deed: Esteem.FullDeedOf(c.Name))).Where(x => x.Deed is not null).OrderBy(_ => random.Next()).ToList();
        if (deeds.FirstOrDefault(x => !Esteem.IsBad(x.Deed!.Value.Kind) && !x.Deed.Value.Kind.StartsWith("death")) is { Who: { } good, Deed: { } g })
        {
            Say(Someone(null, good), $"Хочу отметить: {Name(good)} {g.Why.Replace("о нём хорошо говорят: ", "")}. Так и надо.");
            if (good != chair) Say(good, P("Да ладно вам, любой бы так сделал.", "Спасибо, товарищи. Приятно, что видят."));
        }
        if (deeds.FirstOrDefault(x => Esteem.IsBad(x.Deed!.Value.Kind)) is { Who: { } bad, Deed: { } b })
        {
            Say(Someone(c => Esteem.Of(c.Name, bad.Name) < 20, bad), $"А я про неприятное. {Name(bad)}: {b.Why}. Пусть объяснит.");
            if (bad != chair) Say(bad, P("Признаю. Больше не повторится.", "А вы бы на моём месте как сделали? Легко говорить сидя.", "Виноват, товарищи. Исправлюсь делом."));
            Say(chair, P("Принято. Разбирать дальше не будем, но запомним.", "Хорошо. Следующий переход покажет."));
        }

        // Life aboard.
        var topic = random.Next(Life.Length);
        if (topic == lastTopic) topic = (topic + 1) % Life.Length;
        lastTopic = topic;
        var a = Someone();
        var c2 = Someone(null, a);
        var c3 = Someone(null, a, c2);
        var voices = new[] { a, c2, c3, chair };
        for (var i = 0; i < Life[topic].Length; i++) Say(voices[i % 4], Life[topic][i]);

        // The way ahead.
        var campaign = GameMain.GameSession?.Campaign;
        var to = campaign?.Map?.SelectedLocation is { } dest && dest != campaign.Map.CurrentLocation ? dest.DisplayName.Value : null;
        Say(chair, $"Дальше.{(to is null ? "" : $" Идём в «{to}».")}{(campaign is null ? "" : $" В кассе {campaign.Bank.Balance} €.")} {P("Вопросы есть?", "Кто против маршрута?", "Все понимают, зачем туда идём?")}");
        Say(Someone(), P("Вопросов нет. Дойдём.", "Главное, чтобы обратно тоже дошли.", "Лишь бы без тварей с клешнями.", "А премия будет?"));
    }

    /// <summary>First, second, third voice, and the chair's last word.</summary>
    private static readonly string[][] Life =
    [
        ["Предлагаю вахты по камбузу. Почему посуду всегда мою я?", "Потому что ешь больше всех.", "Давайте по очереди, и список на стену.", "Список на стену. Кто пропустит — моет неделю."],
        ["У меня из шкафчика опять пропали сигары. Я никого не обвиняю, но нас тут двадцать человек.", "Может, сам выкурил и забыл?", "На станции брать — ещё ладно, а у своих — стыдно.", "У своих не берём. Вернуть до отхода, спрашивать не буду."],
        ["Можно ночью не играть на гитаре у реактора? Я после вахты сплю там рядом.", "А когда играть, если днём все стреляют?", "Пусть играет в зале, мы хоть послушаем.", "Музыка — в зале. У реактора — тишина."],
        ["Скажите честно: зачем нам опять чужой груз? Мы возим, а навар у Коалиции.", "Затем, что на топливо деньги с неба не падают.", "Груз возим, но условия пусть ставим мы, а не они.", "Берём груз, пока так. А о цене поговорим с начальником станции."],
        ["Давайте решим про ром. Перед вахтой пить нельзя, это же понятно?", "А после вахты можно?", "После вахты нужно!", "После вахты — на здоровье. Перед вахтой увижу — чугунная медаль."],
        ["Скафандров на всех не хватает. По тревоге опять двое за один дрались.", "Я не дрался, я первый взял.", "Развесить поровну у шлюзов, и вопрос закрыт.", "Механикам: проверить скафандры и развесить поровну."],
        ["Новым людям никто ничего не показывает. Человек два дня искал гальюн.", "Нашёл же.", "Закрепить за каждым новичком старого матроса.", "Правильно. Кто старший по службе, тот и водит новичка."],
        ["Я считаю, трусов нет, есть уставшие. Надо дать людям поспать между тревогами.", "Скажи это тварям, пусть приходят по расписанию.", "Две смены сделать, одна спит, другая смотрит.", "Две смены. Попробуем на этом переходе."],
    ];
}
