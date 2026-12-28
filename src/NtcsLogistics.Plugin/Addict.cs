using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// One of the crew may be on the needle: a 10% chance when the crew is first seen, and 10% for each newcomer while there is nobody such.
/// He keeps it to himself and at every stop (in the mission mode, once a round, in calm) takes more than the last time: opium 1, 2, 3; then
/// morphine 1, 2, 3; then fentanyl 1, 2, 3. By the end it is a real overdose: without the medics he dies.
/// Pulled out of an overdose (it went over 50 and someone treated him), he is clean for good — and afraid of opiates: medics give him none
/// while he is awake, propofol before an operation instead; only when there is nothing else and his life is at stake they do it anyway,
/// and then he screams.
/// The stash is his own (it appears as he takes it): the medics' stores are not touched.
/// </summary>
[KeepNames]
internal static class Addict
{
    private const double Chance = 0.10;
    private const int LastStage = 9;
    private static readonly Identifier Overdose = "opiateoverdose".ToIdentifier(), Addiction = "opiateaddiction".ToIdentifier(),
        Withdrawal = "opiatewithdrawal".ToIdentifier();
    private static readonly string[] Opiates = ["opium", "antidama1", "antidama2"];
    private static readonly Random random = new();

    // Kept in the save.
    private static string who = "";
    private static int stage;
    private static readonly HashSet<string> rolled = new(), afraid = new();

    // This round.
    private static bool due = true, danger, treated;
    private static float overdose;
    private static int left;
    private static double nextDose, roundStart, dockedAt = -1, nextWord;
    private static Harmony? harmony;
    private static Action<string, Color?> log = (_, _) => { };
    internal static string Status = "не проверялось";

    internal static void Reset()
    {
        due = true;
        danger = treated = false;
        overdose = 0;
        left = 0;
        roundStart = Timing.TotalTime;
        dockedAt = -1;
        nextWord = 0;
        if (!Pastime.Campaign) Forget();   // the mission mode: a new crew every round
    }

    private static void Forget()
    {
        who = "";
        stage = 0;
        rolled.Clear();
        afraid.Clear();
    }

    /// <summary>«1 × опиум»: what the stage calls for.</summary>
    private static (string Id, int Count) Need(int s) => (Opiates[Math.Clamp((s - 1) / 3, 0, 2)], (s - 1) % 3 + 1);

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        log = print;
        var now = Timing.TotalTime;
        Roll();
        if (who.Length == 0) return;
        if (Life.Bots().FirstOrDefault(b => Life.Key(b) == who) is not { } man)
        {
            // Dead (his body is here) — it is over; merely not here yet — wait.
            if (Character.CharacterList.Any(c => c.IsDead && c.IsHuman && Life.Key(c) == who)) { log($"зависимый: {who} погиб", Color.Gray); who = ""; stage = 0; left = 0; }
            return;
        }
        if (Rescue(man)) return;
        if (left > 0) { Take(man, now); return; }

