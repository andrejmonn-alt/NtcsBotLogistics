using Barotrauma;

namespace NtcsLogistics;

/// <summary>Languages spoken aboard an RKKF sub: one is drawn per sub (equal chance) and its crew get names of that people.</summary>
internal enum RkkfLanguage { Russian, Lithuanian, Polish, Belarusian, German }

/// <summary>
/// The RKKF subs' crews: names by language (male and female forms of the surname where the language has them) and every line
/// they say to us on the radio, in all five languages. Our own crew always answers in Russian.
/// </summary>
internal static class RkkfLang
{
    private static readonly Random random = new();
    private static readonly Dictionary<Submarine, RkkfLanguage> bySub = new();

    /// <summary>The language of this sub: drawn the first time and kept for the round (it may come back later).</summary>
    internal static RkkfLanguage Of(Submarine sub)
    {
        bySub.Keys.Where(s => s.Removed).ToList().ForEach(s => bySub.Remove(s));
        if (!bySub.TryGetValue(sub, out var lang)) bySub[sub] = lang = (RkkfLanguage)random.Next(5);
        return lang;
    }

    internal static void Reset() => bySub.Clear();

    internal static string Title(RkkfLanguage lang) => lang switch
    {
        RkkfLanguage.Lithuanian => "литовский",
        RkkfLanguage.Polish => "польский",
        RkkfLanguage.Belarusian => "белорусский",
        RkkfLanguage.German => "немецкий",
        _ => "русский",
    };

    /// <summary>Renames the whole crew to names of the sub's language (once per character).</summary>
    internal static void NameCrew(IEnumerable<Character> crew, RkkfLanguage lang, HashSet<Character> done)
    {
        var used = new HashSet<string>();
        foreach (var c in crew)
        {
            if (c.Info is not { } info || !done.Add(c)) continue;
            string name;
            var tries = 0;
            do name = RandomName(lang, info.IsFemale); while (!used.Add(name) && ++tries < 10);
            info.Rename(name);
        }
    }

    private static string RandomName(RkkfLanguage lang, bool female)
    {
        var (male, fem, surnames) = Names[lang];
        var first = female ? fem[random.Next(fem.Length)] : male[random.Next(male.Length)];
        var (m, f) = surnames[random.Next(surnames.Length)];
        return $"{first} {(female ? f : m)}";
    }

