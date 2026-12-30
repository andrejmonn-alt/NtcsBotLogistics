using Barotrauma;
using NtcsBotAi.Profiles.Neurotrauma;

namespace NtcsLogistics;

/// <summary>
/// What the doctor tells his patient of his blood, reading by reading, in words a patient understands: what it is, what it does to him, how
/// bad it is. The limits of danger are the ones the medics treat from (<see cref="HematologyPack"/>), so what he calls dangerous is treated.
/// Neurotrauma's own readings and those of the addons «NTCS Hematology» and «NT Cardiology», each only where the game has it.
/// </summary>
internal static class BloodTalk
{
    internal enum Grade { Normal, Slight, Danger }

    internal readonly record struct Finding(string Id, Grade Grade, float Value, string Text, bool Treated);

    /// <summary>One side of a reading: slight from here, dangerous from there, and the words for each. Falling when the danger lies below.</summary>
    private sealed record Side(float Slight, float Danger, string SlightText, string DangerText)
    {
        internal Grade Of(float v) => Danger < Slight || Danger == Slight && Below
            ? v < Danger ? Grade.Danger : v < Slight ? Grade.Slight : Grade.Normal
            : v >= Danger ? Grade.Danger : v >= Slight ? Grade.Slight : Grade.Normal;
        internal bool Below { get; init; }
    }

    /// <param name="Healthy">What it reads when nothing is wrong, and when there is no reading at all.</param>
    /// <param name="Treated">The medics have something against it; otherwise its cause is treated, or nothing can be done aboard.</param>
    private sealed record Reading(string Id, float Healthy, bool Treated, Side? Low, Side? High);

    private const float Never = 100000;

