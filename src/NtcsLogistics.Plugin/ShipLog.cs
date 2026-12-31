using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// «Судовой журнал» (the game's handheld terminal) in the chief medic bot's pocket: for every death of our crew he writes the time,
/// the name and post, a short course of the illness, and the cause in the form of the РККФ regulation —
/// «Смерть в результате ___ шока, вызванного ___». The shock is the one that started the cascade: the first of the tracked shock
/// signs that crossed its threshold (Neurotrauma's own traumatic and hemotransfusion shock included); the cause is the wound or
/// agent before it, and who inflicted it.
/// </summary>
internal static class ShipLog
{
    private const string Prefab = "handheldterminal";
    private const float SampleSeconds = 2;
    private const int LineLength = 190;   // the terminal takes up to 200 characters per line

    private static Item? book;

    /// <summary>Marks our book (a player's own handheld terminal is never touched).</summary>
    private static readonly Identifier BookTag = "ntcs_shiplog".ToIdentifier();
    private static float timer;

    /// <summary>One sign: the Neurotrauma / game affliction, its threshold, how the course of illness names it, and the shock it starts.</summary>
    private readonly record struct Sign(string Id, float Threshold, string Text, string? Shock, string? Cause = null);

    // Shocks: гиповолемический, кардиогенный, оксигенный, травматический, нейрогенный, септический, распределительный, гемотрансфузионный.
    private static readonly Sign[] Signs =
    [
        new("gunshotwound", 5, "огнестрельные ранения", null, "огнестрельными ранениями"),
        new("lacerations", 10, "рваные раны", null, "рваными ранами"),
        new("bitewounds", 10, "укусы", null, "укусами"),
        new("explosiondamage", 10, "взрывная травма", null, "взрывной травмой"),
        new("blunttrauma", 30, "сильный ушиб", null, "тупой травмой"),
        new("internaldamage", 30, "внутренняя травма", null, "внутренней травмой"),
        new("burn", 40, "ожоги", null, "ожогами"),
        new("fracturedskull", 1, "перелом черепа", "нейрогенный", "переломом черепа"),
        new("fracturedneck", 1, "перелом шеи", "нейрогенный", "переломом шеи"),
        new("spinalcordinjury", 1, "травма спинного мозга", "нейрогенный", "травмой спинного мозга"),
        new("fracturedribs", 1, "перелом рёбер", null, "переломом рёбер"),
        new("aorticrupture", 1, "разрыв аорты", "гиповолемический", "разрывом аорты"),
        new("arterialcut", 1, "рассечение артерии", "гиповолемический", "рассечением артерии"),
        new("bloodloss", 40, "кровопотеря", "гиповолемический"),
        new("tamponade", 10, "тампонада сердца", "кардиогенный", "тампонадой сердца"),
        // «NT Cardiology» (without it these never appear)
        new("chr_hemorrhagic_stroke", 1, "геморрагический инсульт", "нейрогенный", "геморрагическим инсультом"),
        new("chr_massive_stroke", 1, "обширный инсульт", "нейрогенный", "обширным инсультом"),
        new("chr_pulmonary_embolism", 1, "тромб в лёгких", "оксигенный", "тромбоэмболией лёгких"),
        new("chr_coronary_embolism", 1, "эмболия сосуда сердца", "кардиогенный", "эмболией коронарной артерии"),
        new("chr_coronary_thrombosis", 1, "тромбоз сосуда сердца", "кардиогенный", "тромбозом коронарной артерии"),
        new("chr_acute_heart_failure", 1, "острая сердечная недостаточность", "кардиогенный", "острой сердечной недостаточностью"),
        new("chr_varices_bleeding", 1, "кровотечение из вен пищевода", "гиповолемический", "кровотечением из вен пищевода"),
        new("chr_hepatic_coma", 1, "печёночная кома", null, "печёночной комой"),
        new("chr_respiratory_failure", 1, "дыхательная недостаточность", "оксигенный", "дыхательной недостаточностью"),
        new("heartattack", 1, "инфаркт", "кардиогенный", "инфарктом"),
        new("fibrillation", 30, "фибрилляция", "кардиогенный"),
        new("pneumothorax", 30, "пневмоторакс", "оксигенный", "пневмотораксом"),
        new("cyanidepoisoning", 10, "отравление цианидом", "оксигенный", "отравлением цианидом"),
        new("respiratoryarrest", 1, "остановка дыхания", "оксигенный"),
        new("oxygenlow", 60, "удушье", "оксигенный", "удушьем"),
        new("barotrauma", 5, "баротравма", "распределительный", "баротравмой"),
        new("opiateoverdose", 30, "передозировка опиатов", "распределительный", "передозировкой опиатов"),
        new("hemotransfusionshock", 1, "переливание чужой группы крови", "гемотрансфузионный", "переливанием несовместимой крови"),
        new("traumaticshock", 5, "травматический шок", "травматический"),
        new("infectedcavity", 20, "заражение брюшной полости", "септический", "инфицированием брюшной полости"),
        new("sepsis", 10, "сепсис", "септический", "сепсисом"),
        new("cardiacarrest", 1, "остановка сердца", null),
        new("coma", 1, "кома", null),
    ];

