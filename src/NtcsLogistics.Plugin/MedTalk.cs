using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// The medics say aloud what they do, for the role-play: the surgeon names the operation, each stage and what he sees («вот оно,
/// сердечко», «вот артерия, зашиваю»), the reanimator calls «Разряд!» and «Давай, дыши!», the traumatologist «Жгут!». Spoken in the
/// room (a bubble over the head), one line every few seconds per medic, so it is a running commentary, not a flood.
/// </summary>
internal static class MedTalk
{
    private static readonly Random random = new();
    private static readonly Dictionary<ushort, double> lastSaid = new();

    private static void Say(Character medic, IReadOnlyList<string> lines, double gap = 5, double chance = 0.8)
    {
        if (!medic.IsBot || medic.IsDead || medic.IsUnconscious || lines.Count == 0) return;
        var now = Timing.TotalTime;
        if (lastSaid.TryGetValue(medic.ID, out var at) && now - at < gap) return;
        if (random.NextDouble() > chance) return;
        lastSaid[medic.ID] = now;
        medic.Speak(lines[random.Next(lines.Count)], identifier: $"ntcslogistics.medtalk.{medic.ID}".ToIdentifier(), minDurationBetweenSimilar: 2);
    }

    // ---------------------------------------------------------------- surgery

    private static readonly Dictionary<string, string[]> Begin = new()
    {
        ["repair_aorta"] = ["Разрыв аорты. Работаем быстро.", "Аорта. Вскрываем грудную клетку.", "Аорта порвана — минуты на счету."],
        ["repair_artery"] = ["Артерия под жгутом — будем шить.", "Шьём артерию, пока жгут держит."],
        ["repair_carotid"] = ["Сонная артерия. Тихо, без резких движений.", "Сонная. Все замерли."],
        ["repair_internal_bleeding"] = ["Внутреннее кровотечение. Ищем источник.", "Кровит внутри — открываем."],
        ["repair_stroke"] = ["Тромб в мозгу. Будем доставать.", "Инсульт. Работаю на голове."],
        ["repair_aneurysm_aorta"] = ["Аневризма аорты, вот-вот лопнет. Вскрываю.", "Аорта на грани. Работаем быстро."],
        ["stent_rupture"] = ["Аорта порвана. Баллон и стент, быстро.", "Разрыв аорты. Иду через маленький разрез."],
        ["stent_aneurysm"] = ["Аневризма аорты. Ставлю стент, пока не лопнула.", "Стенка аорты тонкая. Укрепим стентом."],
        ["stent_coronary"] = ["Тромб в сердце. Открываю сосуд стентом.", "Инфаркт. Стент, живо."],
        ["stent_ischemia"] = ["Сосуд сердца сужен. Поставим стент, и второго инфаркта не будет.", "Небольшой разрез и стент. Сердце скажет спасибо."],
        ["repair_lung_clot"] = ["Тромб в лёгких. Достаю руками.", "Лёгкие забиты тромбом. Вскрываю."],
        ["repair_leg_clot"] = ["Тромб в ноге. Убираю, пока не оторвался.", "Вена забита. Режу ногу."],
        ["repair_varices"] = ["Кровят вены пищевода. Прошиваю.", "Печень дала кровотечение. Работаем."],
        ["pacemaker"] = ["Сердце пропускает удары. Вшиваю стимулятор.", "Ставлю кардиостимулятор, хватит падать в обморок."],
        ["repair_aneurysm_brain"] = ["Аневризма в мозгу. Открываю голову.", "Сосуд в голове. Все замерли."],
        ["osteosynthesis"] = ["Перелом — ставим пластину.", "Кость собираем на винты."],
        ["spinal_implant"] = ["Позвоночник. Самое тонкое дело.", "Спина. Ни одного лишнего движения."],
        ["drain_chest"] = ["Кровь в груди — ставлю дренаж.", "Лёгкие сдавлены. Дренируем."],
        ["amputation"] = ["Конечность не спасти. Ампутация.", "Отнимаем. Иначе гангрена заберёт его целиком."],
        ["cavity_wash"] = ["Брюшная полость грязная. Промываем.", "Заражение внутри — чистим."],
        ["close_incision"] = ["Закрываю разрез.", "Зашиваю, что открыто."],
        [""] = ["Начинаю операцию.", "Операционная готова. Работаем.", "Перчатки. Начинаем."],
    };

