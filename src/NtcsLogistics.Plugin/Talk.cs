using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// What our sailors say: stories of what they lived through, their fears, and politics. The factions' theses follow the game's lore:
/// the Coalition (an autocratic, bureaucratic power born of a trade pact, keeping order by force and by supply lines), the
/// separatists (out of the Jovian People's Movement; the Tormsdale disaster before the election; power back to Europa's people),
/// the Husk church (the parasite as humanity's next step), the clowns (the Honkmother, laughter, chaos), the Descendants (the
/// technocratic, body-modified heirs of the first settlers, with alien technology) — and the RKKF, Marxists.
/// </summary>
internal static class Talk
{
    /// <summary>The extra lines of <see cref="TalkMore"/> joined in.</summary>
    static Talk()
    {
        Merge(Thesis, TalkMore.Thesis);
        Merge(Critique, TalkMore.Critique);
        Merge(RedCritique, TalkMore.RedCritique);
        Merge(Told, TalkMore.Told);
        Merge(Panic, TalkMore.Panic);
        Agree = [.. Agree, .. TalkMore.Agree];
        Shrug = [.. Shrug, .. TalkMore.Shrug];
        Closer = [.. Closer, .. TalkMore.Closer];
        Quiet = [.. Quiet, .. TalkMore.Quiet];
        Sympathy = [.. Sympathy, .. TalkMore.Sympathy];
    }

    private static void Merge(Dictionary<string, string[]> into, Dictionary<string, string[]> more)
    {
        foreach (var (k, v) in more) into[k] = into.TryGetValue(k, out var old) ? [.. old, .. v] : v;
    }

    /// <summary>Small talk, or talk of the speaker's trade (when he has one with lines).</summary>
    internal static List<(Character, string)> Chat(Random r, Character a, Character b)
    {
        var job = a.Info?.Job?.Prefab.Identifier.Value;
        var (line, answer) = job is not null && TalkMore.Trade.TryGetValue(job, out var trade) && r.NextDouble() < 0.45
            ? trade[r.Next(trade.Length)]
            : TalkMore.SmallTalk[r.Next(TalkMore.SmallTalk.Length)];
        return [(a, line), (b, answer)];
    }
    internal static string Pick(Random r, IReadOnlyList<string> lines) => lines[r.Next(lines.Count)];

    internal static string PickSide(Random r)
    {
        var roll = r.NextDouble();
        return roll switch
        {
            < 0.28 => "rkkf",
            < 0.48 => "coalition",
            < 0.66 => "separatists",
            < 0.74 => "descendants",
            < 0.81 => "clowns",
            < 0.86 => "huskcult",
            _ => "none",
        };
    }

    internal static string SideName(string side) => side switch
    {
        "rkkf" => "РККФ",
        "coalition" => "Коалиция",
        "separatists" => "сепаратисты",
        "descendants" => "Потомки",
        "clowns" => "Дети красного носа",
        "huskcult" => "Церковь Хаска",
        _ => "вне политики",
    };

    internal static string FearName(string fear) => fear switch
    {
        "water" => "страх воды",
        "outside" => "страх выходить наружу",
        "fire" => "страх огня",
        "monsters" => "страх тварей",
        "husk" => "страх хасков",
        _ => fear,
    };

    // ---------------------------------------------------------------- politics