    private static readonly Reading[] Readings =
    [
        // ---- NTCS Hematology
        new(HematologyPack.Hemoglobin, 100, true, new(80, HematologyPack.LowRed,
            "Гемоглобин {0} из 100. Он разносит воздух по телу. Немного не хватает, поэтому быстрее устаёшь. Поешь, отдохни, восстановится сам.",
            "Гемоглобин всего {0} из 100. Телу не хватает воздуха, отсюда слабость и темнота в глазах. Это опасно, перелью красную кровь."), null),
        new(HematologyPack.Platelets, 100, true, new(80, HematologyPack.LowPlatelets,
            "Тромбоцитов {0} из 100. Они затыкают ранки. Чуть маловато, порезы будут заживать дольше. Само пройдёт.",
            "Тромбоцитов {0} из 100. Любая царапина будет кровить без остановки. Так отпускать нельзя, добавлю."),
            new(150, Never, "Тромбоцитов {0}, больше обычного. После переливания так бывает, скоро придёт в норму.", "")),
        new(HematologyPack.Factors, 100, true, new(80, HematologyPack.LowFactors,
            "Свёртывание {0} из 100. Кровь схватывается медленнее, чем надо. Не страшно, но на нож не лезь.",
            "Свёртывание {0} из 100. Кровь почти не схватывается: из мелкой раны вытечешь. Ставлю плазму."), null),
        new(HematologyPack.Fibrinogen, 100, true, new(80, HematologyPack.LowFibrinogen,
            "Фибриноген {0} из 100. Это нитки, которыми кровь штопает раны. Их маловато, наберётся само.",
            "Фибриноген {0} из 100. Ниток, чтобы заштопать рану, почти не осталось. Опасно, сейчас добавлю."), null),
        new(HematologyPack.Potassium, 100, true, new(95, HematologyPack.LowPotassium,
            "Калий {0} при норме 100. Самую малость не хватает, могут сводить мышцы. Ничего страшного.",
            "Калий {0} при норме 100. От этого сердце сбивается с ритма, может и встать. Сейчас прокапаю."),
            new(110, HematologyPack.HighPotassium,
            "Калий {0} при норме 100. Чуть лишнего, почки сами выведут.",
            "Калий {0} при норме 100. Слишком много, сердце может остановиться. Лечим сразу.")),
        new(HematologyPack.Calcium, 100, true, new(85, HematologyPack.LowCalcium,
            "Кальций {0} при норме 100. Немного низкий, может покалывать пальцы. Выровняется сам.",
            "Кальций {0} при норме 100. Мало: давление падает, могут начаться судороги. Уколю кальций."),
            new(121, Never, "Кальций {0}, с запасом. Это после укола, сердцу даже спокойнее.", "")),
        new(HematologyPack.Lactate, 0, false, null, new(20, 40,
            "Молочная кислота {0}. Как после тяжёлой работы: мышцам не хватало воздуха. Отдохни, и уйдёт.",
            "Молочная кислота {0}. Органы задыхаются, кровь до них плохо доходит. Буду искать причину, пока не уходи далеко.")),
        new(HematologyPack.Shock, 0, false, null, new(20, 45,
            "Лёгкий шок. Тело напряглось, но справляется. Посиди спокойно.",
            "У тебя шок. Крови или давления не хватает, и тело сдаёт. Лежи, займёмся тобой.")),
        new(HematologyPack.Dilution, 0, true, null, new(8, HematologyPack.Diluted,
            "Кровь слегка разбавлена капельницами. За пару минут пройдёт.",
            "Кровь слишком разбавлена, как суп водой, и не сворачивается. Добавлю плазму.")),
        new(HematologyPack.WhiteCells, 100, false, new(80, 50,
            "Белых клеток {0} из 100. Они бьются с заразой. Их меньше, чем надо, так что береги раны от грязи.",
            "Белых клеток {0} из 100. Защиты от заразы почти нет. Любую рану сразу неси ко мне, даже царапину."),
            new(125, Never, "Белых клеток {0}, больше обычного. Тело воюет с какой-то заразой. Почувствуешь жар, приходи.", "")),
        new(HematologyPack.Thrombosis, 0, true, null, new(20, HematologyPack.Clots,
            "В крови мелкие сгустки, {0} из 100. Больше ходи, не засиживайся, и рассосутся.",
            "Сгустков в крови много, {0} из 100. Такой может закупорить лёгкие или мозг. Нужен гепарин.")),
        new(HematologyPack.Anticoagulant, 0, true, null, new(10, HematologyPack.AnticoagulantDanger,
            "Гепарин ещё действует, {0} из 100. Кровь жиже обычного, не поранься.",
            "Гепарина в крови слишком много, {0} из 100. Кровь как вода, порежешься и не остановим. Сниму протамином.")),
        new(HematologyPack.Tranexamic, 0, false, null, new(1, Never, "Кровоостанавливающее ещё действует. Скоро выйдет.", "")),
        new(HematologyPack.Dic, 0, true, null, new(1, HematologyPack.DicDanger,
            "Кровь начала сворачиваться там, где не надо. Пока едва заметно, но я за этим послежу.",
            "Кровь сворачивается прямо в сосудах, {0} из 100. А на раны её потом не хватит. Это очень опасно, лежи.")),
        // ---- Neurotrauma
        new("bloodpressure", 100, true, new(90, 70,
            "Давление {0} при норме 100. Низковато, вставай без рывков.",
            "Давление {0} при норме 100. Слишком низкое, можешь упасть. Поставлю капельницу."),
            new(115, 140, "Давление {0} при норме 100. Повышено. Меньше пей и меньше нервничай.",
            "Давление {0} при норме 100. Очень высокое, сосуд может лопнуть. Сиди спокойно и не пей.")),
        new("bloodloss", 0, true, null, new(10, 30,
            "Крови потерял немного. Чай, еда, сон, и к вечеру наберёшь.",
            "Крови потерял много. Без переливания не отпущу.")),
        new("acidosis", 0, true, null, new(15, HematologyPack.AcidDanger,
            "Кровь чуть закислилась. Отдышись, отдохни, и всё выровняется.",
            "Кровь сильно закислилась, {0} из 100. От этого слабеют и сердце, и сосуды. Надо лечить.")),
        new("alkalosis", 0, false, null, new(15, 40,
            "В крови чуть больше щёлочи, чем надо. Дыши ровнее, это часто от частого дыхания.",
            "Щёлочи в крови много, {0} из 100. От неё путаются мысли и сводит мышцы. Дыши медленно, буду следить.")),
        new("sepsis", 0, true, null, new(0.1f, 1, "В крови следы заразы.", "В кровь попала зараза. Сама не уйдёт, нужны антибиотики.")),
        new("immunity", 100, false, new(80, 50,
            "Иммунитет {0} из 100. Слегка ослаб. Спи и ешь как следует.",
            "Иммунитет {0} из 100. Организм почти не защищается. Держись подальше от больных и грязи."), null),
        new("hypoxemia", 0, true, null, new(5, 25,
            "Кислорода в крови чуть меньше нормы. Подыши спокойно.",
            "Кислорода в крови мало. Сейчас помогу дышать.")),
        new("afantibiotics", 0, false, null, new(1, Never, "Антибиотик ещё в крови, работает.", "")),
        new("afstreptokinase", 0, false, null, new(1, Never, "Лекарство от тромбов ещё действует, кровь жидкая. Осторожнее с острым.", "")),
        new("afimmunosuppressant", 0, false, null, new(1, Never, "Лекарство после пересадки держит защиту тела приглушённой. Береги раны от грязи.", "")),
        new("afpressuredrug", 0, false, null, new(1, Never, "Лекарство от давления ещё действует. Вставай не спеша.", "")),
        // ---- NT Cardiology: what the analyzer finds long before a scanner
        new("chr_dvt", 0, false, null, new(0.5f, 50,
            "По крови похоже, что в вене ноги растёт тромб. Больше ходи. Скажи, если нога распухнет.",
            "В вене ноги большой тромб. Если оторвётся, попадёт в лёгкие. Его надо растворять или убирать операцией.")),
        new("chr_heart_failure", 0, false, null, new(0.5f, 50,
            "Кровь показывает, что сердцу тяжело. Только начало. Бросай пить и не надрывайся.",
            "Сердце качает плохо, и дальше будет хуже. Нужны лекарства от давления, а потом, может, и новое сердце.")),
        new("chr_cirrhosis", 0, false, null, new(0.5f, 50,
            "Печень начала рубцеваться. Бросишь пить сейчас, она восстановится. Не бросишь, назад дороги не будет.",
            "Печень зарубцевалась наполовину и больше. Сама уже не восстановится, поможет только пересадка.")),
    ];