        var docked = Outpost.Docked();
        if (!docked) dockedAt = -1; else if (dockedAt < 0) dockedAt = now;
        if (due && Morale.Free(man) && man.Submarine == sub && (docked ? now - dockedAt > 60 : now - roundStart > 150 && Life.Calm(sub)))
        {
            due = false;
            stage = Math.Min(LastStage, stage + 1);
            var (id, count) = Need(stage);
            log($"зависимый: {man.Name} — доза {stage} из {LastStage}: {Census.DisplayName(id)} ×{count}", Color.Orange);
            Hide(man, sub, () => { left = count; nextDose = Timing.TotalTime + 3; });
            return;
        }
        if (now < nextWord || man.IsIncapacitated || Morale.Talking.Contains(man.ID)) return;
        nextWord = now + 100 + random.Next(120);
        if (Strength(man, Withdrawal) > 20) Say(man, Craving);
        else if (!due && Strength(man, Overdose) is > 5 and < 50) Say(man, High);
    }

    private static void Roll()
    {
        var bots = Life.Bots().ToList();
        if (bots.Count == 0 || bots.All(b => rolled.Contains(Life.Key(b)))) return;
        var fresh = bots.Where(b => rolled.Add(Life.Key(b))).ToList();
        if (who.Length > 0) return;
        if (fresh.Count == bots.Count)
        {
            // The whole crew is new: one roll for the sub, not one a man.
            if (random.NextDouble() < Chance) Start(fresh[random.Next(fresh.Count)]);
            return;
        }
        foreach (var b in fresh)
            if (random.NextDouble() < Chance) { Start(b); return; }
    }

    private static void Start(Character b)
    {
        who = Life.Key(b);
        stage = 0;
        log($"зависимый: на борту — {b.Name}", Color.Orange);
    }

    /// <summary>Away from the others first: a dry room with nobody in it, the nearest; 40 s and no such room reached — where he stands.</summary>
    private static void Hide(Character man, Submarine sub, Action then)
    {
        var place = Hull.HullList.Where(h => h.Submarine == sub && !h.IsWetRoom && h.WaterPercentage < 5 && h.FireSources.Count == 0 && h.Rect.Width > 150
                && !Character.CharacterList.Any(c => c != man && !c.IsDead && c.CurrentHull == h))
            .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, man.WorldPosition)).FirstOrDefault();
        if (place is null || man.AIController is not HumanAIController ai) { then(); return; }
        var done = false;
        void Once() { if (done) return; done = true; then(); }
        var walk = new GatherObjective(man, ai.ObjectiveManager, place, null, priority: 20, maxTime: 40) { OnArrive = Once };
        walk.ReleaseAt(Timing.TotalTime + 90);
        ai.ObjectiveManager.AddObjective(walk);
        Later.Invoke(Once, 45);
    }

    private static void Take(Character man, double now)
    {
        if (now < nextDose) return;
        if (man.IsIncapacitated || man.IsHandcuffed || man.Inventory is null) { left = 0; return; }
        var id = Need(stage).Id;
        if (!ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab)) { left = 0; return; }
        left--;
        nextDose = now + 15;
        Say(man, Opiates[0] == id ? Opium : Needle);
        Entity.Spawner?.AddItemToSpawnQueue(prefab, man.Inventory, onSpawned: item =>
        {
            Census.MarkOwned(item);
            if (man.IsDead || man.Removed) return;
            item.ApplyTreatment(man, man, man.AnimController.GetLimb(LimbType.Torso));
        });
        // Seen at it.
        if (Life.Bots().FirstOrDefault(b => b != man && Life.Able(b) && Life.SameRoom(b, man) && !Morale.Talking.Contains(b.ID)) is { } witness)
            Pastime.Say(witness, Pastime.Line(witness.HasJob("medicaldoctor") ? SeenByMedic : Seen, Ranks.Surname(man)), 3);
    }

    private static float Strength(Character c, Identifier affliction) => c.CharacterHealth?.GetAfflictionStrengthByIdentifier(affliction) ?? 0;

    private static void Say(Character c, string[] lines) => Pastime.Say(c, Talk.Pick(random, lines));

    // ---- saved ----

    /// <summary>A medic finished with a patient: counts as treated if it was him, and in danger.</summary>
    internal static void Tended(Character patient) { if (danger && Life.Key(patient) == who) treated = true; }

    private static bool Rescue(Character man)
    {
        var level = Strength(man, Overdose);
        if (level >= 50 && !danger)
        {
            danger = true;
            treated = false;
            left = 0;
            log($"зависимый: у {man.Name} передозировка ({level:0})", Color.OrangeRed);
            if (Life.Bots().FirstOrDefault(b => b != man && Life.Able(b) && Life.SameRoom(b, man)) is { } near)
                Pastime.Say(near, Pastime.Line(Found, Ranks.Surname(man)), 1);
        }
        // By itself it falls about 0.5 a second; faster than that — naloxone (this runs every 5 s).
        if (danger && overdose - level > 5) treated = true;
        overdose = level;
        if (!danger || level > 15 || man.IsIncapacitated) return false;
        danger = false;
        if (!treated) { log($"зависимый: {man.Name} отлежался сам", Color.Orange); return false; }
        who = "";
        stage = 0;
        afraid.Add(Life.Key(man));
        man.CharacterHealth.ReduceAfflictionOnAllLimbs(Addiction, 1000);
        man.CharacterHealth.ReduceAfflictionOnAllLimbs(Withdrawal, 1000);
        Say(man, Saved);
        log($"зависимый: {man.Name} спасён — больше не употребляет и боится опиатов", Color.LightGreen);
        return true;
    }

    // ---- the fear ----

    /// <summary>Afraid of opiates and awake to say so.</summary>
    internal static bool Refuses(Character? c) => c is { IsDead: false, IsIncapacitated: false } && afraid.Count > 0 && afraid.Contains(Life.Key(c)) && !Sleep.IsAsleep(c);

    internal static void Patch()
    {
        NtcsBotAi.Core.OpiateFear.KeptAsleep = id => Entity.FindEntityByID((ushort)id) is Character c && (Sobering.IsHeld(c) || Sleep.IsAsleep(c)
            || Prisoners.Is(c) || Sobering.BeingArrested(c)
            || Character.CharacterList.Any(m => m.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is HarvestObjective h && h.Donor == c)));
        NtcsBotAi.Core.OpiateFear.Refuses = id => Entity.FindEntityByID((ushort)id) is Character c && Refuses(c);
        try
        {
            harmony ??= new Harmony("ntcs.logistics.addict");
            var apply = AccessTools.Method(typeof(Item), nameof(Item.ApplyTreatment));
            var suit = AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.GetSuitableTreatments));
            if (apply is not null) harmony.Patch(apply, prefix: new HarmonyMethod(typeof(Addict), nameof(Injected)));
            if (suit is not null) harmony.Patch(suit, postfix: new HarmonyMethod(typeof(Addict), nameof(AfterSuitable)));
            Status = apply is null || suit is null ? "часть методов игры не найдена" : "страх опиатов подключён";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        NtcsBotAi.Core.OpiateFear.Refuses = _ => false;
        NtcsBotAi.Core.OpiateFear.KeptAsleep = _ => false;
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
    }

    /// <summary>Someone gives him an opiate all the same.</summary>
    private static void Injected(Item __instance, Character user, Character character)
    {
        try
        {
            if (!Logistics.RunsAi || !Opiates.Contains(__instance.Prefab.Identifier.Value) || !Refuses(character) || !character.IsBot) return;
            Moods.AddStress(character, 20);
            Pastime.Say(character, Pastime.Line(Scream, user is null || user == character ? "доктор" : Ranks.Surname(user)));
        }
        catch { /* the treatment itself goes on */ }
    }

    /// <summary>The game's own medics (without Neurotrauma): opiates are not suitable for him.</summary>
    private static void AfterSuitable(CharacterHealth __instance, Dictionary<Identifier, float> treatmentSuitability)
    {
        try
        {
            if (afraid.Count == 0 || !Logistics.RunsAi || !Refuses(__instance.Character)) return;
            foreach (var id in Opiates) treatmentSuitability.Remove(id.ToIdentifier());
        }
        catch { /* the game's own list stands */ }
    }

    // ---- save, console ----

    internal static void Save(XElement root)
    {
        var e = new XElement("addict", new XAttribute("who", who), new XAttribute("stage", stage));
        foreach (var n in rolled) e.Add(new XElement("rolled", n));
        foreach (var n in afraid) e.Add(new XElement("afraid", n));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        Forget();
        if (root?.Element("addict") is not { } e) return;
        who = e.Attribute("who")?.Value ?? "";
        stage = int.TryParse(e.Attribute("stage")?.Value, out var s) ? Math.Clamp(s, 0, LastStage) : 0;
        foreach (var x in e.Elements("rolled")) rolled.Add(x.Value);
        foreach (var x in e.Elements("afraid")) afraid.Add(x.Value);
    }

    /// <summary>«ntcslog addict» — who and how far; «ntcslog addict имя [стадия]» — makes him one (to try it out).</summary>
    internal static string FromConsole(string[] args)
    {
        if (args.Length == 0)
            return (who.Length == 0 ? "зависимых на борту нет" : $"зависимый: {who}, прошёл доз {stage} из {LastStage}, сейчас {(danger ? "передозировка" : due ? "ждёт следующей" : "доза в этом рейсе уже была")}")
                + (afraid.Count > 0 ? $"; боятся опиатов: {string.Join(", ", afraid)}" : "");
        var number = args.Length > 1 && int.TryParse(args[^1], out var n) ? n : 0;
        var name = string.Join(" ", number > 0 ? args[..^1] : args);
        if (Life.Bots().FirstOrDefault(b => b.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is not { } bot) return $"нет такого бота: {name}";
        Start(bot);
        stage = Math.Clamp(number - 1, 0, LastStage - 1);
        due = true;
        rolled.Add(Life.Key(bot));
        afraid.Remove(Life.Key(bot));
        var (id, count) = Need(stage + 1);
        return $"{bot.Name}: следующая доза — {Census.DisplayName(id)} ×{count}";
    }

    // ---- lines ----

    private static readonly string[] Opium =
    [
        "Чуть-чуть. Для нервов. Никто не заметит.", "Это не считается. Это же мак, трава.", "Последний раз. Честное слово.", "Тихо... вот так... отпускает.",
        "Я могу бросить. Просто не сегодня.",
    ];
    private static readonly string[] Needle =
    [
        "Руки дрожат... попал. Попал.", "Мало. Раньше хватало, а теперь мало.", "Ещё одну — и на вахту. Одну.", "Никому не говорите. Пожалуйста. Никому.",
        "Я уже не чувствую, где кончаюсь я и начинается лодка.",
    ];
    private static readonly string[] High =
    [
        "Как тихо... Почему раньше не было так тихо?", "Переборки мягкие. Вы замечали?", "Да нормально я. Просто глаза устали.", "Всё хорошо. Всё очень, очень хорошо.",
    ];
    private static readonly string[] Craving =
    [
        "Меня трясёт. Простыл, наверное.", "Долго ещё до стоянки? Долго?!", "Кости ломит... Нет, врача не надо!", "Не смотри на меня так. Я в порядке.",
        "Кто-нибудь видел мою сумку? Где моя сумка?!",
    ];
    private static readonly string[] Seen =
    [
        "{0}... Ты что делаешь?", "{0}, это что у тебя? Нет. Нет, только не это.", "{0}, брось. Слышишь? Брось сейчас же!", "Я этого не видел, {0}. Но врачу скажу.",
    ];
    private static readonly string[] SeenByMedic =
    [
        "{0}, дай сюда. Ты знаешь, чем это кончается? Я знаю.", "{0}, в медотсек. Не наказывать — лечить.", "Сколько ты уже на этом, {0}? Говори правду.",
    ];
    private static readonly string[] Found = ["{0}! {0} не дышит! Налоксон, быстро!", "Врача! {0} передознулся!", "{0}, не закрывай глаза! Слышишь меня?!"];
    private static readonly string[] Saved =
    [
        "Я был там... Там ничего нет. Больше никогда. Клянусь.", "Спасибо, что вытащили. Уберите от меня всё это. Навсегда.",
        "Я слышал, как вы меня звали. Всё. Хватит. Я завязал.", "Второй раз родился. Иголку при мне больше не доставайте.",
    ];
    private static readonly string[] Scream =
    [
        "Нет! {0}, только не морфин! Убери! Убери!", "Не надо! Лучше пусть болит! {0}, прошу!", "Что ты колешь?! {0}, что это?! Нет!",
        "Режьте так! Без этого! Я не вернусь туда!",
    ];
}