    private static readonly Dictionary<string, string[]> Thesis = new()
    {
        ["coalition"] =
        [
            "Без Коалиции Европа давно ушла бы на дно. Кто держит линии поставок? Кто гоняет пиратов? То-то.",
            "Порядок — это не тирания. Когда вокруг вода и твари, нужен один штурвал, а не сто советов.",
            "Каждый аванпост жив, пока идут конвои Коалиции. Всё остальное — разговоры.",
            "После Великого Молчания именно Коалиция не дала людям перегрызть друг другу глотки.",
            "Сепаратисты стреляют, сектанты сеют заразу, а Коалиция строит. Выбор, по-моему, очевиден.",
            "Я за закон. Пусть строгий, зато один для всех.",
        ],
        ["separatists"] =
        [
            "Европа должна принадлежать тем, кто на ней живёт, а не горстке капитанов в Новом Япетусе.",
            "Народное движение хотело честных выборов. Ответом стал Тормсдейл. После такого о мирных методах не говорят.",
            "Свободные колонии сами решают, кому продавать руду и с кем торговать. Вот и всё, чего мы хотим.",
            "Нас называют террористами те, кто перекрывает поставки целым городам. Смешно, правда?",
            "Власть — людям Европы. Вся наша программа в одной строке.",
            "Ни одна станция не должна жить на коленях перед Коалицией.",
        ],
        ["rkkf"] =
        [
            "Реакторы, шахты, верфи — всё это построили рабочие руки. Значит, и принадлежать оно должно тем, кто работает.",
            "Коалиция и сепаратисты спорят, кто будет хозяином. А мы говорим: хозяев не будет. Будет флот трудящихся.",
            "На наших лодках говорят на пяти языках, и никто никого не делит. Пролетариям Европы нечего делить.",
            "От каждого — по способности, каждому — по потребности. На любом корабле РККФ так и живут: кислород не продают.",
            "Монстры не спрашивают паспорт. Против Европы мы выстоим только вместе, как класс, а не как торгаши.",
            "Кто стоит у реактора, тот и решает, куда идёт лодка. Вот что такое советская власть под водой.",
            "Капитал и под водой капитал: одни дышат в каюте, другие режут руду за бортом. Это надо менять.",
        ],
        ["huskcult"] =
        [
            "Хаск — не болезнь, а следующий шаг. Европа сама показывает, каким должен стать человек.",
            "Вы боитесь давления, холода и тьмы. Причастившиеся не боятся ничего.",
            "Рано или поздно Европа заберёт нас всех. Церковь лишь предлагает принять это осознанно.",
            "Скафандр — это клетка. Истинная свобода — дышать водой.",
        ],
        ["clowns"] =
        [
            "Хонк! Когда всё тонет, смеяться — единственное разумное занятие.",
            "Хонкомать видит всех. Особенно тех, кто слишком серьёзен.",
            "Вы делите власть, а мы раздаём радость. И кто из нас после этого нормальный?",
            "Красный нос — лучший скафандр для души.",
        ],
        ["descendants"] =
        [
            "Первые поселенцы ушли вглубь не просто так. Потомки сохранили знания, которые остальные растеряли.",
            "Решает технология. Тело с имплантами переживёт любое давление.",
            "Пока вы делите аванпосты, Потомки изучают то, что оставили древние.",
            "Человек слаб. Человек с имплантами и древней технологией — уже нет.",
        ],
    };

    private static readonly Dictionary<string, string[]> Critique = new()
    {
        ["coalition"] =
        [
            "Один закон для всех? Скажи это колониям, которым Коалиция перекрыла поставки за непокорность.",
            "Ваш порядок держится на страхе. Кто спорит, того отрезают от кислорода и еды.",
            "Тормсдейл тоже был «несчастным случаем»? За пару недель до выборов?",
            "Коалиция бережёт не людей, а статус-кво. Капитаны наверху сыты, а мы дышим через фильтр.",
            "Бюрократы делят каждый грамм руды, а потом удивляются, почему люди уходят к сепаратистам.",
        ],
        ["separatists"] =
        [
            "Свобода свободой, а взорванный конвой — это голодная станция. Кто за это ответит?",
            "Говорите о народе, а на деле — те же пираты, только с флагом.",
            "Независимые колонии? Без общей логистики половина из них не протянет и года.",
            "Ваши вожди уже сейчас спорят, кто будет новым хозяином. Людям от этого не легче.",
        ],
        ["rkkf"] =
        [
            "Красный флот, красный флот... А кто вам дал право стрелять по патрулям Коалиции?",
            "Общее — значит ничьё. Кто будет чинить насос, если за это не платят?",
            "Комиссар на каждой лодке — та же бюрократия, только с песнями.",
            "Обещаете рай, а своих аванпостов так и не построили.",
            "Пять языков на борту — пять мнений. Как вы вообще договариваетесь?",
        ],
        ["huskcult"] =
        [
            "Я видел «причастившихся». Это не следующий шаг, это ходячие трупы.",
            "Сектанты подкидывают яйца в вентиляцию, а потом рассуждают о спасении.",
            "Хочешь эволюции — учись, а не скармливай себя паразиту.",
        ],
        ["clowns"] =
        [
            "У тебя опять в кармане банановая кожура и детонатор? Держись подальше от реактора.",
            "Шутки шутками, а на половине затонувших лодок находят клоунов.",
            "Гудеть в клаксон посреди шлюза — это не философия.",
        ],
        ["descendants"] =
        [
            "Потомки полвека сидели в своих норах, а теперь пришли учить нас жить.",
            "Чужие технологии в голове? Спасибо, мне своей головы хватает.",
            "Технократия — это когда вместо капитанов правят инженеры, которые никого не слушают.",
        ],
    };