    private static readonly Dictionary<RkkfLanguage, (string[] Male, string[] Female, (string M, string F)[] Surnames)> Names = new()
    {
        [RkkfLanguage.Russian] = (
            new[] { "Алексей", "Дмитрий", "Иван", "Николай", "Сергей", "Андрей", "Михаил", "Павел", "Виктор", "Григорий", "Олег", "Константин" },
            new[] { "Анна", "Мария", "Ольга", "Елена", "Татьяна", "Наталья", "Ирина", "Светлана", "Вера", "Ксения" },
            new[] { ("Иванов", "Иванова"), ("Смирнов", "Смирнова"), ("Кузнецов", "Кузнецова"), ("Попов", "Попова"), ("Соколов", "Соколова"),
             ("Морозов", "Морозова"), ("Волков", "Волкова"), ("Зайцев", "Зайцева"), ("Орлов", "Орлова"), ("Громов", "Громова") }),
        [RkkfLanguage.Lithuanian] = (
            new[] { "Jonas", "Tomas", "Mantas", "Lukas", "Darius", "Vytautas", "Paulius", "Marius", "Andrius", "Giedrius", "Rokas", "Kęstutis" },
            new[] { "Rūta", "Eglė", "Ieva", "Gintarė", "Aistė", "Lina", "Jurgita", "Milda", "Austėja", "Indrė" },
            new[] { ("Kazlauskas", "Kazlauskienė"), ("Petrauskas", "Petrauskaitė"), ("Jankauskas", "Jankauskaitė"), ("Stankevičius", "Stankevičiūtė"),
             ("Vasiliauskas", "Vasiliauskienė"), ("Žukauskas", "Žukauskaitė"), ("Butkus", "Butkutė"), ("Paulauskas", "Paulauskaitė"),
             ("Urbonas", "Urbonaitė"), ("Navickas", "Navickaitė") }),
        [RkkfLanguage.Polish] = (
            new[] { "Jan", "Piotr", "Krzysztof", "Tomasz", "Paweł", "Marek", "Michał", "Andrzej", "Kamil", "Wojciech", "Jakub", "Łukasz" },
            new[] { "Anna", "Katarzyna", "Małgorzata", "Agnieszka", "Magdalena", "Joanna", "Ewa", "Zofia", "Barbara", "Natalia" },
            new[] { ("Nowak", "Nowak"), ("Kowalski", "Kowalska"), ("Wiśniewski", "Wiśniewska"), ("Wójcik", "Wójcik"), ("Kamiński", "Kamińska"),
             ("Lewandowski", "Lewandowska"), ("Zieliński", "Zielińska"), ("Szymański", "Szymańska"), ("Dąbrowski", "Dąbrowska"), ("Mazur", "Mazur") }),
        [RkkfLanguage.Belarusian] = (
            new[] { "Алесь", "Андрэй", "Янка", "Міхась", "Сяргей", "Павел", "Віктар", "Уладзімір", "Мікола", "Зміцер", "Васіль", "Ігар" },
            new[] { "Алеся", "Ганна", "Вольга", "Марыя", "Святлана", "Наталля", "Ірына", "Таццяна", "Яўгенія", "Кацярына" },
            new[] { ("Кавалёў", "Кавалёва"), ("Навіцкі", "Навіцкая"), ("Шаўчэнка", "Шаўчэнка"), ("Казлоў", "Казлова"), ("Каваленка", "Каваленка"),
             ("Макарэвіч", "Макарэвіч"), ("Лукашэвіч", "Лукашэвіч"), ("Жук", "Жук"), ("Багдановіч", "Багдановіч"), ("Сакалоўскі", "Сакалоўская") }),
        [RkkfLanguage.German] = (
            new[] { "Lukas", "Jonas", "Felix", "Maximilian", "Paul", "Stefan", "Michael", "Thomas", "Andreas", "Matthias", "Florian", "Karl" },
            new[] { "Anna", "Lena", "Laura", "Julia", "Sophie", "Katharina", "Sabine", "Claudia", "Monika", "Marie" },
            new[] { ("Müller", "Müller"), ("Schmidt", "Schmidt"), ("Schneider", "Schneider"), ("Fischer", "Fischer"), ("Weber", "Weber"),
             ("Meyer", "Meyer"), ("Wagner", "Wagner"), ("Becker", "Becker"), ("Hoffmann", "Hoffmann"), ("Koch", "Koch") }),
    };

    /// <summary>A line in the sub's language, with its arguments filled in.</summary>
    internal static string T(RkkfLanguage lang, string key, params object[] args)
    {
        if (!Lines.TryGetValue(key, out var forms)) return key;
        return string.Format(forms[(int)lang], args);
    }

