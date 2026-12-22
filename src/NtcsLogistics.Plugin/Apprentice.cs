using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Apprentices: a novice of a trade is taken on by a master of the same trade, for good (the one-off lessons at a stop are
/// <see cref="Collective"/>'s).
/// <list type="bullet">
/// <item>Who: the master — Старший краснофлотец or higher (the Устав gives him the right to teach), at least 15 points better at the
/// trade, not on bad terms; the novice — a junior (Краснофлотец or lower) or weak at his trade (under 50). Two novices a master at
/// most. Taken on with a few words, when the two meet.</item>
/// <item>The novice goes to his master when he is free and watches him work, asks, gets an answer — a little better at the trade
/// each time; the master praises him for a good deed and dresses him down for a bad one.</item>
/// <item>The novice is out of his apprenticeship when he is nearly as good as his master or of his rank: a few words, a saying to
/// remember, a step in rank if he is still a junior.</item>
/// <item>The master dies: the novice takes it hard, takes up his post (a step in rank), the master's other novices pass to him if
/// he may teach; and he quotes his master for the rest of the campaign: «как говорил Петров…».</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Apprentice
{
    private sealed class Tie
    {
        internal string Mentor = "", Job = "", MentorName = "";
        internal int Lessons;
    }

    private static readonly Dictionary<string, Tie> ties = new();                  // novice → his master
    private static readonly Dictionary<string, (string Name, string Job, bool Fallen)> teachers = new();   // former novice → the master he quotes
    private static readonly HashSet<string> deadSeen = new();
    private static readonly Random random = new();
    private static float pairTimer = 90, lessonTimer = 120, quoteTimer = 400;
    private static Action<string, Color?> log = (_, _) => { };

    private static Identifier? Skill(Character c) => c.Info?.Job?.PrimarySkill?.Identifier;
    private static string Job(Character c) => c.Info?.Job?.Prefab.Identifier.Value ?? "";
    private static float Level(Character c) => Skill(c) is { } s ? c.GetSkillLevel(s) : 0;
    private static Character? Find(string key) => Character.CharacterList.FirstOrDefault(c => !c.Removed && c.IsHuman && Life.Key(c) == key);

    internal static Character? MentorOf(Character c) => ties.TryGetValue(Life.Key(c), out var t) ? Find(t.Mentor) : null;

    internal static void Reset()
    {
        pairTimer = 90 + random.Next(60);
        lessonTimer = 120 + random.Next(60);
        quoteTimer = 400 + random.Next(300);
    }

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        Deaths();
        if (Morale.Busy || !Life.Calm(sub)) return;
        pairTimer -= step;
        lessonTimer -= step;
        quoteTimer -= step;
        if (pairTimer <= 0) { pairTimer = Outpost.Docked() ? 90 + random.Next(60) : 200 + random.Next(150); Pair(); }
        if (lessonTimer <= 0) { lessonTimer = Outpost.Docked() ? 80 + random.Next(60) : 150 + random.Next(120); Lesson(); }
        if (quoteTimer <= 0) { quoteTimer = 500 + random.Next(400); Quote(); }
        Graduate();
    }

    // ---------------------------------------------------------------- taking on

    private static void Pair()
    {
        var bots = Life.Bots().Where(b => Life.Able(b) && Morale.Free(b)).ToList();
        foreach (var n in bots.OrderBy(_ => random.Next()))
        {
            var nk = Life.Key(n);
            if (ties.ContainsKey(nk) || Skill(n) is null) continue;
            if (!(Ranks.Of(n) <= 3 || Level(n) < 50)) continue;
            var m = bots.Where(o => o != n && Job(o) == Job(n) && Ranks.Of(o) >= Ranks.Teacher && Level(o) >= Level(n) + 15
                    && Esteem.Of(o.Name, n.Name) > -20 && Esteem.Of(n.Name, o.Name) > -20 && ties.Values.Count(t => t.Mentor == Life.Key(o)) < 2
                    && o.Submarine == n.Submarine)
                .OrderByDescending(Level).FirstOrDefault();
            if (m is null || m.AIController is not HumanAIController ai) continue;
            var obj = new GatherObjective(m, ai.ObjectiveManager, null, n, priority: 20, maxTime: 80);
            obj.OnArrive = () =>
            {
                if (Morale.Busy || !Life.Able(n) || ties.ContainsKey(nk)) return;
                ties[nk] = new Tie { Mentor = Life.Key(m), Job = Job(m), MentorName = Ranks.Bare(m) };
                var script = new List<(Character, string)>
                {
                    (m, string.Format(Talk.Pick(random, TalkLife.TakeOn), Ranks.Surname(n))),
                    (n, string.Format(Talk.Pick(random, Nature.Has(n, "grumbler") ? TalkLife.TakeOnGrumble : TalkLife.TakeOnReply), Ranks.Address(m))),
                };
                Morale.Play(script, $"ученик: {m.Name} берёт в ученики {n.Name}", log);
                Esteem.Adjust(m.Name, n.Name, 3);
                Esteem.Adjust(n.Name, m.Name, 3);
                obj.ReleaseAt(Timing.TotalTime + 20);
            };
            ai.ObjectiveManager.AddObjective(obj);
            log($"ученик: {m.Name} идёт к {n.Name} — взять в ученики", null);
            return;
        }
    }

    // ---------------------------------------------------------------- lessons

    private static void Lesson()
    {
        foreach (var (nk, tie) in ties.OrderBy(_ => random.Next()).ToList())
        {
            if (Find(nk) is not { } n || Find(tie.Mentor) is not { } m) continue;
            if (!Life.Able(n) || !Life.Able(m) || !Morale.Free(n) || Morale.Talking.Contains(m.ID) || n.Submarine != m.Submarine) continue;
            if (n.AIController is not HumanAIController ai) continue;
            var obj = new GatherObjective(n, ai.ObjectiveManager, null, m, priority: 16, maxTime: 70);
            obj.OnArrive = () =>
            {
                if (Morale.Busy || !Life.Able(m)) return;
                var lines = TalkLife.Lessons.TryGetValue(tie.Job, out var l) ? l : TalkLife.Lessons[""];
                var (q, a) = lines[random.Next(lines.Length)];
                var script = new List<(Character, string)> { (n, q), (m, a) };
                script.Add((n, Talk.Pick(random, Nature.Has(n, "joker") ? TalkLife.LessonJoke : TalkLife.LessonThanks)));
                // A busy master: «смотри и учись» — watching is a lesson too.
                if (m.AIController is HumanAIController { ObjectiveManager.CurrentObjective: not null and not AIObjectiveIdle } && random.NextDouble() < 0.5)
                    script.Insert(0, (m, Talk.Pick(random, TalkLife.WatchAndLearn)));
                Morale.Play(script, $"ученик: {n.Name} у {m.Name} (урок {tie.Lessons + 1})", log);
                tie.Lessons++;
                if (Skill(n) is { } s) n.Info?.IncreaseSkillLevel(s, 0.4f + (float)random.NextDouble() * 0.5f);
                Esteem.Adjust(n.Name, m.Name, 1);
                obj.ReleaseAt(Timing.TotalTime + 25);
            };
            ai.ObjectiveManager.AddObjective(obj);
            return;
        }
    }

    /// <summary>From <see cref="Esteem.Deed"/>: his novice did well — praise; did badly — a dressing down (when the master is near).</summary>
    internal static void OnDeed(Character subject, float delta, string kind)
    {
        if (Math.Abs(delta) < 1 || !ties.TryGetValue(Life.Key(subject), out var tie) || Find(tie.Mentor) is not { } m) return;
        if (!Life.Able(m) || !m.IsBot || Vector2.Distance(m.WorldPosition, subject.WorldPosition) > 1500) return;
        var lines = delta > 0 ? TalkLife.MentorPraise : TalkLife.MentorScold;
        m.Speak(string.Format(delta > 0 ? Talk.Pick(random, lines) : Mat.Pick(random, lines, TalkLife.MentorScoldMat, 0.4), Ranks.Surname(subject)), delay: 3,
            identifier: $"ntcslogistics.mentor.{m.ID}".ToIdentifier(), minDurationBetweenSimilar: 90);
    }

    private static void Graduate()
    {
        foreach (var (nk, tie) in ties.ToList())
        {
            if (Find(nk) is not { } n || Find(tie.Mentor) is not { } m || !Life.Able(n) || !Life.Able(m)) continue;
            if (!(Level(n) >= Level(m) - 5 || Ranks.Of(n) >= Ranks.Of(m) || tie.Lessons >= 25)) continue;
            if (!Life.SameRoom(n, m) || !Morale.Free(n) || Morale.Talking.Contains(m.ID) || Morale.Busy) continue;
            ties.Remove(nk);
            teachers[nk] = (tie.MentorName, tie.Job, false);
            var script = new List<(Character, string)>
            {
                (m, string.Format(Talk.Pick(random, TalkLife.Graduation), Ranks.Surname(n))),
                (m, Maxim(tie.Job)),
                (n, string.Format(Talk.Pick(random, TalkLife.GraduationReply), Ranks.Address(m))),
            };
            Morale.Play(script, $"ученик: {n.Name} выпущен из учеников {m.Name}", log);
            Esteem.Adjust(m.Name, n.Name, 5);
            Esteem.Adjust(n.Name, m.Name, 5);
            if (Ranks.Of(n) < Ranks.Teacher) Ranks.Set(n, Ranks.Of(n) + 1, $"окончил ученичество у {m.Name}");
            return;
        }
    }

    private static string Maxim(string job) => Talk.Pick(random, TalkLife.Maxims.TryGetValue(job, out var l) ? l : TalkLife.Maxims[""]);

    // ---------------------------------------------------------------- the master dies

    private static void Deaths()
    {
        foreach (var dead in Character.CharacterList.Where(d => d.IsDead && d.IsHuman && d.IsOurCrew() && !d.Removed).ToList())
        {
            var dk = Life.Key(dead);
            if (!deadSeen.Add(dk)) continue;
            // The novice of the dead: nothing more to learn from him; the master of the dead: lost a novice.
            ties.Remove(dk);
            var orphans = ties.Where(t => t.Value.Mentor == dk).Select(t => t.Key).ToList();
            if (orphans.Count == 0) continue;
            var heir = orphans.Select(Find).Where(o => o is { IsDead: false }).OrderByDescending(o => Level(o!)).FirstOrDefault();
            var tieOfHeir = heir is null ? null : ties[Life.Key(heir)];
            foreach (var o in orphans)
            {
                var t = ties[o];
                ties.Remove(o);
                teachers[o] = (t.MentorName, t.Job, true);
            }
            if (heir is null || tieOfHeir is null) continue;
            heir.Speak(string.Format(Talk.Pick(random, TalkLife.MentorLost), tieOfHeir.MentorName), delay: 4,
                identifier: $"ntcslogistics.mentorlost.{heir.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            Moods.AddStress(heir, 15);
            Ranks.Set(heir, Ranks.Of(heir) + 1, $"принял пост погибшего наставника {tieOfHeir.MentorName}");
            Ustav.Banner($"{Ranks.Bare(heir)} принимает пост погибшего наставника — {tieOfHeir.MentorName}.");
            // The other novices pass to him, if he may teach.
            if (Ranks.Of(heir) >= Ranks.Teacher)
                foreach (var o in orphans.Where(o => o != Life.Key(heir)))
                {
                    ties[o] = new Tie { Mentor = Life.Key(heir), Job = tieOfHeir.Job, MentorName = Ranks.Bare(heir) };
                    teachers.Remove(o);
                }
            log($"ученик: погиб наставник {tieOfHeir.MentorName} — пост принимает {heir.Name}", Color.Orange);
        }
        deadSeen.RemoveWhere(k => Character.CharacterList.Any(c => !c.Removed && !c.IsDead && Life.Key(c) == k));   // a rolled-back round: he lives
    }

    /// <summary>A former novice quotes his master — the fallen ones above all.</summary>
    private static void Quote()
    {
        foreach (var (nk, t) in teachers.OrderBy(x => x.Value.Fallen ? 0 : 1).ThenBy(_ => random.Next()))
        {
            if (Find(nk) is not { } n || !Morale.Free(n)) continue;
            var line = string.Format(Talk.Pick(random, t.Fallen ? TalkLife.QuoteFallen : TalkLife.QuoteMaster), t.Name.Split(' ').Last(), Maxim(t.Job));
            var listener = Life.Bots().FirstOrDefault(b => b != n && Morale.Free(b) && Life.SameRoom(b, n));
            if (listener is null) { n.Speak(line, identifier: $"ntcslogistics.quote.{n.ID}".ToIdentifier(), minDurationBetweenSimilar: 120); return; }
            Morale.Play([(n, line), (listener, Talk.Pick(random, t.Fallen ? TalkLife.QuoteFallenReply : TalkLife.QuoteReply))], $"вспоминает наставника {t.Name}", log);
            return;
        }
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        if (ties.Count == 0 && teachers.Count == 0) yield break;
        yield return "ученики:";
        foreach (var (n, t) in ties) yield return $"  {n} — ученик {t.MentorName} ({t.Job}), уроков {t.Lessons}";
        foreach (var (n, t) in teachers) yield return $"  {n} — выученик {t.Name}{(t.Fallen ? " (погиб)" : "")}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("apprentices");
        foreach (var (n, t) in ties)
            e.Add(new XElement("tie", new XAttribute("novice", n), new XAttribute("mentor", t.Mentor), new XAttribute("job", t.Job),
                new XAttribute("name", t.MentorName), new XAttribute("lessons", t.Lessons)));
        foreach (var (n, t) in teachers)
            e.Add(new XElement("taught", new XAttribute("novice", n), new XAttribute("name", t.Name), new XAttribute("job", t.Job), new XAttribute("fallen", t.Fallen)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        ties.Clear();
        teachers.Clear();
        deadSeen.Clear();
        if (root?.Element("apprentices") is not { } e) return;
        foreach (var x in e.Elements("tie"))
            ties[(string?)x.Attribute("novice") ?? ""] = new Tie
            {
                Mentor = (string?)x.Attribute("mentor") ?? "", Job = (string?)x.Attribute("job") ?? "", MentorName = (string?)x.Attribute("name") ?? "",
                Lessons = (int?)x.Attribute("lessons") ?? 0,
            };
        foreach (var x in e.Elements("taught"))
            teachers[(string?)x.Attribute("novice") ?? ""] = ((string?)x.Attribute("name") ?? "", (string?)x.Attribute("job") ?? "", (bool?)x.Attribute("fallen") ?? false);
    }
}