    /// <summary>The RKKF man's own angle on each side (class, ownership, religion as opium).</summary>
    private static readonly Dictionary<string, string[]> RedCritique = new()
    {
        ["coalition"] =
        [
            "Коалиция — это просто правление собственников. Капитаны владеют верфями, а мы им продаём свои руки.",
            "Вы называете порядком то, что одни распределяют, а другие работают. Это классовое господство, а не порядок.",
        ],
        ["separatists"] =
        [
            "Вы меняете одного хозяина на другого. Пока шахты в частных руках, никакой свободы не будет.",
            "Независимость станций — это свобода местных богачей. Рабочему на руднике всё равно, чей флаг над ним.",
        ],
        ["huskcult"] =
        [
            "Религия — опиум для народа, а ваша — ещё и в самом прямом смысле паразит.",
            "Вы утешаете людей смертью, потому что не хотите менять жизнь.",
        ],
        ["clowns"] = ["Смех — оружие, не спорю. Но если смеяться вместо борьбы, хозяева будут смеяться последними."],
        ["descendants"] =
        [
            "Технология должна принадлежать всем, а не касте модифицированных избранных.",
            "Импланты для немногих — это та же лестница, только из титана.",
        ],
    };

    private static readonly string[] Agree =
    [
        "Верно говоришь.", "Вот-вот, и я о том же.", "Золотые слова.", "Хоть один здравомыслящий на борту.",
    ];

    private static readonly string[] Shrug =
    [
        "Мне бы твои заботы. Лишь бы насосы работали и паёк давали.",
        "Политика — для тех, кто не стоит вахту.",
        "Говори, говори. Я пока скафандр проверю.",
    ];

    private static readonly string[] Closer =
    [
        "Ладно. Каждый остаётся при своём, а вахта сама себя не отстоит.",
        "Спорить с тобой — что воду из пробитого отсека вёдрами черпать.",
        "Вернёмся к этому на следующей стоянке.",
        "Посмотрим, что ты скажешь, когда твои же тебя и сдадут.",
        "Хоть в одном мы согласны: твари за бортом хуже нас обоих.",
    ];

    private static string Against(Random r, string speakerSide, string target) =>
        speakerSide == "rkkf" && RedCritique.TryGetValue(target, out var red) && r.NextDouble() < 0.6 ? Pick(r, red) : Pick(r, Critique[target]);