    private static readonly Dictionary<string, string[]> Steps = new()
    {
        ["incise"] = ["Скальпель. Разрез.", "Режу… аккуратно.", "Вскрываю."],
        ["clamp"] = ["Зажим. Пережимаю сосуды.", "Кровь остановил зажимом.", "Зажим — держит."],
        ["retract"] = ["Ранорасширитель. Раздвигаю.", "Держу края раны.", "Открываю доступ."],
        ["drill"] = ["Дрель. Сверлю кость.", "Сверлю — держите голову."],
        ["saw"] = ["Пила. Держите крепче.", "Пилю кость."],
        ["saw_stump"] = ["Обрабатываю культю.", "Ровняю кость."],
        ["implant"] = ["Ставлю пластину.", "Имплант на месте.", "Винты… затянул."],
        ["spinal_implant"] = ["Фиксирую позвонки.", "Имплант в позвоночнике."],
        ["drain"] = ["Дренаж поставил. Пошла кровь.", "Трубка в груди. Отходит."],
        ["debride"] = ["Убираю мёртвые ткани.", "Чищу рану."],
        ["suture"] = ["Шью.", "Зашиваю… стежок за стежком.", "Последний шов."],
        ["balloon"] = ["Баллон пошёл. Кровь перекрыта."],
        ["stent"] = ["Стент на месте, раскрылся.", "Веду стент… встал."],
        ["pacemaker"] = ["Стимулятор под кожей. Стучит ровно.", "Электрод на сердце. Есть ритм."],
        ["wash_cavity"] = ["Промываю полость.", "Смываю гной."],
        ["suture_after_wash"] = ["Промыто — зашиваю.", "Чисто. Закрываю."],
        ["attach_limb"] = ["Пришиваю конечность.", "Сосуды к сосудам… нервы… держится."],
    };

    /// <summary>What the surgeon sees once the wound is open, by operation.</summary>
    private static readonly Dictionary<string, string[]> Seen = new()
    {
        ["repair_aorta"] = ["Вот оно, сердечко. Бьётся.", "Вот она, аорта… вижу разрыв.", "Вижу дыру в аорте. Шью."],
        ["repair_artery"] = ["Вот артерия. Зашиваю.", "Нашёл артерию — шью."],
        ["repair_carotid"] = ["Вот она, сонная. Шью.", "Сонная артерия — вижу разрыв."],
        ["repair_internal_bleeding"] = ["Вижу источник. Вот он.", "Нашёл, откуда кровит."],
        ["repair_stroke"] = ["Вот он, тромб.", "Сосуд забит — чищу."],
        ["repair_aneurysm_aorta"] = ["Стенка как папиросная бумага. Шью.", "Вот он, мешок на аорте."],
        ["repair_aneurysm_brain"] = ["Вот она, аневризма.", "Сосуд вижу. Не дышите."],
        ["drain_chest"] = ["Лёгкое поджато кровью.", "Вот где кровь скопилась."],
        ["osteosynthesis"] = ["Обломки вижу. Совмещаю.", "Кость раздроблена… соберём."],
        ["cavity_wash"] = ["Тут всё воспалено.", "Вижу гной."],
    };

    private static readonly string[] Done =
    [
        "Готово. Операция закончена.", "Всё, зашито. Жить будет.", "Закончил. Наблюдать.", "Операция прошла. Везите в реанимацию, если что.",
        "Шов держит. Готово.",
    ];

