using System.Text.RegularExpressions;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Ranks of the Устав РККФ, before the name — «Мичман Иван Петров» — for bots and (by the settings) players.
/// <list type="bullet">
/// <item>The ladder: Доброволец, Младший краснофлотец, Краснофлотец, Старший краснофлотец (may teach novices), Старшина (shares the
/// work of his section), Мичман, Старший мичман (keep a whole line of service in order), Младший лейтенант, Лейтенант, Старший
/// лейтенант (may take the ship through a crisis), Капитан (answers for the ship), Майор, Контр-адмирал, Вице-адмирал, Адмирал.
/// A rank is trust and experience: no extra ration, no immunity — only the right to teach and to command by the Устав.</item>
/// <item>Medics have their own ladder of as many steps: Младший фельдшер, Фельдшер, Старший, Главный фельдшер, Военфельдшер, Старший
/// военфельдшер, Младший военврач, Военврач 3-го, 2-го, 1-го ранга, Главный военврач, Бригврач, Дивврач, Корврач, Армврач.</item>
/// <item>First seen: the captain — Капитан; a newcomer hired later — Доброволец; the first crew — Краснофлотец, a bot strong in his
/// trade higher (skill 60 — Старший краснофлотец, 75 — Старшина, 90 — Мичман).</item>
/// <item>Service: a Доброволец becomes Младший краснофлотец after three stops, then Краснофлотец after three more.</item>
/// <item>Above that only the crew's meeting promotes: at a stop, one candidate a stop — served long enough in his rank, in good
/// standing with the crew, a bot good enough at his trade. The crew votes by what each thinks of him. Up to Старший лейтенант
/// (the captain — up to Капитан); Майор and higher are the fleet's, not a crew's.</item>
/// <item>Two reprimands of the meeting in one rank — a step down.</item>
/// <item>An officer (Младший лейтенант and higher) is obeyed like a respected man: fear or not, his order is carried out.</item>
/// </list>
/// The name is changed by the game's own renaming (the crew list, the ID card); the mod's records move with it
/// (<see cref="Life.MigrateName"/>). The ranks are kept under the original name.
/// </summary>
[KeepNames]
internal static class Ranks
{
    internal static readonly string[] Full =
    [
        "", "Доброволец", "Младший краснофлотец", "Краснофлотец", "Старший краснофлотец", "Старшина", "Мичман", "Старший мичман",
        "Младший лейтенант", "Лейтенант", "Старший лейтенант", "Капитан", "Майор", "Контр-адмирал", "Вице-адмирал", "Адмирал",
    ];

    private static readonly string[] Short =
    [
        "", "Добр.", "Мл. краснофл.", "Краснофл.", "Ст. краснофл.", "Старшина", "Мичман", "Ст. мичман",
        "Мл. лейт.", "Лейтенант", "Ст. лейт.", "Капитан", "Майор", "Контр-адм.", "Вице-адм.", "Адмирал",
    ];

    /// <summary>«присвоить звание …»</summary>
    internal static readonly string[] Genitive =
    [
        "", "добровольца", "младшего краснофлотца", "краснофлотца", "старшего краснофлотца", "старшины", "мичмана", "старшего мичмана",
        "младшего лейтенанта", "лейтенанта", "старшего лейтенанта", "капитана", "майора", "контр-адмирала", "вице-адмирала", "адмирала",
    ];

    /// <summary>The medical service has a ladder of its own, step for step with the other: from Младший фельдшер, never a Краснофлотец.</summary>
    private static readonly string[] MedFull =
    [
        "", "Младший фельдшер", "Фельдшер", "Старший фельдшер", "Главный фельдшер", "Военфельдшер", "Старший военфельдшер", "Младший военврач",
        "Военврач 3-го ранга", "Военврач 2-го ранга", "Военврач 1-го ранга", "Главный военврач", "Бригврач", "Дивврач", "Корврач", "Армврач",
    ];

    private static readonly string[] MedShort =
    [
        "", "Мл. фельдшер", "Фельдшер", "Ст. фельдшер", "Гл. фельдшер", "Военфельдш.", "Ст. военфельдш.", "Мл. военврач",
        "Военврач 3 р.", "Военврач 2 р.", "Военврач 1 р.", "Гл. военврач", "Бригврач", "Дивврач", "Корврач", "Армврач",
    ];

    private static readonly string[] MedGenitive =
    [
        "", "младшего фельдшера", "фельдшера", "старшего фельдшера", "главного фельдшера", "военфельдшера", "старшего военфельдшера", "младшего военврача",
        "военврача 3-го ранга", "военврача 2-го ранга", "военврача 1-го ранга", "главного военврача", "бригврача", "дивврача", "корврача", "армврача",
    ];

