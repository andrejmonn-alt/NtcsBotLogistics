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
    private static readonly string[] Prefixes = Full.Concat(Short).Where(p => p.Length > 0).Distinct().OrderByDescending(p => p.Length).ToArray();

    internal static int Of(Character? c) => c is not null && records.TryGetValue(Life.Key(c), out var r) ? r.Rank : 0;

    internal static string Name(int rank) => rank is > 0 and < 16 ? Full[rank] : "";

    /// <summary>«товарищ мичман» — how a crewman is addressed (without a rank yet: «товарищ»).</summary>
    internal static string Address(Character c) => Of(c) is var r and > 0 ? "товарищ " + Full[r].ToLowerInvariant() : "товарищ";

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

    internal static string Compose(int rank, string bare)
    {
        if (rank <= 0) return bare;
        const int max = Barotrauma.Networking.Client.MaxNameLength;
        string Initial(string n)
        {
            var parts = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? $"{parts[0][0]}. {string.Join(' ', parts.Skip(1))}" : n;
        }
        foreach (var candidate in new[] { $"{Full[rank]} {bare}", $"{Full[rank]} {Initial(bare)}", $"{Short[rank]} {bare}", $"{Short[rank]} {Initial(bare)}" })
            if (candidate.Length <= max) return candidate;
        return $"{Short[rank]} {Initial(bare)}"[..max];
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
        // The review a minute into the stop, once the crew has come aboard and the rites have begun.
        if (nowDocked && !reviewDone && Timing.TotalTime - dockedAt > 60 && !Morale.Busy)
        {
            reviewDone = true;
            Review();
        }
    }

    private static Record Ensure(Character c)
    {
        var key = Life.Key(c);
        if (!records.TryGetValue(key, out var r))
        {
            r = new Record { Rank = FirstRank(c), Bare = Strip(c.Name) };
            records[key] = r;
            log($"звания: {r.Bare} — {Full[r.Rank]}", null);
        }
        Show(c, r);
        return r;
    }

    private static int FirstRank(Character c)
    {
        if (c.HasJob("captain")) return 11;
        if (!c.IsBot) return 3;
        // Hired after the campaign's first crew: a volunteer, proven by service. A veteran of three stops and more (a campaign that
        // began before the ranks) is ranked by his trade.
        if (!Ideology.FreshCrew && GameMain.GameSession?.Campaign is not null && Collective.ServedStops(c) < 3) return 1;
        var skill = c.Info?.Job?.PrimarySkill?.Identifier is { } id ? c.GetSkillLevel(id) : 0;
        return skill >= 90 ? 6 : skill >= 75 ? 5 : skill >= 60 ? 4 : 3;
    }

    /// <summary>Puts the rank before the name (or takes it off, if ranks are switched off), through the game's renaming.</summary>
    private static void Show(Character c, Record r)
    {
        if (c.Info is not { } info) return;
        var current = info.Name;
        // Renamed by someone else (a player, the game) since we last did it: what he is called now, without a rank, is his name.
        if (current != r.Given) r.Bare = Strip(current);
        var desired = Shown(c) ? Compose(r.Rank, r.Bare) : r.Bare;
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
        // Tell the clients (the crew list and the name above the head); a player's own character takes the new name next round.
        if (GameMain.GameSession?.Campaign is MultiPlayerCampaign mp) mp.SendCrewState((info.ID, info.Name), null, createNotification: false);
#endif
        log($"звания: «{from}» → «{info.Name}»", null);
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
                if (c.IsBot) c.Speak(string.Format(Talk.Pick(random, TalkLife.ServicePromoted), Full[r.Rank]), delay: 4,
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
        log($"звания: {r.Bare} — {Full[r.Rank]} → {Full[rank]} ({why})", up ? Color.LightGreen : Color.Orange);
        r.Rank = rank;
        r.Stops = r.Reprimands = r.Merit = 0;
        Show(c, r);
        if (!c.IsBot) Ustav.Notice(c, up ? $"Вам присвоено звание: {Full[rank]}." : $"Вы понижены в звании: {Full[rank]}.");
    }

    // ---------------------------------------------------------------- the meeting

    private static int Cap(Character c) => c.HasJob("captain") ? CaptainCap : CrewCap;

    private static int StopsNeeded(Record r) => Math.Max(1, 2 + r.Rank / 2 - r.Merit);

    private static float StandingNeeded(Record r) => 10 + 4 * r.Rank;

    private static bool SkillEnough(Character c, Record r) =>
        !c.IsBot || c.Info?.Job?.PrimarySkill?.Identifier is not { } id || c.GetSkillLevel(id) >= 35 + 5 * r.Rank;

    private static void Review()
    {
        var bots = Life.Bots().Where(Life.Able).ToList();
        if (bots.Count < 2) return;
        var candidate = Life.Crew()
            .Select(c => (c, r: Ensure(c), s: Esteem.Standing(c.Name) ?? 0))
            .Where(x => x.r.Rank >= 3 && x.r.Rank < Cap(x.c) && x.r.Stops >= StopsNeeded(x.r) && x.s >= StandingNeeded(x.r) && SkillEnough(x.c, x.r)
                && x.c.Name != Esteem.StrikeTarget && !x.c.IsHandcuffed)
            .OrderByDescending(x => x.s + x.r.Merit * 10).FirstOrDefault();
        if (candidate.c is null) return;
        var (subject, rec, standing) = candidate;
        var next = rec.Rank + 1;
        var place = Collective.MeetingPlace(bots);
        if (place is null) return;
        var who = bots.Where(b => b.Submarine == place.Submarine).Take(8).ToList();
        if (subject.IsBot && Life.Able(subject) && !who.Contains(subject)) who.Add(subject);
        Collective.Call(place, who, $"собрание: представление {subject.Name} к званию {Genitive[next]}", here =>
        {
            var chair = Collective.ChairOf(here, subject) ?? here.FirstOrDefault(h => h != subject);
            if (chair is null) return;
            var name = Bare(subject);
            var script = new List<(Character, string)>
            {
                (chair, string.Format(Talk.Pick(random, TalkLife.PromotionOpen), name, Genitive[next], Esteem.DeedOf(subject.Name) ?? "служба без замечаний")),
            };
            int yes = 0, no = 0, spoke = 0;
            foreach (var v in Life.Bots().Where(b => b != subject).OrderBy(b => here.Contains(b) ? 0 : 1))
            {
                var op = Esteem.Of(v.Name, subject.Name);
                var bar = Nature.Has(v, "grumbler") ? 25 : Nature.Has(v, "comrade") ? 0 : 10;
                var vote = op >= bar ? 1 : op <= -10 ? -1 : 0;
                if (vote > 0) yes++; else if (vote < 0) no++;
                if (spoke < 3 && here.Contains(v) && v != chair && vote != 0)
                {
                    spoke++;
                    script.Add((v, string.Format(Talk.Pick(random, vote > 0 ? TalkLife.PromotionFor : TalkLife.PromotionAgainst), name)));
                }
            }
            var passed = yes > no && yes >= 2;
            script.Add((chair, string.Format(Talk.Pick(random, passed ? TalkLife.PromotionPassed : TalkLife.PromotionFailed), name, Genitive[next], yes, no)));
            if (subject.IsBot && here.Contains(subject))
                script.Add((subject, Talk.Pick(random, passed ? TalkLife.PromotionThanks : TalkLife.PromotionShrug)));
            Morale.Play(script, $"собрание: {name} к званию {Genitive[next]} — {(passed ? "присвоено" : "отказано")} ({yes}/{no})", log);
            if (passed)
            {
                Set(subject, next, $"собрание: за {yes}, против {no}");
                Ustav.Banner($"Собрание экипажа присвоило {name} звание {Genitive[next]} (за {yes}, против {no}).");
                foreach (var b in Life.Bots().Where(b => b != subject)) Esteem.Lean(b.Name, subject.Name, 1);
            }
            else
            {
                rec.Stops = Math.Max(0, rec.Stops - 1);   // another try at a later stop
                Ustav.Banner($"Собрание экипажа отклонило представление {name} к званию {Genitive[next]} (за {yes}, против {no}).");
            }
        });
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
        Ustav.Banner($"Второй выговор в звании: {name} понижен до звания {Genitive[r.Rank]}.");
    }

    /// <summary>Console: «ntcslog rank имя N» (N — number of the rank 1–15 or its name).</summary>
    internal static string SetFromConsole(string who, string rank)
    {
        var c = Life.Crew().FirstOrDefault(x => x.Name.Contains(who, StringComparison.OrdinalIgnoreCase));
        if (c is null) return $"нет такого в экипаже: «{who}»";
        var n = int.TryParse(rank, out var i) ? i
            : Array.FindIndex(Full, f => f.Length > 0 && f.Equals(rank, StringComparison.OrdinalIgnoreCase));
        if (n is < 1 or > 15) return "звание: число 1–15 или название (Краснофлотец, Мичман…)";
        Set(c, n, "приказ из консоли");
        return $"{Bare(c)} — {Full[n]}";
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

    private static void SpeakPrefix(ref string message) => message = Tidy(message);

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
            yield return $"  {Full[r.Rank]} {r.Bare}: стоянок в звании {r.Stops} (нужно {StopsNeeded(r)}), стоят. {Esteem.Standing(c.Name) ?? 0:0} (нужно {StandingNeeded(r):0})"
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