    private static readonly string[] Interrupted =
    [
        "Сердце встало! Реаниматолог!", "Стоп, теряем его! Реанимация!", "Пульса нет — отрываюсь!", "Давление падает! Бросаю шов!",
    ];

    internal static void SurgeryBegun(Character surgeon, string procedureId) =>
        Say(surgeon, Begin.TryGetValue(procedureId, out var l) ? l
            : procedureId.StartsWith("replace_limb", StringComparison.Ordinal) ? ["Ставлю новую конечность.", "Пересадка конечности. Начинаем."] : Begin[""], gap: 2, chance: 1);

    internal static void SurgeryStep(Character surgeon, string procedureId, string stepId)
    {
        // Once the wound is open, he says what he sees; otherwise the stage itself.
        if (stepId is "suture" or "drain" or "implant" && Seen.TryGetValue(procedureId, out var seen) && random.NextDouble() < 0.6) { Say(surgeon, seen, gap: 4, chance: 1); return; }
        if (Steps.TryGetValue(stepId, out var l)) Say(surgeon, l, gap: 4);
    }

    internal static void SurgeryDone(Character surgeon) => Say(surgeon, Done, gap: 1, chance: 1);

    internal static void SurgeryInterrupted(Character surgeon) => Say(surgeon, Interrupted, gap: 8, chance: 1);

    // ---------------------------------------------------------------- treatments