    internal static List<(Character, string)> Agitation(Random r, Character a, string side, Character? b, string? sideB)
    {
        // To one of another side: a thesis, his objection to it, and the answer to the objection.
        if (b is not null && sideB is not null and not "none" && sideB != side && r.NextDouble() < 0.7)
            return Distinct(TalkDebate.Exchange(r, a, side, b, sideB));
        var lines = new List<(Character, string)> { (a, r.NextDouble() < 0.5 ? TalkDebate.Thesis(r, side) : Pick(r, Thesis[side])) };
        if (b is null) { lines.Add((a, r.NextDouble() < 0.5 ? TalkDebate.Thesis(r, side) : Pick(r, Thesis[side]))); return Distinct(lines); }
        if (sideB == side) lines.Add((b, Pick(r, Agree)));
        else if (sideB is null or "none") lines.Add((b, Pick(r, Shrug)));
        else lines.Add((b, Against(r, sideB, side)));
        return Distinct(lines);
    }

    /// <summary>A debate: argued point by point (<see cref="TalkDebate"/>); now and then the old free-form exchange of jabs.</summary>
    internal static List<(Character, string)> Debate(Random r, Character a, string sideA, Character b, string sideB) =>
        r.NextDouble() < 0.8 ? TalkDebate.Debate(r, a, sideA, b, sideB) : Jabs(r, a, sideA, b, sideB);

    private static List<(Character, string)> Jabs(Random r, Character a, string sideA, Character b, string sideB) => Distinct(
    [
        (a, Pick(r, Thesis[sideA])),
        (b, Against(r, sideB, sideA)),
        (a, Against(r, sideA, sideB)),
        (b, Pick(r, Thesis[sideB])),
        (a, Pick(r, Thesis[sideA])),
        (b, Pick(r, Closer)),
    ]);

    private static List<(Character, string)> Distinct(List<(Character, string)> lines) =>
        lines.Where((l, i) => lines.FindIndex(o => o.Item2 == l.Item2) == i).ToList();

    // ---------------------------------------------------------------- stories

    private static readonly Dictionary<string, string[]> Told = new()
    {
        ["flood"] =
        [
            "В прошлом рейсе меня залило в отсеке «{0}» по самую шею. До сих пор слышу, как вода шумит в вентиляции.",
            "Нас тогда затопило в «{0}». Я стоял по горло в ледяной воде и думал: всё, конец.",
        ],
        ["drowning"] =
        [
            "Я был под водой без маски. В «{0}». Лёгкие горели, а люк не открывался. Не знаю, как выплыл.",
            "Меня накрыло с головой — без скафандра. С тех пор не могу даже в душ спокойно зайти.",
        ],
        ["outside"] =
        [
            "Вышел за борт — и тут из темноты на меня кинулось что-то. Еле дотянул до шлюза.",
            "Меня снаружи чуть не сожрали. {0}, кажется. Видел только зубы.",
        ],
        ["fire"] = ["В «{0}» был пожар. Дым такой, что своих рук не видел.", "Тушил огонь в «{0}». Огнетушитель кончился раньше, чем пламя."],
        ["burn"] = ["Ожоги после пожара до сих пор ноют. Медик сказал, шрамы останутся."],
        ["wounded"] = ["Меня в прошлый раз так разорвало, что медик полчаса зашивал.", "Я весь рейс провалялся в медотсеке. Думал, не встану."],
        ["knockedout"] = ["Очнулся в медотсеке, а как туда попал — не помню.", "Меня вырубило. Очнулся уже на столе, а надо мной медик с пилой."],
        ["neardeath"] = ["У меня сердце остановилось. Медик откачал. Я видел свет — и знаешь, он был холодный.", "Я был мёртв. Пару минут, но был."],
        ["husk"] = ["Во мне хаск сидел. Я чувствовал, как он шевелится. Хорошо, вовремя антипаразитарное вкололи."],
        ["killed"] = ["Пришлось стрелять в {0}. Человек всё-таки. Не по себе мне до сих пор."],
        ["arrested"] = ["Меня свои же в наручники заковали. Позорище на весь флот."],
        ["monsters"] = ["{0} бился прямо в корпус. Я слышал скрежет через переборку и не мог пошевелиться."],
        ["lostfriend"] = ["{0} не вернулся из прошлого рейса. Хороший был парень.", "Всё не могу поверить, что {0} больше нет."],
    };