    // Order of the forms: Russian, Lithuanian, Polish, Belarusian, German.
    private static readonly Dictionary<string, string[]> Lines = new()
    {
        ["war"] = [
            "Подлодка противника, вы объявлены врагом РККФ. Открываем огонь!",
            "Priešo povandeninis laive, esate paskelbti RKKF priešu. Atidengiame ugnį!",
            "Wrogi okręcie, zostaliście uznani za wroga RKKF. Otwieramy ogień!",
            "Варожая падлодка, вы абвешчаны ворагам РККФ. Адкрываем агонь!",
            "Feindliches U-Boot, ihr seid zum Feind der RKKF erklärt. Feuer frei!"],
        ["attacked"] = [
            "Нападение на экипаж РККФ! Отвечаем огнём.",
            "Užpuolė RKKF įgulą! Atsakome ugnimi.",
            "Atak na załogę RKKF! Odpowiadamy ogniem.",
            "Напад на экіпаж РККФ! Адказваем агнём.",
            "Angriff auf die Besatzung der RKKF! Wir erwidern das Feuer."],
        ["hail_legat"] = [
            "Подлодка «{0}», я штабная подлодка РККФ «{1}», код {2}. Проходим маршрутом, отряды могут выходить за борт против угроз. Стыковка не требуется.",
            "Povandeninis laive „{0}“, čia RKKF štabo povandeninis laivas „{1}“, kodas {2}. Plaukiame maršrutu, būriai gali išeiti už borto prieš grėsmes. Švartuotis nereikia.",
            "Okręt „{0}”, tu okręt sztabowy RKKF „{1}”, kod {2}. Przechodzimy trasą, oddziały mogą wychodzić za burtę przeciw zagrożeniom. Dokowanie niepotrzebne.",
            "Падлодка «{0}», я штабная падлодка РККФ «{1}», код {2}. Праходзім маршрутам, атрады могуць выходзіць за борт супраць пагроз. Стыкоўка не патрабуецца.",
            "U-Boot „{0}“, hier Stabs-U-Boot der RKKF „{1}“, Code {2}. Wir passieren die Route, Trupps können gegen Bedrohungen außenbords gehen. Kein Andocken erforderlich."],
        ["sortie"] = [
            "Отряд — за борт! Цель: {0}.",
            "Būrys — už borto! Taikinys: {0}.",
            "Oddział za burtę! Cel: {0}.",
            "Атрад — за борт! Мэта: {0}.",
            "Trupp von Bord! Ziel: {0}."],
        ["practice_intern"] = [
            "Курсант-{0} {1} переходит к вам на практику до конца стоянки.",
            "Kursantas {0} {1} pereina pas jus praktikai iki stovėjimo pabaigos.",
            "Kursant-{0} {1} przechodzi do was na praktykę do końca postoju.",
            "Курсант-{0} {1} пераходзіць да вас на практыку да канца стаянкі.",
            "Kadett ({0}) {1} kommt bis zum Ende des Aufenthalts zu euch ins Praktikum."],
        ["w_engineer"] = ["инженер", "inžinierius", "inżynier", "інжынер", "Ingenieur"],
        ["w_medic"] = ["медик", "medikas", "medyk", "медык", "Sanitäter"],
        ["practice_soldiers"] = [
            "Отделение краснофлотцев, {0} человек, переходит к вам на практику — займём ваши орудия.",
            "Raudonųjų jūreivių skyrius, {0} žmonės, pereina pas jus praktikai — užimsime jūsų pabūklus.",
            "Drużyna czerwonoflotowców, {0} ludzi, przechodzi do was na praktykę — obsadzimy wasze działa.",
            "Аддзяленне чырвонафлоцкіх, {0} чалавек, пераходзіць да вас на практыку — зоймем вашы гарматы.",
            "Ein Trupp Rotflottisten, {0} Mann, kommt zu euch ins Praktikum — wir besetzen eure Geschütze."],
        ["marx_1"] = [
            "Товарищи, классовое сознание — наш главный щит, крепче любой обшивки.",
            "Draugai, klasinė sąmonė — mūsų pagrindinis skydas, tvirtesnis už bet kokį korpusą.",
            "Towarzysze, świadomość klasowa to nasza główna tarcza, mocniejsza niż każde poszycie.",
            "Таварышы, класавая свядомасць — наш галоўны шчыт, мацнейшы за любую абшыўку.",
            "Genossen, Klassenbewusstsein ist unser wichtigster Schild, stärker als jede Panzerung."],
        ["marx_2"] = [
            "Средства производства — тому, кто их обслуживает. Реактор принадлежит экипажу!",
            "Gamybos priemonės — tiems, kurie jas prižiūri. Reaktorius priklauso įgulai!",
            "Środki produkcji dla tych, którzy je obsługują. Reaktor należy do załogi!",
            "Сродкі вытворчасці — таму, хто іх абслугоўвае. Рэактар належыць экіпажу!",
            "Die Produktionsmittel denen, die sie bedienen. Der Reaktor gehört der Besatzung!"],
        ["marx_3"] = [
            "Коалиция торгует нашей кровью. Мы держим вахту за весь трудовой народ Европы.",
            "Koalicija prekiauja mūsų krauju. Mes budime už visą Europos darbo liaudį.",
            "Koalicja handluje naszą krwią. Trzymamy wachtę za cały lud pracujący Europy.",
            "Кааліцыя гандлюе нашай крывёю. Мы нясём вахту за ўвесь працоўны народ Еўропы.",
            "Die Koalition handelt mit unserem Blut. Wir halten Wache für das ganze arbeitende Volk Europas."],
        ["marx_4"] = [
            "Бытие определяет сознание: кто стоит у насоса, тот знает цену воздуху.",
            "Būtis lemia sąmonę: kas stovi prie siurblio, tas žino oro kainą.",
            "Byt określa świadomość: kto stoi przy pompie, ten zna cenę powietrza.",
            "Быццё вызначае свядомасць: хто стаіць ля помпы, той ведае цану паветру.",
            "Das Sein bestimmt das Bewusstsein: Wer an der Pumpe steht, kennt den Preis der Luft."],
        // «Интернационал»: Эжен Потье (1871); русский текст — Аркадий Коц (1902), польский — Болеслав Червенский (1880-е),
        // немецкий — Эмиль Лукхардт (1910): общественное достояние. Литовские и белорусские экипажи поют русский текст.
        ["song_internationale"] = [
            "♪ Вставай, проклятьем заклеймённый, весь мир голодных и рабов! Кипит наш разум возмущённый и в смертный бой вести готов. ♪",
            "♪ Вставай, проклятьем заклеймённый, весь мир голодных и рабов! Кипит наш разум возмущённый и в смертный бой вести готов. ♪",
            "♪ Wyklęty powstań ludu ziemi, powstańcie, których dręczy głód! Myśl nowa blaski promiennemi dziś wiedzie nas na bój, na trud. ♪",
            "♪ Вставай, проклятьем заклеймённый, весь мир голодных и рабов! Кипит наш разум возмущённый и в смертный бой вести готов. ♪",
            "♪ Wacht auf, Verdammte dieser Erde, die stets man noch zum Hungern zwingt! Das Recht wie Glut im Kraterherde nun mit Macht zum Durchbruch dringt. ♪"],
        // «Краснофлотцы, вперёд!» — свой текст мода.
        ["song_forward"] = [
            "♪ Краснофлотцы, вперёд! Сквозь глубины и лёд нас Устав и товарищ ведёт! ♪",
            "♪ Raudonieji jūreiviai, pirmyn! Per gelmes ir ledą mus Statutas ir draugas veda! ♪",
            "♪ Czerwonoflotowcy, naprzód! Przez głębiny i lód Statut i towarzysz nas wiodą! ♪",
            "♪ Чырвонафлоцкія, наперад! Праз глыбіні і лёд нас Статут і таварыш вядзе! ♪",
            "♪ Rotflottisten, voran! Durch die Tiefe und Eis führen Satzung und Genosse uns an! ♪"],
        ["boarding"] = [
            "Абордажная группа — на их борт! Оружие к бою!",
            "Abordažo grupė — į jų laivą! Ginklus parengti!",
            "Grupa abordażowa na ich pokład! Broń do boju!",
            "Абардажная група — на іх борт! Зброю да бою!",
            "Entertrupp auf ihr Boot! Waffen bereit!"],
        ["mayday"] = [
            "Сигнал бедствия! Код {0}, затопление {1}%. Всем, кто слышит, — нужна помощь!",
            "Nelaimės signalas! Kodas {0}, užlieta {1}%. Visiems, kas girdi, — reikia pagalbos!",
            "Sygnał alarmowy! Kod {0}, zalanie {1}%. Do wszystkich, którzy słyszą — potrzebujemy pomocy!",
            "Сігнал бедства! Код {0}, затапленне {1}%. Усім, хто чуе, — патрэбна дапамога!",
            "Notruf! Code {0}, Flutung {1} %. An alle, die uns hören — wir brauchen Hilfe!"],
        ["evac_plea"] = [
            "«{0}», наша подлодка тонет! Плыву к вам, откройте люк, примите на борт!",
            "„{0}“, mūsų laivas skęsta! Plaukiu pas jus, atidarykite liuką, priimkite į laivą!",
            "„{0}”, nasz okręt tonie! Płynę do was, otwórzcie właz, przyjmijcie na pokład!",
            "«{0}», наша падлодка тоне! Плыву да вас, адчыніце люк, прыміце на борт!",
            "„{0}“, unser Boot sinkt! Ich schwimme zu euch, öffnet die Luke, nehmt mich an Bord!"],
        ["aid_coming"] = [
            "Видим ваше бедственное положение. Идём на помощь: ремонтная бригада и санитар — к вам.",
            "Matome jūsų nelaimę. Skubame padėti: remonto brigada ir sanitaras — pas jus.",
            "Widzimy, że jesteście w niebezpieczeństwie. Idziemy z pomocą: ekipa remontowa i sanitariusz do was.",
            "Бачым вашае бядотнае становішча. Ідзём на дапамогу: рамонтная брыгада і санітар — да вас.",
            "Wir sehen eure Notlage. Wir kommen zu Hilfe: Reparaturtrupp und Sanitäter zu euch."],
        ["aid_done"] = [
            "Помощь оказана. Возвращаемся на борт.",
            "Pagalba suteikta. Grįžtame į laivą.",
            "Pomoc udzielona. Wracamy na pokład.",
            "Дапамога аказана. Вяртаемся на борт.",
            "Hilfe geleistet. Wir kehren an Bord zurück."],
        ["hunt_pirates"] = [
            "Цель — пираты. Идём на перехват, огонь на поражение!",
            "Taikinys — piratai. Einame perimti, šaudome!",
            "Cel: piraci. Idziemy na przechwycenie, ogień!",
            "Мэта — піраты. Ідзём на перахоп, агонь на паражэнне!",
            "Ziel: Piraten. Wir fangen sie ab, Feuer frei!"],
        ["hunt_coalition"] = [
            "Подлодка Коалиции в районе. Атакуем!",
            "Koalicijos povandeninis laivas rajone. Atakuojame!",
            "Okręt Koalicji w rejonie. Atakujemy!",
            "Падлодка Кааліцыі ў раёне. Атакуем!",
            "U-Boot der Koalition im Gebiet. Angriff!"],
        ["hunt_done"] = [
            "Цель подавлена. Возвращаемся к заданию.",
            "Taikinys sunaikintas. Grįžtame prie užduoties.",
            "Cel zneutralizowany. Wracamy do zadania.",
            "Мэта падаўлена. Вяртаемся да задання.",
            "Ziel ausgeschaltet. Zurück zum Auftrag."],
        ["research_arrive"] = [
            "Прибыли в район исследований. Работаем, дистанция — безопасная.",
            "Atvykome į tyrimų rajoną. Dirbame, atstumas saugus.",
            "Dotarliśmy do rejonu badań. Pracujemy, dystans bezpieczny.",
            "Прыбылі ў раён даследаванняў. Працуем, дыстанцыя бяспечная.",
            "Im Forschungsgebiet angekommen. Wir arbeiten, Abstand sicher."],
        ["research_done"] = [
            "Исследование завершено. Продолжаем движение.",
            "Tyrimas baigtas. Tęsiame kelionę.",
            "Badanie zakończone. Płyniemy dalej.",
            "Даследаванне завершана. Працягваем рух.",
            "Untersuchung abgeschlossen. Wir setzen die Fahrt fort."],
        ["uboat_hail_0"] = [
            "Подлодка «{0}», говорит челнок РККФ «{1}». Иду один, транзитом через ваш участок. Привет экипажу!",
            "Povandeninis laive „{0}“, kalba RKKF šaudyklė „{1}“. Plaukiu vienas, tranzitu per jūsų ruožą. Linkėjimai įgulai!",
            "Okręt „{0}”, mówi wahadłowiec RKKF „{1}”. Płynę sam, tranzytem przez wasz odcinek. Pozdrowienia dla załogi!",
            "Падлодка «{0}», гаворыць чоўн РККФ «{1}». Іду адзін, транзітам праз ваш участак. Прывітанне экіпажу!",
            "U-Boot „{0}“, hier Pendelboot der RKKF „{1}“. Ich fahre allein, im Transit durch euren Abschnitt. Grüße an die Besatzung!"],
        ["uboat_hail_1"] = [
            "«{0}», это снова «{1}». Вижу вас на сонаре — красиво идёте. Держитесь там!",
            "„{0}“, vėl „{1}“. Matau jus sonare — gražiai plaukiate. Laikykitės!",
            "„{0}”, znowu „{1}”. Widzę was na sonarze — ładnie płyniecie. Trzymajcie się!",
            "«{0}», гэта зноў «{1}». Бачу вас на сонары — прыгожа ідзяце. Трымайцеся!",
            "„{0}“, hier wieder „{1}“. Ich sehe euch auf dem Sonar — schön unterwegs. Haltet durch!"],
        ["uboat_hail_2"] = [
            "«{0}», «{1}» на связи. Одному тут тихо, хоть с вами поговорю. Как у вас — всё живы?",
            "„{0}“, „{1}“ ryšyje. Vienam čia tylu, bent su jumis pasikalbėsiu. Kaip jūs — visi gyvi?",
            "„{0}”, „{1}” na łączności. Samemu tu cicho, choć z wami pogadam. Jak u was — wszyscy cali?",
            "«{0}», «{1}» на сувязі. Аднаму тут ціха, хоць з вамі пагавару. Як у вас — усе жывыя?",
            "„{0}“, „{1}“ auf Empfang. Allein ist es still hier, ich rede wenigstens mit euch. Wie steht's — alle am Leben?"],
        ["uboat_hail_3"] = [
            "«{0}», от «{1}» — салют! Тварей по курсу не видел, но вы смотрите в оба.",
            "„{0}“, nuo „{1}“ — saliutas! Padarų kurse nemačiau, bet jūs žiūrėkite atidžiai.",
            "„{0}”, od „{1}” — salut! Potworów na kursie nie widziałem, ale miejcie oczy szeroko otwarte.",
            "«{0}», ад «{1}» — салют! Пачвар па курсе не бачыў, але вы глядзіце ў абодва.",
            "„{0}“, von „{1}“ — Gruß! Keine Kreaturen auf Kurs gesehen, aber haltet die Augen offen."],
        ["uboat_bye"] = [
            "«{0}», ухожу дальше. Попутной воды, товарищи!",
            "„{0}“, plaukiu toliau. Geros kelionės, draugai!",
            "„{0}”, płynę dalej. Pomyślnej wody, towarzysze!",
            "«{0}», іду далей. Спадарожнай вады, таварышы!",
            "„{0}“, ich fahre weiter. Gute Fahrt, Genossen!"],
        ["hail_research"] = [
            "Подлодка «{0}», я исследовательская подлодка РККФ «{1}», код {2}. Следуем по исследовательскому заданию. Стыковка не требуется.",
            "Povandeninis laive „{0}“, čia RKKF tyrimų povandeninis laivas „{1}“, kodas {2}. Vykdome tyrimų užduotį. Švartuotis nereikia.",
            "Okręt „{0}”, tu okręt badawczy RKKF „{1}”, kod {2}. Wykonujemy zadanie badawcze. Dokowanie niepotrzebne.",
            "Падлодка «{0}», я даследчая падлодка РККФ «{1}», код {2}. Ідзём па даследчым заданні. Стыкоўка не патрабуецца.",
            "U-Boot „{0}“, hier Forschungs-U-Boot der RKKF „{1}“, Code {2}. Wir folgen einem Forschungsauftrag. Kein Andocken erforderlich."],
        ["dock_unavailable"] = [
            "Стыковочный узел недоступен. Стыковку отменяем.",
            "Švartavimosi mazgas nepasiekiamas. Švartavimąsi atšaukiame.",
            "Węzeł dokujący niedostępny. Odwołujemy dokowanie.",
            "Стыковачны вузел недаступны. Стыкоўку адмяняем.",
            "Andockstelle nicht verfügbar. Andocken abgebrochen."],
        ["dock_approach"] = [
            "Принято. Заходим на стыковку сверху.",
            "Priimta. Švartuojamės iš viršaus.",
            "Przyjąłem. Podchodzimy do dokowania od góry.",
            "Прынята. Заходзім на стыкоўку зверху.",
            "Verstanden. Wir docken von oben an."],
        ["docked_excellent"] = [
            "Стыковка завершена. Принимайте снабжение.",
            "Prisišvartavome. Priimkite atsargas.",
            "Dokowanie zakończone. Przyjmijcie zaopatrzenie.",
            "Стыкоўка завершана. Прымайце забеспячэнне.",
            "Angedockt. Nehmt den Nachschub in Empfang."],
        ["docked_bad"] = [
            "Стыковка завершена. Досмотр по статье 29 Устава: экипажу оставаться на местах.",
            "Prisišvartavome. Patikrinimas pagal Statuto 29 straipsnį: įgulai likti savo vietose.",
            "Dokowanie zakończone. Kontrola zgodnie z art. 29 Statutu: załoga pozostaje na stanowiskach.",
            "Стыкоўка завершана. Агляд паводле артыкула 29 Статута: экіпажу заставацца на месцах.",
            "Angedockt. Kontrolle nach Artikel 29 der Satzung: Besatzung bleibt auf ihren Posten."],
        ["docked_normal"] = [
            "Стыковка завершена. Стоим по плану.",
            "Prisišvartavome. Stovime pagal planą.",
            "Dokowanie zakończone. Stoimy zgodnie z planem.",
            "Стыкоўка завершана. Стаім па плане.",
            "Angedockt. Wir liegen planmäßig."],
        ["hail_shuttle"] = [
            "Подлодка «{0}», я челнок РККФ «{1}», код {2}. Цель — {3}. Состав — {4}. Груз — {5}. Признаков заражения и аварии нет. Прошу стыковку.",
            "Povandeninis laive „{0}“, čia RKKF šaudyklė „{1}“, kodas {2}. Tikslas — {3}. Įgula — {4}. Krovinys — {5}. Užkrato ir avarijos požymių nėra. Prašome leidimo švartuotis.",
            "Okręt „{0}”, tu prom RKKF „{1}”, kod {2}. Cel: {3}. Skład: {4}. Ładunek: {5}. Brak oznak skażenia i awarii. Proszę o zgodę na dokowanie.",
            "Падлодка «{0}», я чоўн РККФ «{1}», код {2}. Мэта — {3}. Склад — {4}. Груз — {5}. Прыкмет заражэння і аварыі няма. Прашу стыкоўку.",
            "U-Boot „{0}“, hier Pendelboot der RKKF „{1}“, Code {2}. Zweck: {3}. Besatzung: {4}. Fracht: {5}. Keine Anzeichen von Infektion oder Havarie. Bitte um Andockerlaubnis."],
        ["p_repair_supply"] = ["ремонт подлодки и доставка снабжения", "povandeninio laivo remontas ir atsargų pristatymas",
            "naprawa okrętu i dostawa zaopatrzenia", "рамонт падлодкі і дастаўка забеспячэння", "Reparatur des U-Boots und Nachschublieferung"],
        ["p_repair"] = ["ремонт подлодки", "povandeninio laivo remontas", "naprawa okrętu", "рамонт падлодкі", "Reparatur des U-Boots"],
        ["p_supply"] = ["доставка снабжения", "atsargų pristatymas", "dostawa zaopatrzenia", "дастаўка забеспячэння", "Nachschublieferung"],
        ["p_search"] = ["досмотр подлодки", "povandeninio laivo patikrinimas", "kontrola okrętu", "агляд падлодкі", "Kontrolle des U-Boots"],
        ["p_planned"] = ["плановый контакт и стоянка", "planinis kontaktas ir stovėjimas", "planowy kontakt i postój", "планавы кантакт і стаянка",
            "planmäßiger Kontakt und Aufenthalt"],
        ["cargo_crate"] = ["ящик снабжения", "atsargų dėžė", "skrzynia zaopatrzenia", "скрыня забеспячэння", "eine Nachschubkiste"],
        ["cargo_standard"] = ["штатный", "įprastas", "standardowy", "штатны", "regulär"],
        ["repair_start"] = [
            "Ремонтная бригада — на борт. Пробоин: {0}, неисправностей: {1}.",
            "Remonto brigada — į jūsų laivą. Pramušimų: {0}, gedimų: {1}.",
            "Ekipa remontowa na pokład. Przebić: {0}, usterek: {1}.",
            "Рамонтная брыгада — на борт. Прабоін: {0}, няспраўнасцяў: {1}.",
            "Reparaturtrupp an Bord. Lecks: {0}, Schäden: {1}."],
        ["repair_done"] = [
            "Ремонт завершён, повреждений не осталось.",
            "Remontas baigtas, pažeidimų neliko.",
            "Naprawa zakończona, uszkodzeń już nie ma.",
            "Рамонт завершаны, пашкоджанняў не засталося.",
            "Reparatur abgeschlossen, keine Schäden mehr."],
        ["repair_timeout"] = [
            "Ремонт окончен по времени, осталось повреждений: {0}.",
            "Remonto laikas baigėsi, liko pažeidimų: {0}.",
            "Czas naprawy minął, pozostało uszkodzeń: {0}.",
            "Рамонт скончаны па часе, засталося пашкоджанняў: {0}.",
            "Reparatur aus Zeitgründen beendet, verbleibende Schäden: {0}."],
        ["crate"] = [
            "Ящик снабжения передан: {0}.",
            "Atsargų dėžė perduota: {0}.",
            "Skrzynia zaopatrzenia przekazana: {0}.",
            "Скрыня забеспячэння перададзена: {0}.",
            "Nachschubkiste übergeben: {0}."],
        ["k_med"] = ["медицина", "vaistai", "leki", "медыцына", "Medizin"],
        ["k_ammo"] = ["боеприпасы", "šaudmenys", "amunicja", "боепрыпасы", "Munition"],
        ["k_min"] = ["минералы", "mineralai", "minerały", "мінералы", "Mineralien"],
        ["undock_supply"] = [
            "Снабжение передано. Отстыковываемся.",
            "Atsargos perduotos. Atsišvartuojame.",
            "Zaopatrzenie przekazane. Oddokowujemy.",
            "Забеспячэнне перададзена. Адстыкоўваемся.",
            "Nachschub übergeben. Wir legen ab."],
        ["undock_stay"] = [
            "Стоянка окончена. Отстыковываемся.",
            "Stovėjimas baigtas. Atsišvartuojame.",
            "Postój zakończony. Oddokowujemy.",
            "Стаянка скончана. Адстыкоўваемся.",
            "Aufenthalt beendet. Wir legen ab."],
        ["undock_search"] = [
            "Досмотр окончен, нарушений не выявлено. Отстыковываемся.",
            "Patikrinimas baigtas, pažeidimų nerasta. Atsišvartuojame.",
            "Kontrola zakończona, nie stwierdzono naruszeń. Oddokowujemy.",
            "Агляд скончаны, парушэнняў не выяўлена. Адстыкоўваемся.",
            "Kontrolle beendet, keine Verstöße festgestellt. Wir legen ab."],
        ["mining_stop"] = [
            "Остановка для добычи: минералов в радиусе 200 м — {0}. Механики — за борт.",
            "Sustojame kasybai: mineralų 200 m spinduliu — {0}. Mechanikai — už borto.",
            "Postój na wydobycie: minerałów w promieniu 200 m — {0}. Mechanicy za burtę.",
            "Прыпынак для здабычы: мінералаў у радыусе 200 м — {0}. Механікі — за борт.",
            "Halt zum Abbau: Mineralien im Umkreis von 200 m — {0}. Mechaniker von Bord."],
        ["hail_mining"] = [
            "Подлодка «{0}», я добывающая подлодка РККФ «{1}», код {2}. Ведём добычу минералов по маршруту, механики могут быть за бортом. Стыковка не требуется.",
            "Povandeninis laive „{0}“, čia RKKF kasybos povandeninis laivas „{1}“, kodas {2}. Maršrute kasame mineralus, mechanikai gali būti už borto. Švartuotis nereikia.",
            "Okręt „{0}”, tu okręt wydobywczy RKKF „{1}”, kod {2}. Wydobywamy minerały na trasie, mechanicy mogą być za burtą. Dokowanie niepotrzebne.",
            "Падлодка «{0}», я здабываючая падлодка РККФ «{1}», код {2}. Вядзём здабычу мінералаў па маршруце, механікі могуць быць за бортам. Стыкоўка не патрабуецца.",
            "U-Boot „{0}“, hier Bergbau-U-Boot der RKKF „{1}“, Code {2}. Wir bauen entlang der Route Mineralien ab, Mechaniker können außenbords sein. Kein Andocken erforderlich."],
    };
}