    private static readonly Dictionary<string, string[]> Applied = new()
    {
        ["bvm"] = ["Давай, дыши!", "Дыши, дыши…", "Ну же, вдох!", "Давай, родной, дыши!", "Вдох… ещё вдох."],
        ["defibrillator"] = ["Разряд!", "Всем отойти — разряд!", "Ещё разряд!", "Заряжаю… разряд!"],
        ["streptokinase_clot"] = ["Растворяем тромб.", "Тромб. Колю стрептокиназу."],
        ["antibiotics_coma"] = ["Печень отказала. Антибиотики в вену."],
        ["pressure_drug_heart"] = ["Сердце захлёбывается. Снимаю давление.", "Лекарство для сердца. Дыши."],
        ["pressure_drug"] = ["Сбиваю давление.", "Давление высокое, сейчас опустим."],
        ["amiodarone"] = ["Амиодарон. Сейчас ритм выровняется.", "Сердце сбилось. Колю амиодарон."],
        ["cardioversion"] = ["Синхронный разряд!", "Возвращаю ритм. Разряд!"],
        ["autopulse"] = ["Ставлю автопульс — пусть качает.", "Автопульс на грудь! Пошёл массаж.", "Машинка покачает, а мы — дальше.", "Автопульс включён. Держись, браток."],
        ["cpr"] = ["Раз, два, три, четыре…", "Качаю. Давай, сердце!", "Не умирай у меня! Раз, два…", "Давай, заводись!"],
        ["adrenaline"] = ["Адреналин пошёл.", "Колю адреналин.", "Адреналин — в вену."],
        ["transfusion"] = ["Ставлю кровь.", "Пакет крови пошёл.", "Кровь капает. Держись."],
        ["needle"] = ["Прокол. Выпускаю.", "Игла — спускаю давление.", "Иглу в грудь… есть, вышло."],
        ["naloxone"] = ["Налоксон. Просыпайся.", "Налоксон пошёл — дыши."],
        ["mannitol"] = ["Маннитол — снимаем отёк мозга.", "Маннитол в вену."],
        ["streptokinase"] = ["Растворяем тромб.", "Стрептокиназа пошла."],
        ["tourniquet"] = ["Жгут!", "Перетягиваю — терпи.", "Жгут наложен, время пошло."],
        ["suture"] = ["Шью рану.", "Пара стежков — и порядок."],
        ["antibiotic_glue"] = ["Клей на рану.", "Склеиваю, не дёргайся."],
        ["gypsum"] = ["Гипс накладываю.", "Загипсуем — и как новенький."],
        ["fracture_bandage"] = ["Шина. Не дёргайся.", "Фиксирую перелом."],
        ["morphine"] = ["Сейчас полегчает.", "Морфин. Потерпи минуту.", "Обезболю — держись."],
        ["ointment"] = ["Мажу, потерпи.", "Мазь на ожог."],
        ["warm_iv"] = ["Тёплая капельница. Сейчас отогреем.", "Тёплое — в вену. Оттаивай, браток."],
        ["warm_rag"] = ["Грею. Не тереть, само отойдёт.", "Тёплую тряпку на обморожение.", "Потерпи, сейчас защиплет — значит, живое."],
        ["heatpad"] = ["Грелку сюда.", "Грелка. Держи на месте."],
        ["nanites"] = ["Наниты в кровь — растопят лёд.", "Сосуды промёрзли. Колю наниты."],
        ["towel"] = ["Сначала вытрем насухо.", "Мокрый весь. Вытираю."],
        ["alteplase"] = ["Альтеплаза — растворяем тромб.", "Тромб. Колю альтеплазу."],
        ["furosemide"] = ["Вода в лёгких. Фуросемид.", "Фуросемид — сгоняем отёк."],
        ["cool_ice"] = ["Перегрелся. Лёд сюда.", "Охлаждаю."],
        ["tweezers"] = ["Достаю осколок.", "Пинцет… вот он, гад."],
        ["bandage"] = ["Перевязываю.", "Бинт. Держи руку."],
        ["red_cells"] = ["Эритроциты пошли. Скоро порозовеешь.", "Ставлю красную кровь: воздуха телу станет больше."],
        ["whole_blood_for_anemia"] = ["Эритроцитов нет, ставлю цельную кровь."],
        ["platelets"] = ["Тромбоциты. Теперь ранки будут закрываться."],
        ["plasma"] = ["Плазма пошла: кровь снова научится сворачиваться."],
        ["cryo"] = ["Ставлю криопреципитат, это клей для крови."],
        ["vitamin_k"] = ["Витамин К. Печень из него сделает, чем кровь остановить."],
        ["calcium"] = ["Кальций. Судорог не будет.", "Колю кальций, сейчас отпустит."],
        ["calcium_shield"] = ["Кальций, чтобы сердце от калия прикрыть."],
        ["bicarbonate"] = ["Кровь закислилась. Содовый раствор в вену."],
        ["bicarbonate_potassium"] = ["Сгоняю лишний калий содовым раствором."],
        ["potassium"] = ["Калия мало, капаю. Сердце успокоится."],
        ["heparin"] = ["Гепарин: кровь станет жиже, тромбы уйдут."],
        ["heparin_lungs"] = ["Тромб в лёгких. Гепарин!"],
        ["protamine"] = ["Крови слишком жидко. Протамин, снимаю гепарин."],
        ["tranexamic"] = ["Льёт сильно. Транексамовая кислота, пусть схватится."],
        ["antibiotics"] = ["Антибиотики. Заражение не пройдёт.", "Колю антибиотик."],
    };

    internal static void Treated(Character medic, string interventionId)
    {
        var key = interventionId.StartsWith("bvm", StringComparison.Ordinal) ? "bvm"
            : interventionId is "aed" ? "defibrillator"
            : interventionId.StartsWith("alteplase", StringComparison.Ordinal) ? "alteplase"
            : interventionId.Contains("bandage", StringComparison.Ordinal) || interventionId.StartsWith("rebandage", StringComparison.Ordinal) ? "bandage"
            : interventionId;
        if (!Applied.TryGetValue(key, out var l)) return;
        // The calls of the resuscitation always sound; the rest now and then.
        var urgent = key is "bvm" or "defibrillator" or "cpr" or "tourniquet";
        Say(medic, l, gap: urgent ? 3 : 6, chance: urgent ? 1 : 0.6);
    }
}