    private static readonly Dictionary<Character, List<(double At, Sign Sign)>> history = new();
    private static readonly HashSet<Character> written = new();

    internal static void OnRoundStarted(Action<string, Color?> print)
    {
        history.Clear();
        written.Clear();
        book = null;
        timer = 5;   // the crew is spawned a moment after the round starts
        pendingStart = true;
        startPrint = print;
    }

    private static bool pendingStart;
    private static Action<string, Color?>? startPrint;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = SampleSeconds;
        if (pendingStart) { pendingStart = false; Issue(startPrint ?? print); }
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsHuman || c.Removed || !c.IsOurCrew()) continue;
            if (c.IsDead)
            {
                if (history.ContainsKey(c) && written.Add(c)) Write(c, print);
                continue;
            }
            if (!history.TryGetValue(c, out var seen)) history[c] = seen = new();
            foreach (var s in Signs)
            {
                if (seen.Any(e => e.Sign.Id == s.Id)) continue;
                if (c.CharacterHealth.GetAfflictionStrengthByIdentifier(s.Id.ToIdentifier()) >= s.Threshold) seen.Add((now, s));
            }
        }
        history.Keys.Where(k => k.Removed).ToList().ForEach(k => history.Remove(k));
    }

    /// <summary>
    /// The chief medic bot (the best at medicine) gets a clean book every round: an old one from an earlier round is taken away
    /// (removed, not cleared, so every player's copy is gone too) and a new one issued.
    /// </summary>
    private static void Issue(Action<string, Color?> print)
    {
        if (ItemPrefab.FindByIdentifier(Prefab.ToIdentifier()) is not ItemPrefab prefab || Entity.Spawner is null) return;
        var medic = Character.CharacterList
            .Where(c => c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew() && c.HasJob("medicaldoctor") && c.Inventory is not null)
            .OrderByDescending(c => c.GetSkillLevel("medical".ToIdentifier())).FirstOrDefault();
        if (medic is null) return;
        foreach (var old in Item.ItemList.Where(i => i.Prefab == prefab && !i.Removed && i.HasTag(BookTag)).ToList())
            Entity.Spawner.AddItemToRemoveQueue(old);
        Entity.Spawner.AddItemToSpawnQueue(prefab, medic.Inventory, onSpawned: item =>
        {
            book = item;
            Census.MarkOwned(item);
            item.AddTag(BookTag);
            var sub = Submarine.MainSub?.Info?.DisplayName.Value ?? "";
            Put($"СУДОВОЙ ЖУРНАЛ медслужбы. Рейс {DateTime.Now:dd.MM HH:mm}{(sub.Length > 0 ? $", «{sub}»" : "")}. Ведёт: {medic.Name}.");
            print($"судовой журнал выдан главному медику — {medic.Name}", Color.LightBlue);
        });
    }

    private static void Write(Character dead, Action<string, Color?> print)
    {
        var events = history.GetValueOrDefault(dead) ?? new();
        var shockEvent = events.FirstOrDefault(e => e.Sign.Shock is not null);
        var shock = shockEvent.Sign.Shock ?? ShockByCause(dead);
        // What caused it: the wound or agent just before the cascade began (or the shock sign's own cause), and who did it.
        var before = events.Where(e => e.Sign.Cause is not null && (shockEvent.Sign.Id is null || e.At <= shockEvent.At)).ToList();
        var causeEvent = before.LastOrDefault(e => e.Sign.Shock is null);
        var cause = causeEvent.Sign.Cause ?? shockEvent.Sign.Cause ?? before.LastOrDefault().Sign.Cause ?? CauseByDeath(dead);
        var killer = Ledger.KillerOf(dead) ?? Ledger.Wounder(dead);
        var who = Moods.IsSuicide(dead) ? " (самоубийство)"
            : Security.IsSentenced(dead) ? " (по приговору)"
            : killer is not null && killer != dead ? $" ({killer.Name})" : "";
        var post = dead.Info?.Job?.Name.Value is { Length: > 0 } j ? $", {j}" : "";
        var course = string.Join("; ", events.Take(6).Select(e => $"{TimeOf(e.At)} {e.Sign.Text}"));
        var verdict = $"Смерть в результате {shock} шока, вызванного {cause}{who}.";

        Put($"{DateTime.Now:HH:mm} — {dead.Name}{post}.");
        if (course.Length > 0) Put($"Течение: {course}.");
        Put(verdict);
        // The crew tells it as people do — torn apart, drowned, burnt, shot — not in the medic's words (they cannot know the shock).
        var lay = LayCause(dead, killer, events);
        Tales.Witness("death", dead.Name, lay, dead.WorldPosition, dead.CurrentHull);
        if (Kin.OnDeath(dead, lay) is { } kinLine) Put(kinLine);
        Rkkf.Log($"судовой журнал: {dead.Name} — {verdict}{(course.Length > 0 ? $" Течение: {course}." : "")}", null);
        if (Holder() is { IsDead: false, IsIncapacitated: false } medic && medic != dead)
            medic.Speak($"Записал в судовой журнал: {dead.Name}.", identifier: $"ntcslogistics.shiplog.{dead.ID}".ToIdentifier(), minDurationBetweenSimilar: 1);
        _ = print;
    }

    /// <summary>How the crew would put it: what they saw, in plain words.</summary>
    private static string LayCause(Character dead, Character? killer, List<(double At, Sign Sign)> events)
    {
        var f = dead.Info?.IsFemale == true;
        string V(string male, string female) => f ? female : male;
        bool Had(string id) => events.Any(e => e.Sign.Id == id);
        var cause = dead.CauseOfDeath;
        var aff = cause?.Affliction?.Identifier.Value ?? "";
        if (Security.IsSentenced(dead)) return "казнили по приговору";
        if (Moods.IsSuicide(dead)) return Had("cyanidepoisoning") || aff.Contains("cyanide") ? V("отравился цианидом — сам", "отравилась цианидом — сама") : V("покончил с собой", "покончила с собой");
        if (killer is { IsHuman: false })
            return $"растерзала тварь — {killer!.DisplayName}";
        if (killer is { IsHuman: true } man && man != dead)
        {
            var mf = man.Info?.IsFemale == true;
            if (Had("gunshotwound") || aff.Contains("gunshot")) return $"{(mf ? "застрелила" : "застрелил")} {man.Name}";
            if (Had("explosiondamage") || aff.Contains("explosion")) return $"{(mf ? "подорвала" : "подорвал")} {man.Name}";
            return $"{(mf ? "забила" : "забил")} насмерть {man.Name}";
        }
        switch (cause?.Type)
        {
            case CauseOfDeathType.Drowning: return V("утонул", "утонула");
            case CauseOfDeathType.Suffocation: return V("задохнулся", "задохнулась");
            case CauseOfDeathType.Pressure: return "раздавило давлением — вода хлынула в отсек";
        }
        if (aff.Contains("husk")) return V("обратился в хаска", "обратилась в хаска");
        if (aff.Contains("barotrauma") || Had("barotrauma")) return "раздавило давлением — вода хлынула в отсек";
        if (aff.Contains("burn")) return V("сгорел заживо", "сгорела заживо");
        if (Had("cyanidepoisoning")) return V("отравился", "отравилась");
        if (Had("opiateoverdose")) return V("перебрал с морфием", "перебрала с морфием");
        if (Had("hemotransfusionshock")) return "влили кровь не той группы";
        if (Had("lacerations") || Had("bitewounds")) return "растерзали твари";
        if (Had("explosiondamage")) return "разорвало взрывом";
        if (Had("infectedcavity") || Had("sepsis")) return V("сгорел от заражения", "сгорела от заражения");
        if (Had("gunshotwound") || Had("bloodloss") || Had("aorticrupture") || Had("arterialcut")) return V("истёк кровью", "истекла кровью");
        if (Had("oxygenlow") || Had("respiratoryarrest") || Had("pneumothorax")) return V("задохнулся", "задохнулась");
        if (Had("burn")) return V("обгорел до смерти", "обгорела до смерти");
        if (Had("fracturedskull") || Had("fracturedneck") || Had("blunttrauma") || Had("internaldamage"))
            return V("разбился — переломало всего", "разбилась — переломало всю");
        return V("погиб — никто толком не понял как", "погибла — никто толком не понял как");
    }

    private static Character? Holder() => book?.GetRootInventoryOwner() as Character;

    /// <summary>When no shock sign was caught (a death within two seconds): from the game's cause of death.</summary>
    private static string ShockByCause(Character dead)
    {
        var aff = dead.CauseOfDeath?.Affliction?.Identifier.Value ?? "";
        return dead.CauseOfDeath?.Type switch
        {
            CauseOfDeathType.Pressure => "распределительный",
            CauseOfDeathType.Drowning or CauseOfDeathType.Suffocation => "оксигенный",
            _ when aff.Contains("barotrauma") => "распределительный",
            _ when aff.Contains("bloodloss") || aff.Contains("gunshot") || aff.Contains("laceration") || aff.Contains("bite") => "гиповолемический",
            _ when aff.Contains("oxygen") || aff.Contains("cyanide") => "оксигенный",
            _ when aff.Contains("sepsis") => "септический",
            _ when aff.Contains("neurotrauma") => "нейрогенный",
            _ => "травматический",
        };
    }

    private static string CauseByDeath(Character dead)
    {
        if (dead.CauseOfDeath?.Type is CauseOfDeathType.Pressure) return "баротравмой";
        if (dead.CauseOfDeath?.Type is CauseOfDeathType.Drowning) return "утоплением";
        if (dead.CauseOfDeath?.Type is CauseOfDeathType.Suffocation) return "удушьем";
        return dead.CauseOfDeath?.Affliction?.Name.Value is { Length: > 0 } n ? $"поражением «{n}»" : "неустановленной травмой";
    }

    private static string TimeOf(double at) => DateTime.Now.AddSeconds(at - Timing.TotalTime).ToString("HH:mm");

    /// <summary>Adds a line to the book (split at the terminal's limit) and sends it to the clients.</summary>
    private static void Put(string line)
    {
        // The game's Terminal class is internal: reached by reflection (its ShowMessage adds a line, as status effects do).
        if (book is not { Removed: false } item || item.Components.FirstOrDefault(c => c.GetType().Name == "Terminal") is not { } terminal) return;
        var type = terminal.GetType();
        foreach (var part in Split(line))
        {
            AccessTools.Property(type, "ShowMessage")?.SetValue(terminal, part);
#if SERVER
            if (GameMain.Server is not null)
            {
                // Each line goes with its own event data: without it the event reads the terminal's last output when it is sent,
                // and three lines written in one tick would reach the players as the last one three times.
                var data = type.GetNestedType("ServerEventData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                    is { } dataType ? Activator.CreateInstance(dataType, ++sent, part) : null;
                createEvent ??= typeof(Item).GetMethods().FirstOrDefault(m => m.Name == "CreateServerEvent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
                if (data is not null) createEvent?.MakeGenericMethod(type).Invoke(item, [terminal, data]);
            }
#endif
        }
    }

#if SERVER
    private static System.Reflection.MethodInfo? createEvent;
    private static int sent;
#endif

    private static IEnumerable<string> Split(string line)
    {
        while (line.Length > LineLength)
        {
            var cut = line.LastIndexOf(' ', LineLength);
            if (cut <= 0) cut = LineLength;
            yield return line[..cut];
            line = line[cut..].TrimStart();
        }
        if (line.Length > 0) yield return line;
    }
}