    private static readonly string[] Quiet =
    [
        "Спокойный был рейс. Даже скучно.", "Ничего не случилось. Так бы всегда.", "Тихо прошли. Я уж и не помню, когда так было.",
    ];

    private static readonly string[] Sympathy =
    [
        "Да уж, досталось тебе.", "Главное — живой. Остальное заживёт.", "Держись. Европа всех нас проверяет.",
        "Слушай, после такого и правда не по себе будет.",
    ];

    private static readonly string[] Mourning = ["Светлая память. Мы его не забудем.", "Помянем. Он своё отстоял."];

    private static readonly string[] OneUp = ["Это ещё что. У меня было хуже.", "Ха, знакомо. Со мной тоже было."];

    private static readonly string[] EndStory =
    [
        "Ну, за то, что живы.", "Ладно, пойду проверю скафандр.", "Главное, что мы все здесь. Почти все.",
    ];

    /// <summary>Owning up to a fear, among friends.</summary>
    private static readonly Dictionary<string, string[]> Confess = new()
    {
        ["water"] = ["Я теперь воды боюсь. Смешно: подводник — и боится воды.", "Как вижу воду на палубе, руки трясутся. Ничего не могу с собой сделать."],
        ["outside"] = ["Скажу честно: наружу я больше не выйду, хоть под трибунал.", "Снаружи темно, и там что-то есть. Не пойду, не уговаривай."],
        ["fire"] = ["От запаха гари меня до сих пор мутит."],
        ["monsters"] = ["Я теперь на каждый скрежет оборачиваюсь. Каждый раз кажется, что оно снова рядом."],
        ["husk"] = ["Мне снятся хаски. Каждую ночь. Как они стоят и смотрят, а лица уже не их.", "Если меня заразят — пристрелите. Я серьёзно."],
    };

    private static string Tell(Random r, (string Kind, string Detail) e) =>
        Told.TryGetValue(e.Kind, out var lines) ? string.Format(Pick(r, lines), string.IsNullOrEmpty(e.Detail) ? "это" : e.Detail) : Pick(r, Quiet);

    internal static List<(Character, string)> Story(Random r, Character a, Morale.Sailor sa, Character b, Morale.Sailor sb)
    {
        var lines = new List<(Character, string)>();
        var ea = sa.Events.Count > 0 ? sa.Events[^Math.Min(sa.Events.Count, 1 + r.Next(Math.Min(3, sa.Events.Count)))] : default;
        if (ea.Kind is null)
        {
            lines.Add((a, Pick(r, Quiet)));
            if (sb.Events.Count > 0) lines.Add((b, $"{Pick(r, OneUp)} {Tell(r, sb.Events[^1])}"));
            else lines.Add((b, "Тьфу-тьфу-тьфу. Не сглазь."));
            return lines;
        }
        lines.Add((a, Tell(r, ea)));
        if (ea.Kind == "lostfriend") lines.Add((b, Pick(r, Mourning)));
        else if (sb.Events.Count > 0 && r.NextDouble() < 0.5) lines.Add((b, $"{Pick(r, OneUp)} {Tell(r, sb.Events[^1])}"));
        else lines.Add((b, Pick(r, Sympathy)));
        var fear = sa.Fears.Where(f => Confess.ContainsKey(f.Key)).OrderByDescending(f => f.Value).Select(f => f.Key).FirstOrDefault();
        lines.Add((a, fear is not null ? Pick(r, Confess[fear]) : Pick(r, EndStory)));
        return Distinct(lines);
    }

    // ---------------------------------------------------------------- what the crew thinks of each other

    internal static string StandingWord(float s) => s switch
    {
        >= 50 => "Вас уважают: о вас говорят с теплом.",
        >= 20 => "К вам хорошо относятся.",
        > -20 => "Отношение ровное.",
        > -50 => "Вами недовольны. О вас ворчат за спиной.",
        _ => "Вас ненавидят. Ещё немного — и экипаж потребует вашей крови.",
    };