    private static bool Medical(Character c) => c.HasJob("medicaldoctor");

    /// <summary>«Мичман», for a medic «Старший военфельдшер».</summary>
    internal static string Title(Character c, int rank) => rank is > 0 and < 16 ? (Medical(c) ? MedFull : Full)[rank] : "";

    /// <summary>«присвоить звание …» — his own ladder's.</summary>
    internal static string TitleOf(Character c, int rank) => rank is > 0 and < 16 ? (Medical(c) ? MedGenitive : Genitive)[rank] : "";

    internal const int Teacher = 4, Officer = 8, CrewCap = 10, CaptainCap = 11;

    private sealed class Record
    {
        internal int Rank;
        internal int Stops;          // stops served in this rank
        internal int Reprimands;     // in this rank
        internal int Merit;          // thanks of the meeting in this rank
        internal string Bare = "";   // the name without a rank, as last seen (a nickname kept)
        internal string Given = "";  // the name the mod gave last
    }

    private static readonly Dictionary<string, Record> records = new();
    private static readonly Random random = new();
    private static bool docked, reviewDone;
    private static double dockedAt;
    private static Action<string, Color?> log = (_, _) => { };

    // Prefixes to strip, longest first, so «Старший мичман» is not taken for «Мичман».
    private static readonly string[] Prefixes = Full.Concat(Short).Concat(MedFull).Concat(MedShort).Where(p => p.Length > 0).Distinct().OrderByDescending(p => p.Length).ToArray();

    internal static int Of(Character? c) => c is not null && records.TryGetValue(Life.Key(c), out var r) ? r.Rank : 0;

    /// <summary>«товарищ мичман» — how a crewman is addressed (without a rank yet: «товарищ»).</summary>
    internal static string Address(Character c) => Of(c) is var r and > 0 ? "товарищ " + Title(c, r).ToLowerInvariant() : "товарищ";

    /// <summary>The name without the rank: «Иван Петров».</summary>
    internal static string Bare(Character c) => records.TryGetValue(Life.Key(c), out var r) && r.Bare.Length > 0 ? r.Bare : Strip(c.Name);

    internal static string Strip(string name)
    {
        foreach (var p in Prefixes)
            if (name.StartsWith(p + " ", StringComparison.Ordinal)) return name[(p.Length + 1)..];
        return name;
    }

    /// <summary>The surname alone, for talk: «Петров».</summary>
    internal static string Surname(Character c)
    {
        var bare = Bare(c);
        var parts = bare.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[^1] : bare;
    }

    private static int Mode => ModSettings.RankMode;   // 0 off, 1 bots, 2 bots and players

    private static bool Shown(Character c) => Mode == 2 || Mode == 1 && c.IsBot;

    internal static string Compose(int rank, string bare, bool medic)
    {
        var full = medic ? MedFull : Full;
        var brief = medic ? MedShort : Short;
        if (rank <= 0) return bare;
        const int max = Barotrauma.Networking.Client.MaxNameLength;
        string Initial(string n)
        {
            var parts = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? $"{parts[0][0]}. {string.Join(' ', parts.Skip(1))}" : n;
        }
        foreach (var candidate in new[] { $"{full[rank]} {bare}", $"{full[rank]} {Initial(bare)}", $"{brief[rank]} {bare}", $"{brief[rank]} {Initial(bare)}" })
            if (candidate.Length <= max) return candidate;
        return $"{brief[rank]} {Initial(bare)}"[..max];
    }

    internal static void Reset()
    {
        reviewDone = false;
    }