    private static readonly Dictionary<string, string> Groups = new()
    {
        ["o_negative"] = "Группа первая, резус минус. Твоя кровь подойдёт любому, а тебе только такая же.",
        ["o_positive"] = "Группа первая, резус плюс. Тебе подойдёт только первая.",
        ["a_negative"] = "Группа вторая, резус минус. Подойдут вторая и первая, но только с минусом.",
        ["a_positive"] = "Группа вторая, резус плюс. Подойдут вторая и первая.",
        ["b_negative"] = "Группа третья, резус минус. Подойдут третья и первая, но только с минусом.",
        ["b_positive"] = "Группа третья, резус плюс. Подойдут третья и первая.",
        ["ab_negative"] = "Группа четвёртая, резус минус. Подойдёт любая с минусом.",
        ["ab_positive"] = "Группа четвёртая, резус плюс. Повезло: тебе подойдёт любая кровь.",
    };

    internal static string Group(string? type) => type is not null && Groups.TryGetValue(type, out var text) ? text : "Группу не разобрал, возьму кровь ещё раз позже.";

    /// <summary>All that is not as it should be, the dangerous first; empty — the blood is good.</summary>
    internal static List<Finding> Of(Character patient)
    {
        var found = new List<Finding>();
        foreach (var r in Readings)
        {
            if (!AfflictionPrefab.Prefabs.ContainsKey(r.Id.ToIdentifier())) continue;
            var value = Blood.Strength(patient, r.Id);
            // Nothing written yet (the addon fills its readings in a second after a man appears) — as healthy.
            if (value <= 0) value = r.Healthy;
            foreach (var side in new[] { r.Low is { } low ? low with { Below = true } : null, r.High })
                if (side?.Of(value) is Grade.Slight or Grade.Danger)
                {
                    var grade = side.Of(value);
                    found.Add(new Finding(r.Id, grade, value, string.Format(grade == Grade.Danger ? side.DangerText : side.SlightText, (int)Math.Round(value)), r.Treated && grade == Grade.Danger && !(r.Id == "bloodpressure" && side == r.High)));
                    break;
                }
        }
        return found.OrderByDescending(f => f.Grade).ToList();
    }

    /// <summary>What was looked at, for a man whose blood is good.</summary>
    internal static string AllGood() => AfflictionPrefab.Prefabs.ContainsKey(HematologyPack.Hemoglobin.ToIdentifier())
        ? "Гемоглобин, свёртывание, калий, кальций, всё в норме. Кровь хорошая, здоров."
        : "Кровь чистая, заразы нет, давление в норме. Здоров.";
}