    private static readonly string[] Praise =
    [
        "{0} — золотой человек. Он {1}.", "Слышал? {0} {1}. Таких бы побольше на флоте.", "С {0} хоть в бездну. Он {1} — и даже не хвастался.",
    ];
    private static readonly string[] Approve = ["{0} нормальный, работу свою знает.", "К {0} претензий у меня нет."];
    private static readonly string[] Complain =
    [
        "{0} опять отличился: {1}. Сколько можно?", "На {0} надежды никакой. Он {1}, и это не в первый раз.", "Ты слышал, что {0} {1}? Я бы с ним в один шлюз не полез.",
    ];
    private static readonly string[] Curse =
    [
        "Будь он проклят, {0}. Он {1}.", "Я {0} руки не подам. После того как он {1} — никогда.", "Если {0} ещё раз выйдет на вахту, я за себя не ручаюсь.",
    ];
    private static readonly string[] AgreeAbout = ["Согласен.", "Чистая правда.", "Вот и я так думаю."];
    private static readonly string[] DefendWorse = ["Не наговаривай. {0} своё дело знает.", "Да ладно тебе, {0} не так уж плох."];
    private static readonly string[] DoubtBetter = ["Ага, как же. Ты его плохо знаешь.", "Хвали, хвали. Посмотрим, как он себя в следующем рейсе покажет."];

    /// <summary>
    /// A tells B what he thinks of S; B answers by his own view. With a deed of a known kind, A retells it as a rumour and adds his
    /// own verdict.
    /// </summary>
    internal static List<(Character, string)> Gossip(Random r, Character a, Character b, string subject, float aView, float bView, string? deed,
        string? kind = null, string? about = null)
    {
        var answerLine = Math.Sign(aView) == Math.Sign(bView) || Math.Abs(bView) < 10 ? Pick(r, AgreeAbout)
            : aView < 0 ? string.Format(Pick(r, DefendWorse), subject) : Pick(r, DoubtBetter);
        if (kind is not null && TalkDeeds.Rumor.TryGetValue(kind, out var rumours) && r.NextDouble() < 0.75)
        {
            var told = string.Format(Pick(r, rumours), subject, about ?? "");
            var verdict = TalkDeeds.Verdict(r, aView);
            return [(a, verdict.Length > 0 ? $"{told} {verdict}" : told), (b, answerLine)];
        }
        var what = deed ?? "делает что хочет";
        var line = aView switch
        {
            >= 40 => string.Format(Pick(r, Praise), subject, what),
            >= 20 => string.Format(Pick(r, Approve), subject),
            <= -50 => string.Format(Pick(r, Curse), subject, what),
            _ => string.Format(Pick(r, Complain), subject, what),
        };
        var answer = Math.Sign(aView) == Math.Sign(bView) || Math.Abs(bView) < 10 ? Pick(r, AgreeAbout)
            : aView < 0 ? string.Format(Pick(r, DefendWorse), subject) : Pick(r, DoubtBetter);
        return [(a, line), (b, answer)];
    }

    private static readonly string[] Mourn = ["Жаль {0}. Хороший был моряк.", "Не могу поверить, что {0} больше нет.", "Помянем {0}. Он своё отстоял."];
    private static readonly string[] Grieve =
    [
        "{0} был мне как брат. Я... я не знаю, как дальше без него.", "Мы с {0} с первого дня вместе. А теперь его койка пустая.",
        "Я обещал {0}, что мы вместе увидим настоящее небо. Не сдержал.",
    ];
    private static readonly string[] Cold =
    [
        "Врать не буду: не любил я {0}. Но смерти никому не желал.", "{0}? Что ж. Плакать не стану.", "Туда ему и дорога. Ладно, молчу.",
    ];
    internal static readonly string[] Vengeance =
    [
        "Ты убил {1}! Сдохни, {0}!", "{0}! Это тебе за {1}!", "За {1} ты ответишь, {0}. Прямо сейчас.",
    ];
    private static readonly string[] Scold = ["А всё потому, что {0} {1}.", "Скажу прямо: {0} {1}. Это на его совести."];
    private static readonly string[] Damn = ["Будь он проклят, {0}. Это он {1}.", "{0} {1}. Я ему этого никогда не прощу."];

