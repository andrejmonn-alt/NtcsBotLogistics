namespace NtcsLogistics;

/// <summary>The lines of <see cref="Nicknames"/>, <see cref="Favours"/>, <see cref="Games"/>, <see cref="Feasts"/> and of the last words (<see cref="Kin"/>).</summary>
internal static class TalkPastime
{
    internal static readonly string[] NickGiven =
        ["Слыхали, мужики? {0} у нас теперь — {1}!", "Всё, {0}, решено. Отныне ты — {1}.", "{0}? Нет такого. Есть {1}!", "Экипаж посовещался: {0} теперь зовётся {1}."];
    internal static readonly string[] NickTaken = ["{0}? Ну, хоть не хуже.", "{0}... А что, мне нравится.", "Кто это придумал? Ладно, пусть будет {0}.", "Вот прицепится теперь: {0}."];

    // requests ({0} the player, {1} the thing)
    internal static readonly string[] AskThing =
        ["{0}, выручи: принеси «{1}». Самому не отойти.", "{0}, будь другом. «{1}» бы мне. Где-то на борту точно лежит.", "Слушай, {0}, раздобудь мне «{1}», а? В долгу не останусь.", "{0}, если пойдёшь мимо ящиков — захвати «{1}»."];
    internal static readonly string[] AskFix =
        ["{0}, глянь «{1}», а? Душа не на месте.", "{0}, «{1}» дышит на ладан. Почини, прошу.", "Слушай, {0}, у тебя руки откуда надо растут. «{1}» посмотришь?"];
    internal static readonly string[] Thanks = ["Вот спасибо, {0}! Не забуду.", "{0}, выручил! С меня причитается.", "Не думал, что вспомнишь. Спасибо, {0}.", "Вот это я понимаю — товарищ. Спасибо, {0}."];
    internal static readonly string[] Forgotten = ["Ладно, {0}. Сам как-нибудь.", "Забыл, значит. Ну, бывает, {0}.", "Проехали, {0}. Уже не надо."];
    internal static readonly string[] FixedByOthers = ["{0}, отбой: «{1}» уже починили.", "{0}, не ходи, «{1}» уже в порядке."];

    // loans
    internal static readonly string[] Lend = ["{0}, держи «{1}». На стоянке вернёшь.", "Возьми, {0}, «{1}». В долг, до станции. Вещь моя, береги.", "{0}, тебе «{1}» нужнее. Но только взаймы!"];
    internal static readonly string[] DebtDue = ["{0}, мы на станции. Где мой «{1}»?", "{0}, должок. «{1}», помнишь?", "Ну что, {0}, вернёшь «{1}»?"];
    internal static readonly string[] DebtBack = ["Вернул! Уважаю, {0}.", "«{1}», родной. Спасибо, {0}.", "Слово держишь, {0}. Обращайся."];
    internal static readonly string[] DebtLost = ["Плакал мой «{1}». Больше ничего не дам, {0}.", "Ну, {0}, запомню я тебе «{1}».", "Взял и не вернул. Вот ты какой, {0}."];

    // dominoes
    internal static readonly string[] DominoCall = ["Мужики, в домино?", "Кто в козла? На сигареты.", "Партию в домино, пока тихо?"];
    internal static readonly string[] DominoInvite = ["{0}, садись к нам, раздадим и на тебя!", "{0}, не стой над душой. Садись, сыграем!"];
    internal static readonly string[] DominoStart = ["У кого дубль один-один? Заходи.", "Ставка — сигарета. Поехали.", "Мешаю. Не подглядывать!"];
    internal static readonly string[] DominoMove =
    [
        "Пять-три. Думай теперь.", "Пусто-пусто. Как в кошельке после аванпоста.", "Еду.", "Опять мимо...", "Дубль! Ага!", "Не стучи так, реактор разбудишь.",
        "Ты чего так долго? Это домино, а не навигация.", "Шесть-четыре. Закрывай, если смелый.", "Кто считал пятёрки? Я считал.", "Рыба! ...Нет, показалось.",
        "Хожу. И не вздыхай.", "Вот это поворот.", "Молчу, молчу. Но улыбаюсь.",
    ];
    internal static readonly string[] DominoWon = ["Рыба! Плати, {0}.", "Козёл, {0}! С тебя сигарета.", "Всё, кончил. {0}, гони сигарету."];
    internal static readonly string[] DominoPlayerWon = ["Ну, {0}, ну даёшь. Обыграл.", "{0}, ты где так наловчился? Твоя взяла."];
    internal static readonly string[] DominoPay = ["Держи, {0}. Заслужил.", "Бери, {0}. В следующий раз отыграюсь."];
    internal static readonly string[] NothingToPay = ["{0}, курева нет. За мной должок.", "Пусто в карманах, {0}. Потом сочтёмся."];
    internal static readonly string[] DominoSore = ["{0}, ты мухлевал! Я видел!", "Да ну вас с вашим домино. {0} кости метит.", "Больше с {0} не сажусь."];
    internal static readonly string[] DominoBroken = ["Бросай кости, потом доиграем!", "Всё, партия закрыта. Не до того."];
    internal static readonly string[] StakePaid = ["Проиграл и заплатил. Уважаю, {0}.", "Приятно иметь дело, {0}."];
    internal static readonly string[] StakeUnpaid = ["Карточный долг — долг чести, {0}. Слыхал?", "{0}, а сигарета где? Ладно, запомним."];