    // ---------------------------------------------------------------- the loop

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        foreach (var c in Life.Crew().ToList()) Ensure(c);
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) Arrive();
        docked = nowDocked;
    }

    private static Record Ensure(Character c)
    {
        var key = Life.Key(c);
        if (!records.TryGetValue(key, out var r))
        {
            r = new Record { Rank = FirstRank(c), Bare = Strip(c.Name) };
            records[key] = r;
            log($"звания: {r.Bare} — {Title(c, r.Rank)}", null);
        }
        Show(c, r);
        return r;
    }

    /// <summary>
    /// Rank and name at once, in the moment a bot is created: his name then goes to the clients with him. In the mission mode the game has
    /// no message for a later renaming (the campaign has): the server called them «Краснофлотец Елена Петрова», the players' games still
    /// showed «Cathy Lee».
    /// </summary>
    internal static void NameNow(Character c) => Ensure(c);

    private static int FirstRank(Character c)
    {
        if (c.HasJob("captain")) return 11;
        if (!c.IsBot) return Medical(c) ? 1 : 3;
        // Hired after the campaign's first crew: a volunteer, proven by service. A veteran of three stops and more (a campaign that
        // began before the ranks) is ranked by his trade.
        if (!Ideology.FreshCrew && GameMain.GameSession?.Campaign is not null && Collective.ServedStops(c) < 3) return 1;
        var skill = c.Info?.Job?.PrimarySkill?.Identifier is { } id ? c.GetSkillLevel(id) : 0;
        // A medic begins at the bottom of his own ladder, Младший фельдшер, higher only by his skill.
        return (skill >= 90 ? 6 : skill >= 75 ? 5 : skill >= 60 ? 4 : 3) - (Medical(c) ? 2 : 0);
    }

    /// <summary>Puts the rank before the name (or takes it off, if ranks are switched off), through the game's renaming.</summary>
    private static void Show(Character c, Record r)
    {
        if (c.Info is not { } info) return;
        var current = info.Name;
        // Renamed by someone else (a player, the game) since we last did it: what he is called now, without a rank, is his name.
        if (current != r.Given) r.Bare = Strip(current);
        // A bot with a foreign (Latin) name gets a Russian or Slavic one in Cyrillic, once; players keep theirs (SlavicNames).
        if (c.IsBot && r.Bare.Length > 0 && !SlavicNames.IsCyrillic(r.Bare))
        {
            var taken = records.Values.Where(x => x != r).Select(x => x.Bare).ToHashSet();
            var was = r.Bare;
            r.Bare = SlavicNames.For(c, Life.Key(c), taken);
            log($"имена: {was} → {r.Bare}", null);
        }
        var desired = Shown(c) ? Compose(r.Rank, r.Bare, Medical(c)) : r.Bare;
        if (desired == current) { r.Given = current; return; }
        Rename(c, info, current, desired);
        r.Given = info.Name;
    }

    private static void Rename(Character c, CharacterInfo info, string from, string to)
    {
        var crew = GameMain.GameSession?.CrewManager;
        if (crew is not null && crew.GetCharacterInfos(includeReserveBench: true).Contains(info)) crew.RenameCharacter(info, to);
        else info.Rename(to);
        Life.QueueRename(from, info.Name);   // carried through the mod's memory in one pass after the round of ranks
#if SERVER
        // The clients are told later, one name at a time (SendNames): at the round's start they do not have the crew yet, and every name
        // sent then was a red line in the players' consoles, «Could not find a character to rename with the ID …».
        if (GameMain.GameSession?.Campaign is MultiPlayerCampaign && !toSend.Contains(info)) toSend.Enqueue(info);
#endif
        log($"звания: «{from}» → «{info.Name}»", null);
    }

#if SERVER
    private static readonly Queue<CharacterInfo> toSend = new();
    private static double nextSend;
