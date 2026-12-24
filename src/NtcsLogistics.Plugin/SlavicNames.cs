using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// Russian and Slavic names in Cyrillic for the crew's bots: 100 male names, 60 female names and 100 surnames (the female form made
/// from the male one — Иванов → Иванова, Вишневский → Вишневская; Шевченко, Ковальчук stay as they are). A bot whose name has
/// no Cyrillic letter gets one once (<see cref="Ranks"/>), the same for the same man every time, and no two bots of the crew share
/// a name. Players keep theirs.
/// </summary>
internal static class SlavicNames
{
    internal static readonly string[] Male =
    [
        "Александр", "Алексей", "Анатолий", "Андрей", "Антон", "Аркадий", "Арсений", "Артём", "Богдан", "Борис",
        "Борислав", "Бронислав", "Вадим", "Валентин", "Валерий", "Василий", "Вацлав", "Велимир", "Венедикт", "Виктор",
        "Виталий", "Владимир", "Владислав", "Всеволод", "Вячеслав", "Гавриил", "Геннадий", "Георгий", "Глеб", "Григорий",
        "Даниил", "Денис", "Дмитрий", "Добрыня", "Евгений", "Егор", "Емельян", "Ефим", "Захар", "Збигнев",
        "Иван", "Игнат", "Игорь", "Илья", "Иннокентий", "Иосиф", "Казимир", "Кирилл", "Климент", "Константин",
        "Кузьма", "Лев", "Леонид", "Лука", "Любомир", "Макар", "Максим", "Матвей", "Мирослав", "Михаил",
        "Мстислав", "Назар", "Никита", "Никифор", "Николай", "Олег", "Остап", "Павел", "Пётр", "Платон",
        "Прохор", "Радим", "Радослав", "Ратибор", "Роман", "Ростислав", "Савва", "Святослав", "Семён", "Сергей",
        "Станислав", "Степан", "Тарас", "Тимофей", "Тихон", "Трофим", "Фёдор", "Филипп", "Фома", "Харитон",
        "Чеслав", "Юлиан", "Юрий", "Яков", "Ян", "Ярополк", "Ярослав", "Всеслав", "Демьян", "Мирон",
    ];

    internal static readonly string[] Female =
    [
        "Александра", "Алёна", "Анастасия", "Анна", "Антонина", "Божена", "Валентина", "Валерия", "Варвара", "Вера",
        "Вероника", "Виктория", "Владислава", "Галина", "Дарья", "Евгения", "Евдокия", "Екатерина", "Елена", "Елизавета",
        "Злата", "Зоя", "Ирина", "Карина", "Ксения", "Лада", "Лариса", "Лидия", "Любава", "Любовь",
        "Людмила", "Марина", "Мария", "Милена", "Мирослава", "Надежда", "Наталья", "Нина", "Оксана", "Олеся",
        "Ольга", "Полина", "Раиса", "Светлана", "Снежана", "Софья", "Станислава", "Таисия", "Тамара", "Татьяна",
        "Ульяна", "Устинья", "Фаина", "Христина", "Юлия", "Ядвига", "Ярослава", "Василиса", "Есения", "Агния",
    ];

    internal static readonly string[] Surnames =
    [
        "Абрамов", "Алексеев", "Андреев", "Баранов", "Белов", "Беляев", "Богданов", "Бондаренко", "Борисов", "Быков",
        "Васильев", "Виноградов", "Вишневский", "Волков", "Воробьёв", "Воронцов", "Гаврилов", "Голубев", "Гончаренко", "Горбунов",
        "Григорьев", "Громов", "Гусев", "Давыдов", "Демченко", "Дмитриев", "Добрынин", "Евдокимов", "Егоров", "Ершов",
        "Жуков", "Журавлёв", "Зайцев", "Захаров", "Зимин", "Иванов", "Игнатьев", "Ильин", "Казаков", "Калинин",
        "Карпенко", "Ковалёв", "Ковальчук", "Козлов", "Комаров", "Кондратьев", "Королёв", "Коваленко", "Кравченко", "Крылов",
        "Кудрявцев", "Кузнецов", "Лебедев", "Левченко", "Лисицын", "Логинов", "Макаров", "Максимов", "Медведев", "Мельников",
        "Миронов", "Михайлов", "Морозов", "Назаров", "Никитин", "Новиков", "Орлов", "Осипов", "Павленко", "Павлов",
        "Петренко", "Петров", "Поляков", "Попов", "Пономарёв", "Прохоров", "Радченко", "Романов", "Рыбаков", "Савченко",
        "Семёнов", "Сидоров", "Смирнов", "Соколов", "Соловьёв", "Степанов", "Тарасов", "Тимошенко", "Титов", "Ткаченко",
        "Фёдоров", "Филиппов", "Фролов", "Харитонов", "Шевченко", "Шевцов", "Щербаков", "Юдин", "Яковлев", "Ярошенко",
    ];

    /// <summary>Has a Cyrillic letter: a Russian name already (given by us, a player or another mod).</summary>
    internal static bool IsCyrillic(string name) => name.Any(ch => ch is >= 'А' and <= 'я' or 'Ё' or 'ё');

    /// <summary>The female form of a surname.</summary>
    internal static string Feminine(string surname) => surname switch
    {
        _ when surname.EndsWith("ский") => surname[..^2] + "ая",
        _ when surname.EndsWith("цкий") => surname[..^2] + "ая",
        _ when surname.EndsWith("ов") || surname.EndsWith("ев") || surname.EndsWith("ёв") || surname.EndsWith("ин") || surname.EndsWith("ын") => surname + "а",
        _ => surname,
    };

    /// <summary>A name for this bot: the same for the same key every time, none of <paramref name="taken"/>.</summary>
    internal static string For(Character c, string key, ICollection<string> taken)
    {
        var female = c.Info?.IsFemale == true;
        var first = female ? Female : Male;
        var seed = Stable(key);
        for (var i = 0; i < 400; i++)
        {
            var f = first[(int)((seed + (uint)i * 7919u) % (uint)first.Length)];
            var s = Surnames[(int)((seed / 7u + (uint)i * 104729u) % (uint)Surnames.Length)];
            var name = $"{f} {(female ? Feminine(s) : s)}";
            if (!taken.Contains(name)) return name;
        }
        return $"{first[(int)(seed % (uint)first.Length)]} {(female ? Feminine(Surnames[0]) : Surnames[0])}";
    }

    /// <summary>A hash that does not change between runs (string.GetHashCode does).</summary>
    private static uint Stable(string s)
    {
        var h = 2166136261u;
        foreach (var ch in s) h = (h ^ ch) * 16777619u;
        return h;
    }
}