    // wagers
    internal static readonly string[] BetBreach = ["{0}, спорим, дойдём без единой пробоины?", "Ставлю сигару, {0}: до станции — ни дырки в борту!"];
    internal static readonly string[] BetMonster = ["{0}, спорим, ни одна тварь к борту не подойдёт?", "Чую, тихо пройдём. Спорим на сигару, {0}?"];
    internal static readonly string[] BetTaken = ["По рукам, {0}. Готовь сигару.", "Ха! Ты Европу видел, {0}? Спорим.", "Идёт, {0}. Лёгкие сигареты."];
    internal static readonly string[] BetPay = ["Твоя взяла, {0}. Держи.", "Спор есть спор, {0}. Забирай."];
    internal static readonly string[] BetWon = ["Приятно быть правым.", "Говорил же, {0}. Со мной не спорь.", "Без обид, {0}. Ещё поспорим?"];
    internal static readonly string[] BetWidowed = ["Спорили мы с {0}... Не с кого теперь спросить. И отдать некому.", "{0} мне проспорил бы. Или я ему. Уже неважно."];

    // birthdays
    internal static readonly string[] Birthday = ["Внимание, экипаж! У {0} сегодня день рождения!", "{0}, думал, не вспомним? С днём рождения!", "Тихо все! {0}, поздравляем!"];
    internal static readonly string[] BirthdayWish = ["Чтоб борт не тёк и реактор не грелся, {0}!", "Дожить до пенсии, {0}. И чтоб она была.", "Здоровья тебе. Остальное украдём.", "Чтоб твари тебя десятой дорогой обплывали, {0}!"];
    internal static readonly string[] BirthdayGift = ["Держи, {0}. «{1}», от сердца.", "Это тебе, {0}: «{1}». Последнее отдаю."];
    internal static readonly string[] BirthdayReply = ["Мужики... Ну вы даёте. Спасибо.", "Не ожидал. Честно, не ожидал.", "Ещё один год подо льдом. С вами — не страшно."];
    internal static readonly string[] BirthdayToast = ["За {0}! И чтоб через год тем же составом.", "Ну, за {0}!", "За тех, кто рядом. За {0}!"];
    internal static readonly string[] PresentThanks = ["{0}, это мне? «{1}»? Лучший подарок сегодня!", "«{1}»! Ну, {0}, растрогал."];

    // pranks
    internal static readonly string[] PrankWhere = ["Кто взял мой «{0}»? Только что в кармане был!", "Так. Где «{0}»? Я не шучу!", "«{0}» пропал... Мужики, кто-нибудь видел?"];
    internal static readonly string[] PrankGive = ["{0}, не это ищешь? «{1}», лежал себе...", "Держи «{1}», {0}. Видел бы ты своё лицо!"];
    internal static readonly string[] PrankCalled = ["{0}, тебя {1} зовёт. Срочно!", "{0}, бегом: {1} ищет. Злой."];
    internal static readonly string[] PrankCame = ["{0}, вызывали?", "Прибыл, {0}. Что случилось?"];
    internal static readonly string[] PrankNoCall = ["Я? Никого я не звал, {0}.", "{0}, ты о чём? Иди работай."];
    internal static readonly string[] PrankLaugh = ["Ах ты... Ладно, смешно. Попался.", "{0}, я тебе это припомню! Ха!", "Купился, как доброволец. Хорошо."];
    internal static readonly string[] PrankFriends = ["Без обид, {0}!", "Зато не скучно, {0}."];
    internal static readonly string[] PrankSour = ["{0}, ещё раз так сделаешь — получишь.", "Очень смешно, {0}. Клоун.", "Тебе заняться нечем, {0}? Уйди с глаз."];
    internal static readonly string[] PrankSorry = ["Да ладно тебе, {0}... Перегнул, извини.", "Ну прости, {0}. Не подумал."];

    // last words: {0} the player, {1} relation, {2} name, {3} station, {4} the thing
    internal static readonly string[] WillThing =
    [
        "{0}... если не выкарабкаюсь... «{4}» отдай. Это моя родня — {1}, {2}. Станция «{3}».", "{0}, возьми «{4}»... Станция «{3}», там {1}, {2}. Передай... пожалуйста.",
    ];
    internal static readonly string[] WillWord =
        ["{0}... станция «{3}»... там {1}, {2}. Скажи, что я не испугался...", "{0}, если что... найди на «{3}» моих. Там {1}, {2}. Скажи... что думал о них."];
    internal static readonly string[] WillAlive = ["{0}, рано я прощался. Спасибо, что выслушал. Вещь оставь себе.", "Живой я, {0}. А ты не ушёл тогда. Не забуду."];
    internal static readonly string[] WillAsk = ["Вы с той лодки? Там служил {0}. От него нет вестей...", "Простите, вы знали {0}? Он должен был прийти с вами."];
    internal static readonly string[] WillGiven = ["Это его «{0}»... Узнаю. Спасибо, что довезли.", "«{0}»... Он с ним не расставался. Спасибо вам."];
    internal static readonly string[] WillHeard = ["Думал о нас... Спасибо, что пришли сказать.", "Значит, не испугался. Он всегда такой был. Спасибо."];
    internal static readonly string[] WillEmpty = ["И ничего не передал?.. Совсем ничего?", "Странно. Он писал, что вещь пришлёт, если что."];
}