#endif

    /// <summary>Tells the clients the new names (the crew list and the name above the head), once everybody has loaded the round.</summary>
    internal static void SendNames()
    {
#if SERVER
        if (toSend.Count == 0) return;
        var now = Timing.TotalTime;
        if (now < nextSend && nextSend - now < 5) return;
        nextSend = now + 0.3;
        if (GameMain.GameSession is not { Campaign: MultiPlayerCampaign mp, CrewManager: { } crew } || GameMain.Server is not { } server) { toSend.Clear(); return; }
        if (GameMain.GameSession.RoundDuration < 20 || server.ConnectedClients.Any(c => !c.InGame)) return;
        var info = toSend.Dequeue();
        if (crew.GetCharacterInfos(includeReserveBench: true).Contains(info)) mp.SendCrewState((info.ID, info.Name), null, createNotification: false);
#endif
    }

    private static void Arrive()
    {
        dockedAt = Timing.TotalTime;
        reviewDone = false;
        foreach (var c in Life.Crew().ToList())
        {
            var r = Ensure(c);
            r.Stops++;
            // Service alone: a volunteer three stops, a junior three more.
            if (r.Rank < 3 && r.Stops >= 3)
            {
                Set(c, r.Rank + 1, $"выслуга: {r.Stops} стоянки");
                if (c.IsBot) c.Speak(string.Format(Talk.Pick(random, TalkLife.ServicePromoted), Title(c, r.Rank)), delay: 4,
                    identifier: $"ntcslogistics.rankup.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
        }
    }

    /// <summary>Sets a rank and shows it. The stops, reprimands and thanks of the old rank are forgotten.</summary>
    internal static void Set(Character c, int rank, string why)
    {
        var r = Ensure(c);
        rank = Math.Clamp(rank, 1, 15);
        if (r.Rank == rank) return;
        var up = rank > r.Rank;
        log($"звания: {r.Bare} — {Title(c, r.Rank)} → {Title(c, rank)} ({why})", up ? Color.LightGreen : Color.Orange);
        r.Rank = rank;
        r.Stops = r.Reprimands = r.Merit = 0;
        Show(c, r);
        if (!c.IsBot) Ustav.Notice(c, up ? $"Вам присвоено звание: {Title(c, rank)}." : $"Вы понижены в звании: {Title(c, rank)}.");
    }

    // ---------------------------------------------------------------- the meeting

    private static int Cap(Character c) => c.HasJob("captain") ? CaptainCap : CrewCap;

    private static int StopsNeeded(Record r) => Math.Max(1, 2 + r.Rank / 2 - r.Merit);

    private static float StandingNeeded(Record r) => 10 + 4 * r.Rank;

    private static bool SkillEnough(Character c, Record r) =>
        !c.IsBot || c.Info?.Job?.PrimarySkill?.Identifier is not { } id || c.GetSkillLevel(id) >= 35 + 5 * r.Rank;

    /// <summary>
    /// For the crew meeting (<see cref="Collective"/>): the one up for the next rank — rank, stops in it, the crew's standing and his
    /// trade's skill all enough — the most respected of those; else nobody.
    /// </summary>
    internal static (Character Subject, int Next)? PromotionCandidate()
    {
        var candidate = Life.Crew()
            .Select(c => (c, r: Ensure(c), s: Esteem.Standing(c.Name) ?? 0))
            .Where(x => x.r.Rank >= 3 && x.r.Rank < Cap(x.c) && x.r.Stops >= StopsNeeded(x.r) && x.s >= StandingNeeded(x.r) && SkillEnough(x.c, x.r)
                && x.c.Name != Esteem.StrikeTarget && !x.c.IsHandcuffed)
            .OrderByDescending(x => x.s + x.r.Merit * 10).FirstOrDefault();
        return candidate.c is null ? null : (candidate.c, candidate.r.Rank + 1);
    }

    /// <summary>The one the crew may vote to bring down a rank: the worst standing (−25 and lower), above the lowest rank, not the captain.</summary>
    internal static Character? DemotionCandidate(Character? not = null) => Life.Crew()
        .Where(c => c != not && !c.HasJob("captain") && Ensure(c).Rank > 1 && (Esteem.Standing(c.Name) ?? 0) <= -25)
        .OrderBy(c => Esteem.Standing(c.Name) ?? 0).FirstOrDefault();

    internal static int StopsIn(Character c) => Ensure(c).Stops;

    /// <summary>The meeting's decision on a promotion.</summary>
    internal static void Decided(Character subject, int next, bool passed, int yes, int no)
    {
        var name = Bare(subject);
        if (passed)
        {
            Set(subject, next, $"собрание: за {yes}, против {no}");
            Ustav.Banner($"Собрание экипажа присвоило {name} звание {TitleOf(subject, next)} (за {yes}, против {no}).");
            foreach (var b in Life.Bots().Where(b => b != subject)) Esteem.Lean(b.Name, subject.Name, 1);
        }
        else
        {
            var r = Ensure(subject);
            r.Stops = Math.Max(0, r.Stops - 1);   // another try at a later stop
            Ustav.Banner($"Собрание экипажа отклонило представление {name} к званию {TitleOf(subject, next)} (за {yes}, против {no}).");
        }
    }

    /// <summary>The meeting's decision on a demotion.</summary>
    internal static void Demoted(Character subject, bool passed, int yes, int no)
    {
        var name = Bare(subject);
        var r = Ensure(subject);
        if (passed)
        {
            Set(subject, r.Rank - 1, $"собрание понизило: за {yes}, против {no}");
            Ustav.Banner($"Собрание экипажа понизило {name} до звания {TitleOf(subject, r.Rank)} (за {yes}, против {no}).");
        }
        else Ustav.Banner($"Собрание экипажа не стало понижать {name} в звании (за {yes}, против {no}).");
    }

    /// <summary>The meeting thanked him: the next review comes a stop sooner.</summary>
    internal static void Thanked(Character c) => Ensure(c).Merit++;

    /// <summary>The meeting reprimanded him: the second reprimand in one rank costs a step (not below Краснофлотец by this).</summary>
    internal static void Reprimanded(Character c)
    {
        var r = Ensure(c);
        r.Merit = 0;
        if (++r.Reprimands < 2 || r.Rank <= 3) return;
        var name = Bare(c);
        Set(c, r.Rank - 1, "второй выговор собрания в этом звании");
        Ustav.Banner($"Второй выговор в звании: {name} понижен до звания {TitleOf(c, r.Rank)}.");
    }

    /// <summary>Console: «ntcslog rank имя N» (N — number of the rank 1–15 or its name).</summary>
    internal static string SetFromConsole(string who, string rank)
    {
        var c = Life.Crew().FirstOrDefault(x => x.Name.Contains(who, StringComparison.OrdinalIgnoreCase));
        if (c is null) return $"нет такого в экипаже: «{who}»";
        var n = int.TryParse(rank, out var i) ? i
            : Array.FindIndex(Medical(c) ? MedFull : Full, f => f.Length > 0 && f.Equals(rank, StringComparison.OrdinalIgnoreCase));
        if (n is < 1 or > 15) return "звание: число 1–15 или название (Краснофлотец, Мичман…)";
        Set(c, n, "приказ из консоли");
        return $"{Bare(c)} — {Title(c, n)}";
    }

    // ---------------------------------------------------------------- speech: a title before a ranked name

    private static Harmony? harmony;
    private static Regex? titled;

    /// <summary>
    /// «Доктор Краснофлотец Tessie Lucas» → «Доктор Tessie Lucas», «Капитан Капитан Allan Case» → «Капитан Allan Case»: where a line puts a
    /// title of its own before a name that already carries a rank, the rank goes. Every line a character speaks passes here.
    /// </summary>
    internal static string Tidy(string message)
    {
        if (string.IsNullOrEmpty(message)) return message;
        titled ??= new Regex(@"\b(Доктор|доктор|Док|док|Капитан|капитан|Товарищ|товарищ|Медик|медик) (" + string.Join("|", Prefixes.Select(Regex.Escape)) + @") ",
            RegexOptions.Compiled);
        return titled.Replace(message, "$1 ");
    }

    private static bool SpeakPrefix(Character __instance, ref string message, Barotrauma.Networking.ChatMessageType? messageType)
    {
        if (CultVisit.Mute(__instance)) return false;
        message = Tidy(message);
        if (messageType is null or Barotrauma.Networking.ChatMessageType.Default && !string.IsNullOrEmpty(message)) message = Nicknames.Apply(__instance, message);
        return true;
    }

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.ranks");
            if (AccessTools.Method(typeof(Character), nameof(Character.Speak)) is { } speak)
                harmony.Patch(speak, prefix: new HarmonyMethod(typeof(Ranks), nameof(SpeakPrefix)));
        }
        catch { /* the lines stay as they are */ }
    }

    /// <summary>Takes the Speak patch off on unload (tester's leak fix: it stayed and kept the plugin from unloading).</summary>
    internal static void Unpatch()
    {
        try
        {
            harmony?.UnpatchSelf();
            harmony = null;
        }
        catch { /* closing */ }
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        yield return "звания:";
        foreach (var c in Life.Crew().OrderByDescending(Of))
        {
            var r = records.GetValueOrDefault(Life.Key(c));
            if (r is null) continue;
            yield return $"  {Title(c, r.Rank)} {r.Bare}: стоянок в звании {r.Stops} (нужно {StopsNeeded(r)}), стоят. {Esteem.Standing(c.Name) ?? 0:0} (нужно {StandingNeeded(r):0})"
                + (r.Merit > 0 ? $", благодарностей {r.Merit}" : "") + (r.Reprimands > 0 ? $", выговоров {r.Reprimands}" : "");
        }
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("ranks");
        foreach (var (k, r) in records)
            e.Add(new XElement("r", new XAttribute("key", k), new XAttribute("rank", r.Rank), new XAttribute("stops", r.Stops),
                new XAttribute("rep", r.Reprimands), new XAttribute("merit", r.Merit), new XAttribute("bare", r.Bare), new XAttribute("given", r.Given)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        records.Clear();
        docked = false;
        if (root?.Element("ranks") is not { } e) return;
        foreach (var x in e.Elements("r"))
            records[(string?)x.Attribute("key") ?? ""] = new Record
            {
                Rank = (int?)x.Attribute("rank") ?? 3, Stops = (int?)x.Attribute("stops") ?? 0, Reprimands = (int?)x.Attribute("rep") ?? 0,
                Merit = (int?)x.Attribute("merit") ?? 0, Bare = (string?)x.Attribute("bare") ?? "", Given = (string?)x.Attribute("given") ?? "",
            };
    }
}