    /// <summary>Mourning a dead crewmate, and blaming whoever is to blame — as hard as the speaker thinks of him.</summary>
    internal static List<(Character, string)> MournDeath(Random r, Character a, Character b, string victim, string? culprit, string why, float aView,
        float victimView = 0)
    {
        var grief = victimView >= 50 ? Grieve : victimView <= -30 ? Cold : Mourn;
        var lines = new List<(Character, string)> { (a, string.Format(Pick(r, grief), victim)) };
        // He did not like the dead man: no curses for whoever is to blame.
        if (victimView <= -30) aView = Math.Max(aView, 0);
        if (culprit is not null && aView <= -50) lines.Add((a, string.Format(Pick(r, Damn), culprit, why)));
        else if (culprit is not null && aView <= -15) lines.Add((a, string.Format(Pick(r, Scold), culprit, why)));
        lines.Add((b, Pick(r, ["Светлая память.", "Мы его не забудем.", "Европа забирает лучших."])));
        return lines;
    }

    internal static readonly string[] StrikeChant =
    [
        "Долой {0}! Не выйдем на вахту, пока он на борту!", "Списать {0}! На органы его!", "Мы не будем работать рядом с {0}. Хватит!",
    ];
    internal static readonly string[] Verdict =
    [
        "Экипаж своё сказал. {0} — под трибунал. Медика ко мне.", "Воля экипажа — закон. {0} списан из флота.",
    ];
    internal static readonly string[] Mutiny = ["Капитан {0} нас губит! Бей его!", "Хватит! {0} больше не капитан!"];
    internal static readonly string[] Brawl = ["Всё, {0}, ты допрыгался!", "Я давно хотел это сделать, {0}.", "{0}, сейчас ты за всё ответишь!"];

    internal static readonly string[] Threat =
    [
        "{0}, отставить! Выполнять приказ, или пойдёшь под расстрел!", "Матрос {0}! Страх — не повод для саботажа. Наружу, живо, или под трибунал!",
    ];
    internal static readonly string[] Yield = ["Есть... Есть, товарищ капитан. Иду.", "Ладно. Ладно! Иду, только не смотрите так."];
    internal static readonly string[] Resist = ["Хоть расстреливайте — не пойду!", "Не могу, капитан. Хоть режьте."];

    // ---------------------------------------------------------------- fear at work

    internal static readonly Dictionary<string, string[]> Panic = new()
    {
        ["water"] = ["Вода! Опять вода! Вытащите меня отсюда!", "Не могу... не могу дышать, когда вода по колено.", "Только не снова. Только не затопление."],
        ["outside"] = ["Быстрее, быстрее, обратно в шлюз...", "Здесь что-то есть. Я чувствую, оно смотрит.", "Зачем я вышел... зачем я только вышел..."],
        ["fire"] = ["Пожар! Я не могу, не могу на это смотреть!", "Опять огонь... только не это."],
        ["monsters"] = ["Слышите? Оно опять где-то рядом.", "Я не выдержу ещё одной атаки.", "Пусть оно уйдёт. Пожалуйста, пусть уйдёт."],
        ["husk"] = ["Хаск! Не подпускайте его! Не дайте ему меня коснуться!", "Я видел, что они делают с людьми... Только не я, только не так.",
            "Где антипаразитарное?! У кого антипаразитарное?!"],
    };

    internal static readonly string[] RefuseOutside =
    [
        "Наружу не пойду. Там темно, и там что-то есть.", "Пусть кто-нибудь другой. Я снаружи чуть не погиб.",
    ];

    internal static readonly string[] RefuseWater = ["За борт? Нет. Я в воду больше не полезу.", "Хоть расстреляйте — в воду не пойду."];
}
