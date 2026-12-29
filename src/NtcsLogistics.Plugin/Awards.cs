using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsBotAi;

namespace NtcsLogistics;

/// <summary>
/// The orders and medals of the РККФ, earned over the whole campaign by bots and players alike.
/// <list type="bullet">
/// <item>Orders go by trade, four to each; all four — the Gold Star of a Hero. Medals: for the great beasts, for soldiers and pirates (all who are
/// aboard get them), and personal ones.</item>
/// <item>What is counted comes from <see cref="Esteem.Deed"/> (before its caps on respect), from the kills, from the medics' work and from the crossings.</item>
/// <item>A medic's cure is a surgical operation or a man brought back from a stopped heart or breath — a bandage is not. Without Neurotrauma there are
/// neither: there a man put back on his feet counts.</item>
/// <item>Each award gives experience, each order also something for good (the game's own permanent stats, kept with the character) and brings the next rank a stop closer.</item>
/// <item>The awards are things with a picture (Rkkf/awards.xml), kept in one «наградная планка» in the pocket. What counts is the record in the save: a lost
/// plank is given anew at the next round.</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Awards
{
    private sealed class Rec
    {
        internal readonly Dictionary<string, int> N = new();
        internal readonly HashSet<string> Got = new();
        /// <summary>Medals won with the crew, to be handed out at the next look.</summary>
        internal readonly HashSet<string> Won = new();
        internal bool Dirty = true;
        internal double NextPlank;
        internal int this[string k] => N.GetValueOrDefault(k);
    }

    /// <summary>One way to an award: so many of what is counted.</summary>
    private readonly record struct Need(string Count, int Many);

    private sealed record Def(string Id, string Name, string? Job, Need[] Any, int Xp, string For, string Gives, params (StatTypes Stat, float Value)[] Perks);

    private static Need[] By(string count, int many) => [new(count, many)];
    private static readonly Need[] WithCrew = [];

    private const string Medic = "medicaldoctor", Cap = "captain", Guard = "securityofficer", Mech = "mechanic", Eng = "engineer", Nav = "assistant";
    private const StatTypes Health = StatTypes.MaximumHealthMultiplier, Speed = StatTypes.MovementSpeed;

    private static readonly Def[] All =
    [
        new("m_brotherhood", "Орден Человечности и Братства", Medic, [new("ops", 30), new("resus", 30)], 1000, "30 операций или 30 спасённых от остановки сердца", "бот лечит на 10% быстрее, ходит на 5% быстрее", (Speed, 0.05f)),
        new("m_hope", "Крест Надежды Европы", Medic, By("cures", 100), 1500, "100 излеченных", "бот лечит ещё на 10% быстрее, здоровье +10%", (Health, 0.1f)),
        new("m_light", "Орден Единственного Света", Medic, By("aorta", 1), 1500, "вылеченный разрыв аорты", "медицина +10", (StatTypes.MedicalSkillBonus, 10)),
        new("m_revolution", "Орден Врача Революции", Medic, By("cures", 200), 2500, "200 излеченных", "бот лечит ещё на 15% быстрее, здоровье +10%, ходит на 5% быстрее", (Health, 0.1f), (Speed, 0.05f)),

        new("c_crew", "Орден Сбережённого Экипажа", Cap, By("streak", 5), 1000, "5 переходов подряд без погибших", "после каждого перехода экипаж спокойнее", (Health, 0.05f)),
        new("c_ark", "Орден Стального Ковчега", Cap, By("streak", 15), 2000, "15 переходов подряд без погибших", "здоровье +15%", (Health, 0.15f)),
        new("c_duty", "Орден Выполненного Долга", Cap, By("missions", 30), 1500, "30 выполненных заданий", "управление +10, ходит на 5% быстрее", (StatTypes.HelmSkillBonus, 10), (Speed, 0.05f)),
        new("c_wheel", "Орден Подлёдного Командарма", Cap, By("cross", 50), 2500, "50 переходов", "оружие +10, ходит на 10% быстрее", (StatTypes.WeaponsSkillBonus, 10), (Speed, 0.1f)),

        new("s_shield", "Орден Щита Экипажа", Guard, By("monsters", 30), 1000, "30 убитых тварей", "оружие +10", (StatTypes.WeaponsSkillBonus, 10)),
        new("s_red", "Орден Красной Глубины", Guard, By("monsters", 100), 2000, "100 убитых тварей", "орудие перезаряжается на 15% быстрее, разброс меньше", (StatTypes.TurretAttackSpeed, 0.15f), (StatTypes.RangedSpreadReduction, 0.15f)),
        new("s_watch", "Орден Ночного Дозора", Guard, By("pirates", 25), 1500, "25 вооружённых врагов", "стреляет на 15% чаще", (StatTypes.RangedAttackSpeed, 0.15f)),
        new("s_wall", "Орден Живой Стены", Guard, By("streak", 10), 2000, "10 переходов подряд без погибших", "здоровье +20%", (Health, 0.2f)),

        new("k_hull", "Орден Целого Корпуса", Mech, By("leak", 30), 1000, "30 заваренных пробоин", "варит корпус на 25% быстрее", (StatTypes.RepairToolStructureRepairMultiplier, 0.25f)),
        new("k_hands", "Орден Золотых Рук", Mech, By("repair", 150), 2000, "150 починок", "чинит механику на 25% быстрее", (StatTypes.MechanicalRepairSpeed, 0.25f)),
        new("k_ore", "Орден Рудной Жилы", Mech, By("mining", 40), 1500, "40 добытых минералов", "плавает на 15% быстрее", (StatTypes.SwimmingSpeed, 0.15f)),
        new("k_dry", "Орден Сухих Трюмов", Mech, By("stopwork_good", 10), 1500, "10 приходов на стоянку без единой поломки", "механика +10, здоровье +10%", (StatTypes.MechanicalSkillBonus, 10), (Health, 0.1f)),

        new("e_atom", "Орден Мирного Атома", Eng, By("refuel", 40), 1000, "40 перезарядок реактора", "электрика +10", (StatTypes.ElectricalSkillBonus, 10)),
        new("e_lamp", "Орден Негаснущего Света", Eng, By("stopwork_good", 10), 1500, "10 приходов на стоянку с целой электрикой", "чинит электрику на 25% быстрее", (StatTypes.ElectricalRepairSpeed, 0.25f)),
        new("e_spark", "Орден Золотой Искры", Eng, By("repair", 150), 2000, "150 починок", "чинит всё на 15% быстрее", (StatTypes.RepairSpeed, 0.15f)),
        new("e_fire", "Орден Укротителя Огня", Eng, By("fire", 10), 1500, "10 потушенных пожаров", "здоровье +15%", (Health, 0.15f)),

        new("n_anchor", "Орден Тихой Швартовки", Nav, By("dock", 10), 1000, "10 чистых швартовок", "управление +10", (StatTypes.HelmSkillBonus, 10)),
        new("n_star", "Орден Полярной Звезды", Nav, By("stopwork_good", 10), 1500, "10 переходов без удара о скалы и пробоин", "ходит на 10% быстрее", (Speed, 0.1f)),
        new("n_globe", "Орден Дальнего Плавания", Nav, By("cross", 30), 1500, "30 переходов", "здоровье +10%", (Health, 0.1f)),
        new("n_course", "Орден Верного Курса", Nav, By("dock", 50), 2500, "50 чистых швартовок", "управление +15, здоровье +10%", (StatTypes.HelmSkillBonus, 15), (Health, 0.1f)),

        new(HeroId, "Золотая Звезда Героя РККФ", null, WithCrew, 5000, "все четыре ордена своей профессии", "здоровье +20%, ходит на 10% быстрее", (Health, 0.2f), (Speed, 0.1f)),

        new("x_moloch", "Медаль «За победу над Молохом»", null, WithCrew, 600, "убит Молох", ""),
        new("x_endworm", "Медаль «Гибель Червя Рока»", null, WithCrew, 1200, "убит Червь Рока", ""),
        new("x_doomworm", "Медаль «Гибельный червь повержен»", null, WithCrew, 1500, "убит Гибельный червь", ""),
        new("x_charybdis", "Медаль «Глотка Харибды»", null, WithCrew, 1200, "убита Харибда", ""),
        new("x_latcher", "Медаль «Сорванный Блокиратор»", null, WithCrew, 1200, "убит Блокиратор", ""),
        new("x_thalamus", "Медаль «За выжженный Таламус»", null, WithCrew, 1000, "уничтожен Таламус", ""),
        new("x_coalition", "Медаль «За разгром солдат Коалиции»", null, WithCrew, 800, "экипаж одолел 10 солдат Коалиции", ""),
        new("x_pirate", "Медаль «Гроза пиратов»", null, WithCrew, 800, "экипаж одолел 15 пиратов", ""),
        new("x_husk", "Медаль «За борьбу с хасками»", null, WithCrew, 600, "экипаж убил 20 хасков", ""),
        new("x_hunt1", "Медаль «Сотня тварей»", null, WithCrew, 600, "экипаж убил 100 тварей", ""),
        new("x_hunt5", "Медаль «Пятьсот тварей»", null, WithCrew, 1500, "экипаж убил 500 тварей", ""),
        new("x_abyss", "Медаль «Вернувшимся из Бездны»", null, WithCrew, 600, "побывал в Бездне и дошёл до порта", ""),
        new("x_baptism", "Медаль «Боевое крещение»", null, By("cross", 1), 200, "первый переход", ""),

        new("p_rescue", "Медаль «За спасение из моря»", null, By("rescue", 3), 800, "трижды вытащил товарища", "плавает на 10% быстрее", (StatTypes.SwimmingSpeed, 0.1f)),
        new("p_phoenix", "Медаль «Трижды живой»", null, By("revived", 3), 600, "трижды вернулся после остановки сердца или дыхания", "здоровье +5%", (Health, 0.05f)),
        new("p_veteran", "Медаль «Ветеран Европы»", null, By("cross", 25), 1000, "25 переходов", "здоровье +5%", (Health, 0.05f)),
        new("p_music", "Медаль «Душа экипажа»", null, By("music", 10), 400, "10 раз играл для экипажа", ""),
        new("p_flora", "Медаль «Садовник наоборот»", null, By("flora", 5), 500, "5 раз выжег балластную флору", "жжёт флору в полтора раза быстрее", (StatTypes.BallastFloraDamageMultiplier, 0.5f)),
        new(Bottle, "Чугунная медаль «За пьянство»", null, By("drunk", 3), 0, "трижды напился на вахте", "ничего, кроме стыда"),
    ];

    private const string HeroId = "hero", Bottle = "p_bottle", Prefix = "ntcs_aw_";
    private static readonly Identifier Plank = "ntcs_plank".ToIdentifier();

    /// <summary>The beasts by a part of the species' name (mods' kinds too: Moloch_m, Endworm_boss), and the medal.</summary>
    private static readonly (string Species, string Medal)[] Beasts =
        [("doomworm", "x_doomworm"), ("endworm", "x_endworm"), ("charybdis", "x_charybdis"), ("latcher", "x_latcher"), ("moloch", "x_moloch")];

    /// <summary>What the whole crew does together, and the medal.</summary>
    private static readonly (string Count, int Many, string Medal)[] Together =
        [("coalition", 10, "x_coalition"), ("pirate", 15, "x_pirate"), ("husk", 20, "x_husk"), ("beast", 100, "x_hunt1"), ("beast", 500, "x_hunt5")];

    private static readonly Dictionary<string, Rec> records = new();
    private static readonly Dictionary<string, int> crew = new();
    private static readonly Random random = new();
    private static Action<string, Color?> log = (_, _) => { };

    private static Rec Of(Character c) => records.TryGetValue(Life.Key(c), out var r) ? r : records[Life.Key(c)] = new();

    private static bool Neuro => AfflictionPrefab.Prefabs.ContainsKey("cardiacarrest".ToIdentifier());

    // ---------------------------------------------------------------- counting

    private static void Count(Character c, string what, int by = 1)
    {
        if (!Logistics.RunsAi || !c.IsHuman || !c.IsOurCrew()) return;
        var r = Of(c);
        r.N[what] = r[what] + by;
    }

    private static readonly HashSet<string> Counted =
        ["monsters", "pirates", "leak", "repair", "mining", "refuel", "fire", "dock", "stopwork_good", "rescue", "music", "flora", "drunk"];

    /// <summary>Every deed, before the round's cap on respect: the tenth breach welded counts as the first did.</summary>
    internal static void OnDeed(Character c, string kind)
    {
        if (Counted.Contains(kind)) Count(c, kind);
        else if (kind == "heal" && !Neuro) { Count(c, "resus"); Count(c, "cures"); }
    }

    private static void TogetherOne(string what)
    {
        var n = crew[what] = crew.GetValueOrDefault(what) + 1;
        foreach (var (count, many, medal) in Together)
            if (count == what && n == many) ToAll(medal);
    }

    private static void ToAll(string medal)
    {
        foreach (var c in Life.Crew().ToList()) Of(c).Won.Add(medal);
    }

    /// <summary>A monster or an armed enemy is dead; <paramref name="ours"/> — by our hand.</summary>
    internal static void OnKill(Character dead, bool ours)
    {
        if (!Logistics.RunsAi) return;
        if (dead.IsHuman)
        {
            if (ours) TogetherOne((Rkkf.VisitOf(dead)?.Faction ?? dead.Faction.Value) == "coalition" ? "coalition" : "pirate");
            return;
        }
        var species = dead.SpeciesName.Value.ToLowerInvariant();
        if (species.Contains("baby") || species.Contains("parasite")) return;
        // A great beast dies of its wounds with nobody named for it as often as not: bled out, or finished by a shell of a gun without a gunner.
        if (ours || dead.LastAttackers.Any(a => a.Character is { } k && k.IsOurCrew()))
            foreach (var (part, medal) in Beasts)
                if (species.Contains(part)) { ToAll(medal); break; }
        if (!ours) return;
        TogetherOne("beast");
        if (species.Contains("husk")) TogetherOne("husk");
    }

    /// <summary>A bot medic finished an operation (not merely closed what was open).</summary>
    internal static void Operated(Character medic, string procedure)
    {
        if (procedure == "close_incision") return;
        Count(medic, "ops");
        Count(medic, "cures");
        if (procedure == "repair_aorta") Count(medic, "aorta");
    }

    // ---- hearts stopped and started

    private sealed class Arrest
    {
        internal readonly HashSet<Character> Hands = new();
        internal double Stable = -1;
    }

    private static readonly Dictionary<Character, Arrest> arrests = new();

    private static bool Stopped(Character c) => Blood.Strength(c, "cardiacarrest") > 0.1f || Blood.Strength(c, "respiratoryarrest") > 0.1f;

    /// <summary>Something was given to a patient (a bot's medicine, a player's): if his heart stands, it is he who fights for him.</summary>
    internal static void Treated(Character medic, Character patient)
    {
        if (medic != patient && arrests.TryGetValue(patient, out var a) && a.Stable < 0) a.Hands.Add(medic);
    }

    private static void Hearts(List<Character> men)
    {
        foreach (var gone in arrests.Keys.Where(c => c.Removed || c.IsDead).ToList()) arrests.Remove(gone);
        foreach (var c in men)
        {
            if (Stopped(c))
            {
                if (!arrests.TryGetValue(c, out var a)) arrests[c] = a = new();
                a.Stable = -1;
                // Whoever pumps his chest; a medic bent over him with a machine (it is not used up, so nothing else tells of it).
                foreach (var m in men.Where(m => m != c && m.SelectedCharacter == c && (m.AnimController.Anim == AnimController.Animation.CPR || !m.IsBot && DutyReader.IsMedicByJob(m))))
                    a.Hands.Add(m);
            }
            else if (arrests.TryGetValue(c, out var was))
            {
                if (was.Stable < 0) was.Stable = Timing.TotalTime;
                else if (Timing.TotalTime - was.Stable >= 30)
                {
                    arrests.Remove(c);
                    Count(c, "revived");
                    foreach (var m in was.Hands.Where(m => !m.Removed)) { Count(m, "resus"); Count(m, "cures"); }
                }
            }
        }
    }

    // ---- a player at the table

    private static readonly Dictionary<Character, (Character? Surgeon, bool Deep, bool Aorta)> tables = new();

    private static void Tables(List<Character> men)
    {
        foreach (var gone in tables.Keys.Where(c => c.Removed || c.IsDead).ToList()) tables.Remove(gone);
        foreach (var c in men)
        {
            if (PlayerSurgery.On(c))
            {
                var t = tables.GetValueOrDefault(c);
                var surgeon = t.Surgeon ?? men.FirstOrDefault(m => m.IsPlayer && m.SelectedCharacter == c)
                    ?? (c.IsPlayer && DutyReader.IsMedicByJob(c) ? c : null);
                tables[c] = (surgeon, t.Deep || Blood.Strength(c, "retractedskin") > 0.1f || Blood.Strength(c, "bonecut") > 0.1f,
                    t.Aorta || Blood.Strength(c, "aorticrupture") > 0.1f);
            }
            else if (tables.Remove(c, out var t) && !PlayerSurgery.Open(c) && t is { Surgeon: { Removed: false } s, Deep: true })
            {
                Count(s, "ops");
                Count(s, "cures");
                if (t.Aorta && Blood.Strength(c, "aorticrupture") <= 0.1f) Count(s, "aorta");
            }
        }
    }

    // ---------------------------------------------------------------- the crossing

    private static float atSea, inAbyss;
    private static bool lost;
    private static readonly HashSet<Submarine> nests = new();

    private static void Crossed()
    {
        atSea = 0;
        var men = Life.Crew().ToList();
        foreach (var c in men)
        {
            Count(c, "cross");
            var r = Of(c);
            r.N["streak"] = lost ? 0 : r["streak"] + 1;
            r.Dirty = true;
        }
        if (inAbyss >= 30) ToAll("x_abyss");
        inAbyss = 0;
        lost = false;
        log($"награды: переход засчитан ({men.Count} чел.)", null);
        if (men.Any(c => c.HasJob(Cap) && Of(c).Got.Contains("c_crew"))) foreach (var b in men.Where(c => c.IsBot)) Moods.AddStress(b, -10);
        // To each player, how far he is from the next order.
        foreach (var p in men.Where(c => !c.IsBot))
            if (Nearest(p) is { } next) Ustav.Notice(p, $"До награды «{next.Def.Name}»: {next.Have} из {next.Many}.", Prefix + next.Def.Id);
    }

    private static (Def Def, int Have, int Many)? Nearest(Character c)
    {
        var r = Of(c);
        return All.Where(d => d.Job is not null && c.HasJob(d.Job) && !r.Got.Contains(d.Id))
            .Select(d => { var n = Best(d, r); return ((Def, int, int)?)(d, r[n.Count], n.Many); })
            .OrderByDescending(x => (double)x!.Value.Item2 / x.Value.Item3).FirstOrDefault();
    }

    private static Need Best(Def d, Rec r) => d.Any.OrderByDescending(n => (double)r[n.Count] / n.Many).First();

    /// <summary>At the end of a round: the tasks done; a voyage that ended where there is no outpost to dock at.</summary>
    internal static void OnRoundEnded(int missionsDone)
    {
        if (GameMain.GameSession?.Campaign is null || Level.Loaded?.Type == LevelData.LevelType.Outpost) return;
        if (missionsDone > 0) foreach (var c in Life.Crew().ToList()) Count(c, "missions", missionsDone);
        if (atSea > 120 && Submarine.MainSub is { AtEndExit: true }) Crossed();
    }

    // ---------------------------------------------------------------- the loop

    private static float fast, slow;
    private static readonly Queue<(string Text, string Icon)> news = new();
    private static double nextNews;

    internal static void Reset()
    {
        arrests.Clear();
        tables.Clear();
        nests.Clear();
        news.Clear();
        atSea = inAbyss = 0;
        lost = false;
        fast = 0;
        slow = 25;   // the crew is not all there at once
        nextNews = 0;
        foreach (var r in records.Values) { r.Dirty = true; r.NextPlank = 0; }
    }

    internal static void Update(float deltaTime, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        fast -= deltaTime;
        if (fast > 0) return;
        const float step = 0.5f;
        fast = step;
        var men = Life.Crew().ToList();
        if (Neuro) { Hearts(men); Tables(men); }
        if (Outpost.Docked()) { if (atSea > 120) Crossed(); atSea = 0; }
        else if (Level.Loaded is { } level && level.Type != LevelData.LevelType.Outpost)
        {
            atSea += step;
            if (sub.WorldPosition.Y < level.AbyssStart) inAbyss += step;
        }
        if (news.Count > 0 && (Timing.TotalTime >= nextNews || nextNews - Timing.TotalTime > 10))
        {
            nextNews = Timing.TotalTime + 7;
            var (text, icon) = news.Dequeue();
            Ustav.Banner(text, icon);
        }
        slow -= step;
        if (slow > 0) return;
        slow = 5;
        if (!lost && Character.CharacterList.Any(c => c.IsHuman && c.IsDead && !c.Removed && c.IsOurCrew())) lost = true;
        foreach (var s in Submarine.Loaded)
        {
            if (s.WreckAI is not { } brain) continue;
            if (brain.IsAlive) nests.Add(s);
            else if (nests.Remove(s) && Vector2.Distance(s.WorldPosition, sub.WorldPosition) < 30000) ToAll("x_thalamus");
        }
        HandOut(men);
    }

    private static bool Earned(Def d, Character c, Rec r)
    {
        if (d.Id == HeroId) return All.Any(o => o.Job is not null && c.HasJob(o.Job)) && All.Where(o => o.Job is not null && c.HasJob(o.Job)).All(o => r.Got.Contains(o.Id));
        if (d.Any.Length == 0) return r.Won.Contains(d.Id);
        return (d.Job is null || c.HasJob(d.Job)) && d.Any.Any(n => r[n.Count] >= n.Many);
    }

    private static void HandOut(List<Character> men)
    {
        var given = new Dictionary<Def, List<Character>>();
        foreach (var c in men)
        {
            if (c.Info is null) continue;
            var r = Of(c);
            foreach (var d in All)
            {
                if (r.Got.Contains(d.Id) || !Earned(d, c, r)) continue;
                Give(c, r, d);
                if (!given.TryGetValue(d, out var list)) given[d] = list = new();
                list.Add(c);
            }
            if (r.Dirty && r.Got.Count > 0) Pin(c, r);
        }
        foreach (var (d, who) in given)
        {
            var names = who.Count > 3 ? $"весь экипаж ({who.Count})" : string.Join(", ", who.Select(Ranks.Bare));
            news.Enqueue(($"{d.Name}: {names}. За что: {d.For}.", Prefix + d.Id));
            log($"награда: {d.Name} — {string.Join(", ", who.Select(Ranks.Bare))} ({d.For}{(d.Gives.Length > 0 ? "; даёт: " + d.Gives : "")}; +{d.Xp} опыта)", Color.Gold);
        }
    }

    private static void Give(Character c, Rec r, Def d)
    {
        r.Got.Add(d.Id);
        r.Won.Remove(d.Id);
        r.Dirty = true;
        if (d.Xp > 0) c.Info!.GiveExperience(d.Xp);
        if (d.Id == Bottle)
        {
            if (c.IsBot) Pastime.Say(c, Talk.Pick(random, Ashamed), 3);
            return;
        }
        if (c.IsBot) Moods.AddStress(c, d.Job is null ? -10 : -30);
        if (d.Job is null && d.Id != HeroId) return;
        // An order: the crew thinks more of him, and the next rank is a stop closer.
        Ranks.Thanked(c);
        foreach (var b in Life.Bots().Where(b => b != c)) Esteem.Adjust(b.Name, c.Name, d.Id == HeroId ? 10 : 4);
        if (c.IsBot) Pastime.Say(c, Talk.Pick(random, Thanks), 3);
        else Ustav.Notice(c, $"Вы награждены: {d.Name}. Теперь: {d.Gives}.", Prefix + d.Id);
    }

    private static readonly string[] Thanks =
        ["Служу трудовому народу Европы!", "Это заслуга всего экипажа, товарищи.", "Буду носить с честью!", "Дома не поверят… Спасибо, товарищи!"];
    private static readonly string[] Ashamed =
        ["Чугунная? Мне? Да я всего-то три раза…", "Тяжёлая, зараза. Всё, завязываю.", "Ну вот, дожил. Стыдно, товарищи."];

    // ---------------------------------------------------------------- what it gives, and the thing itself

    /// <summary>The lasting gifts of his orders (set, not added: any number of times comes to the same) and the plank with every award on it.</summary>
    private static void Pin(Character c, Rec r)
    {
        if (Timing.TotalTime < r.NextPlank && r.NextPlank - Timing.TotalTime < 60) return;
        foreach (var d in All.Where(d => r.Got.Contains(d.Id)))
            foreach (var (stat, value) in d.Perks) c.Info!.ChangeSavedStatValue(stat, value, (Prefix + d.Id).ToIdentifier(), removeOnDeath: false, setValue: true);
        if (c.Inventory is null || !ItemPrefab.Prefabs.TryGet(Plank, out var plankPrefab)) { r.Dirty = false; return; }
        var plank = c.Inventory.FindItem(i => i.Prefab.Identifier == Plank, recursive: true);
        if (plank is null)
        {
            // No pocket free: another look in half a minute.
            r.NextPlank = Timing.TotalTime + 30;
            if (c.Inventory.CanProbablyBePut(plankPrefab)) Entity.Spawner?.AddItemToSpawnQueue(plankPrefab, c.Inventory, onSpawned: i => { Census.MarkOwned(i); r.NextPlank = 0; });
            return;
        }
        r.Dirty = false;
        if (plank.OwnInventory is not { } on) return;
        foreach (var id in r.Got)
        {
            var award = (Prefix + id).ToIdentifier();
            if (on.AllItems.Any(i => i.Prefab.Identifier == award) || !ItemPrefab.Prefabs.TryGet(award, out var prefab)) continue;
            Entity.Spawner?.AddItemToSpawnQueue(prefab, on, onSpawned: i => Census.MarkOwned(i));
        }
    }

    /// <summary>How fast a bot medic's hands are: 1 — as anybody's, less — quicker.</summary>
    internal static float Pace(Character medic)
    {
        if (!records.TryGetValue(Life.Key(medic), out var r)) return 1;
        return 1 - (r.Got.Contains("m_brotherhood") ? 0.1f : 0) - (r.Got.Contains("m_hope") ? 0.1f : 0) - (r.Got.Contains("m_revolution") ? 0.15f : 0);
    }

    // ---------------------------------------------------------------- console, save

    internal static IEnumerable<string> FromConsole(string[] args)
    {
        if (args.Length >= 3 && args[0] == "give")
        {
            var name = string.Join(" ", args[1..^1]);
            var who = Life.Crew().FirstOrDefault(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            var what = All.FirstOrDefault(d => d.Id == args[^1]);
            if (who?.Info is null || what is null)
            {
                yield return who is null ? $"нет такого в экипаже: «{name}»" : "нет такой награды; есть: " + string.Join(", ", All.Select(d => d.Id));
                yield break;
            }
            Give(who, Of(who), what);
            news.Enqueue(($"{what.Name}: {Ranks.Bare(who)}. За что: {what.For}.", Prefix + what.Id));
            yield return $"{what.Name} — {Ranks.Bare(who)}";
            yield break;
        }
        var part = string.Join(" ", args);
        foreach (var c in Life.Crew().Where(c => part.Length == 0 || c.Name.Contains(part, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var r = Of(c);
            yield return $"{c.Name}: " + (r.Got.Count == 0 ? "наград пока нет" : string.Join("; ", All.Where(d => r.Got.Contains(d.Id)).Select(d => d.Name)));
            foreach (var d in All.Where(d => d.Job is not null && c.HasJob(d.Job) && !r.Got.Contains(d.Id)))
                yield return $"  {d.Name}: " + string.Join(" или ", d.Any.Select(n => $"{r[n.Count]} из {n.Many}")) + $" — {d.For}";
        }
        yield return "экипаж вместе: " + string.Join(", ", new[] { ("твари", "beast"), ("хаски", "husk"), ("солдаты Коалиции", "coalition"), ("пираты", "pirate") }
            .Select(x => $"{x.Item1} {crew.GetValueOrDefault(x.Item2)}"));
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("awards");
        foreach (var (k, v) in crew) e.Add(new XElement("crew", new XAttribute("of", k), new XAttribute("n", v)));
        foreach (var (k, r) in records)
            e.Add(new XElement("a", new XAttribute("key", k), new XAttribute("got", string.Join(",", r.Got)), new XAttribute("won", string.Join(",", r.Won)),
                r.N.Where(n => n.Value != 0).Select(n => new XElement("n", new XAttribute("of", n.Key), new XAttribute("n", n.Value)))));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        records.Clear();
        crew.Clear();
        if (root?.Element("awards") is not { } e) return;
        foreach (var x in e.Elements("crew")) crew[(string?)x.Attribute("of") ?? ""] = (int?)x.Attribute("n") ?? 0;
        foreach (var x in e.Elements("a"))
        {
            var r = records[(string?)x.Attribute("key") ?? ""] = new Rec();
            foreach (var id in ((string?)x.Attribute("got") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) r.Got.Add(id);
            foreach (var id in ((string?)x.Attribute("won") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) r.Won.Add(id);
            foreach (var n in x.Elements("n")) r.N[(string?)n.Attribute("of") ?? ""] = (int?)n.Attribute("n") ?? 0;
        }
    }
}
