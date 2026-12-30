using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The crew as a collective, beyond single conversations:
/// <list type="bullet">
/// <item>Friends (both 40 and more) seek each other out, talk, grow closer; a friend down brings his friend running.</item>
/// <item>A master of his trade teaches a novice of the same trade: the novice's skill grows, both like each other more.</item>
/// <item>A newcomer is not trusted for his first three stops: veterans tease him, until he proves himself in a fight or serves his time.</item>
/// <item>A quarrel goes in stages — a remark, a row, «I won't work with him» (he walks out when the other comes in), a fight —
/// and a friend of both, or the captain, may make peace at any stage.</item>
/// <item>A meeting at a stop: the crew votes on a complaint against its worst member (a reprimand, or forgiveness), or thanks its best.</item>
/// <item>Rumours of a bad deed pass from mouth to mouth and grow with each telling; each believer thinks worse of the man; a grudge
/// may invent one outright, and a friend may expose the lie — then the liar pays. A man who overhears gossip about himself flares up.</item>
/// <item>Rites: welcome of newcomers, a wake for the dead (gathered, words, a minute of silence), a toast after a clean victory,
/// service anniversaries, initiation into a new biome, the baptism of the abyss, silence passing a wreck, a luck rite at departure.</item>
/// </list>
/// No money changes hands in any of it.
/// </summary>
internal static class Collective
{
    private static readonly Random random = new();
    /// <summary>The sub hit the rocks on this crossing (the helmsman gets no «not a single blow» credit).</summary>
    internal static bool ImpactThisCrossing;

    /// <summary>The hull was holed on this crossing, by anything.</summary>
    internal static bool BreachThisCrossing;
    /// <summary>The last round ended with missions done and nobody dead: a toast at the next stop.</summary>
    internal static bool Victory;

    private sealed class Rumor
    {
        public string Subject = "", Kind = "", Why = "", Origin = "";
        public int Level, Told, Stops;
        public bool Lie;
        public readonly HashSet<string> Knows = new(), Doubt = new();
    }

    private sealed class Gathering
    {
        public Hull Place = null!;
        public List<(Character Who, GatherObjective Obj)> Who = new();
        public double Until;
        public Action<List<Character>> Run = _ => { };
        public string What = "";
        /// <summary>Everyone sits down first (the crew meeting): the words wait till most are seated.</summary>
        public bool Sit;
    }

    /// <summary>A chair, stool, bench or sofa to sit on at a meeting — not a bed, bunk or operating table.</summary>
    internal static bool IsMeetingSeat(Item i) => Seats.IsSeat(i) && !Beds.IsBed(i)
        && !i.Prefab.Identifier.Value.Contains("bed", StringComparison.OrdinalIgnoreCase) && !i.Prefab.Identifier.Value.Contains("bunk", StringComparison.OrdinalIgnoreCase)
        && !i.HasTag("bed".ToIdentifier());

    /// <summary>Set by a gathering's rite: how long its words take, so nobody walks off mid-meeting.</summary>
    private static float holdFor;

    // Kept in the save.
    private static readonly Dictionary<string, int> served = new();
    private static readonly HashSet<string> accepted = new(), baptized = new(), mourned = new(), congratulated = new();
    private static readonly Dictionary<string, HashSet<string>> biomes = new();
    private static readonly Dictionary<(string A, string B), int> quarrels = new();
    private static readonly List<Rumor> rumors = new();

    // This stop, this round.
    private static bool medsDone;
    private static bool docked, welcomeDone, funeralDone, meetingDone, anniversaryDone, biomeDone, abyssDone, wreckDone;
    private static double dockedAt, levelStart;
    private static float timer = 5, rumorTimer = 40, quarrelTimer = 90, friendTimer = 60, mentorTimer = 120, hazeTimer = 150;
    private static readonly HashSet<(string, string)> mentoredThisStop = new();
    private static readonly Dictionary<string, int> bonded = new();
    private static readonly HashSet<ushort> worriedFor = new();
    private static readonly Dictionary<ushort, double> avoidedAt = new();
    private static readonly List<Gathering> gatherings = new();
    private static Action<string, Color?> log = (_, _) => { };

    private static IEnumerable<Character> Bots() => Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew());
    private static IEnumerable<Character> Crew() => Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew());
    private static bool Able(Character c) => !c.IsIncapacitated && !c.IsHandcuffed;
    private static float Of(Character a, Character b) => Esteem.Of(a.Name, b.Name);
    private static int Served(Character c) => served.GetValueOrDefault(c.Name);
    internal static int ServedStops(Character c) => Served(c);
    private static bool Newcomer(Character c) => c.IsBot && Served(c) < 3 && !accepted.Contains(c.Name);
    private static bool Near(Character a, Character b, float d = 700) => a.Submarine == b.Submarine && a.CurrentHull is not null && a.CurrentHull == b.CurrentHull
        && Vector2.Distance(a.WorldPosition, b.WorldPosition) < d;

    /// <summary>Those alive now are not mourned (a rolled-back round): their mourning may happen again if they die for real.</summary>
    internal static void Unmourn(HashSet<string> living) => mourned.RemoveWhere(living.Contains);
    private static string P(IReadOnlyList<string> lines, params object[] args) => string.Format(Talk.Pick(random, lines), args);

    internal static void Reset()
    {
        biomeDone = abyssDone = wreckDone = false;
        levelStart = Timing.TotalTime;
        foreach (var g in gatherings) foreach (var (_, o) in g.Who) o.Finish();
        gatherings.Clear();
        worriedFor.Clear();
        avoidedAt.Clear();
        haul.Clear();
        offeredAt.Clear();
        Ideology.Reset();
        docked = false;
        sittingTill = 0;
    }

    // ---------------------------------------------------------------- the loop

    internal static void Update(float deltaTime, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        Gatherings();
        timer -= deltaTime;
        if (timer > 0) return;
        const float step = 5;
        timer = step;
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) Arrive();
        if (!nowDocked && docked) Depart();
        docked = nowDocked;
        var bots = Bots().ToList();
        if (bots.Count == 0) return;
        FriendsInTrouble(bots);
        Avoid(bots);
        Acknowledge(bots);
        var calm = nowDocked || Readiness.Current <= Readiness.Grade.Боевая
            && !Character.CharacterList.Any(m => !m.IsDead && m.IsHostile() && Vector2.Distance(m.WorldPosition, sub.WorldPosition) < 8000);
        if (!calm) return;
        if (gatherings.Count == 0 && !Morale.Busy)
        {
            if (nowDocked) StopRites(bots);
            else SeaRites(sub, bots);
        }
        Rumours(bots, nowDocked, step);
        Quarrels(bots, nowDocked, step);
        Friends(bots, step);
        Mentors(bots, nowDocked, step);
        Hazing(bots, nowDocked, step);
        Swaps(bots, nowDocked, step);
        if (nowDocked) Pilfer(bots, step);
    }

    private static void Arrive()
    {
        dockedAt = Timing.TotalTime;
        lately.Clear();
        welcomeDone = funeralDone = meetingDone = anniversaryDone = medsDone = false;
        mentoredThisStop.Clear();
        bonded.Clear();
        pilferedThisStop.Clear();
        haul.Clear();
        offeredAt.Clear();
        foreach (var c in Crew()) served[c.Name] = Served(c) + 1;
        foreach (var c in Crew().Where(Esteem.Respected)) congratulated.Add("r:" + c.Name);
        // Three stops served: one of us, proven or not.
        foreach (var n in Bots().Where(b => !accepted.Contains(b.Name) && Served(b) >= 3).ToList())
        {
            accepted.Add(n.Name);
            log($"коллектив: {n.Name} отслужил три стоянки — теперь свой", Color.LightGreen);
        }
        foreach (var r in rumors) r.Stops++;
        rumors.RemoveAll(r => r.Stops >= 3 || r.Told >= 8);
        // A grudge that has cooled ends the quarrel.
        foreach (var k in quarrels.Keys.ToList())
            if (Esteem.Of(k.A, k.B) > -15) quarrels.Remove(k);
    }

    private static void Depart()
    {
        ImpactThisCrossing = BreachThisCrossing = false;
        Ideology.FreshCrew = false;
        // The luck rite as the hatch closes.
        var two = Bots().Where(Able).OrderBy(_ => random.Next()).Take(2).ToList();
        if (two.Count == 0) return;
        var script = new List<(Character, string)> { (two[0], Talk.Pick(random, TalkCollective.Luck)) };
        if (two.Count > 1) script.Add((two[1], Talk.Pick(random, TalkCollective.LuckReply)));
        Morale.Play(script, "обряд на удачу при отходе", log);
    }

    // ---------------------------------------------------------------- gatherings

    /// <summary>Calls people to one room; when most are there (or 40 s pass) the rite runs with whoever came.</summary>
    private static void Gather(Hull place, IEnumerable<Character> who, string what, Action<List<Character>> run, bool sit = false)
    {
        var g = new Gathering { Place = place, Until = Timing.TotalTime + (sit ? 45 : 40), Run = run, What = what, Sit = sit };
        foreach (var c in who.Distinct())
        {
            if (c.AIController is not HumanAIController ai) continue;
            var obj = new GatherObjective(c, ai.ObjectiveManager, place, null,
                // To the meeting from the guns and the helm too (standing orders are 60–70): nothing goes on at a stop. A medic may be needed.
                priority: sit && Outpost.Docked() && !c.HasJob("medicaldoctor") ? 72 : 30, maxTime: sit ? 420 : 150) { Sit = sit };
            ai.ObjectiveManager.AddObjective(obj);
            g.Who.Add((c, obj));
        }
        if (g.Who.Count == 0) return;
        gatherings.Add(g);
        log($"коллектив: сбор — {what} ({place.DisplayName.Value}, {g.Who.Count} чел.)", null);
    }

    /// <summary>A sitting meeting is on, or gathering.</summary>
    internal static bool Meeting => Outpost.Docked() && (gatherings.Any(g => g.Sit) || Timing.TotalTime < sittingTill);
    private static double sittingTill;
    /// <summary>Mourned at this stop: the meeting speaks of them.</summary>
    private static readonly List<string> lately = new();

    private static void Gatherings()
    {
        for (var i = gatherings.Count - 1; i >= 0; i--)
        {
            var g = gatherings[i];
            var here = g.Who.Where(w => !w.Who.IsDead && w.Who.CurrentHull == g.Place).Select(w => w.Who).ToList();
            if (here.Count < Math.Ceiling(g.Who.Count * 0.7) && Timing.TotalTime < g.Until) continue;
            // A sitting meeting: most of the seats there taken first (as many as there are seats, or people).
            if (g.Sit && Timing.TotalTime < g.Until)
            {
                var seats = Item.ItemList.Count(it => !it.Removed && it.CurrentHull == g.Place && IsMeetingSeat(it));
                if (here.Count(Seats.Sitting) < Math.Floor(Math.Min(seats, here.Count) * 0.8)) continue;
            }
            gatherings.RemoveAt(i);
            holdFor = 0;
            if (here.Count > 0) Guarded(() => { g.Run(here); return 0f; });
            // Let them go once the words are said.
            var release = Timing.TotalTime + (g.Sit && holdFor > 0 ? holdFor + 5 : Math.Max(60, holdFor + 10));
            foreach (var (_, o) in g.Who) o.ReleaseAt(release);
            if (g.Sit) sittingTill = release;
        }
    }

    private static float Guarded(Func<float> f)
    {
        try { return f(); }
        catch (Exception ex) { log($"коллектив: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red); return 0; }
    }

    /// <summary>
    /// Where the crew meets: the Legat's «Зал Съездов» (any room with «съезд» in its name), else the largest dry room of the sub
    /// (no ballast, airlock or wet room, not flooded).
    /// </summary>
    internal static Hull? MeetingHall(Submarine? sub)
    {
        if (sub is null) return null;
        var hulls = Hull.HullList.Where(h => h.Submarine == sub && !h.IsWetRoom && h.WaterPercentage < 30 && h.FireSources.Count == 0).ToList();
        bool Named(Hull h, params string[] w) => w.Any(x => (h.RoomName ?? "").Contains(x, StringComparison.OrdinalIgnoreCase)
            || h.DisplayName.Value.Contains(x, StringComparison.OrdinalIgnoreCase));
        return hulls.FirstOrDefault(h => Named(h, "съезд"))
            ?? hulls.Where(h => !Named(h, "балласт", "ballast", "шлюз", "airlock", "docking"))
                .OrderByDescending(h => h.Rect.Width * h.Rect.Height).FirstOrDefault();
    }

    private static Hull? PlaceFor(List<Character> bots)
    {
        if (MeetingHall(Submarine.MainSub) is { } hall) return hall;
        if (Captain.Bot() is { CurrentHull: { } ch } cap && cap.Submarine == Submarine.MainSub) return ch;
        return bots.Where(b => b.CurrentHull is not null && b.Submarine == Submarine.MainSub).GroupBy(b => b.CurrentHull)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>For <see cref="Ranks"/>: where the crew meets, who chairs, and the call to the meeting.</summary>
    internal static Hull? MeetingPlace(List<Character> bots) => PlaceFor(bots);
    internal static Character? ChairOf(List<Character> bots, Character? not = null) =>
        bots.Where(b => b != not && Able(b)).OrderByDescending(b => b.HasJob("captain") ? 100 : Ranks.Of(b)).ThenByDescending(b => Esteem.Standing(b.Name) ?? 0).FirstOrDefault();
    internal static void Call(Hull place, IEnumerable<Character> who, string what, Action<List<Character>> run, bool sit = false) => Gather(place, who, what, run, sit);
    /// <summary>From a gathering's rite: keep them together this long.</summary>
    internal static void Hold(float seconds) => holdFor = Math.Max(holdFor, seconds);

    private static Character? Chair(List<Character> bots, Character? not = null) =>
        Captain.Bot() is { } cap && cap != not && Able(cap) ? cap
        : bots.Where(b => b != not && Able(b)).OrderByDescending(b => Esteem.Standing(b.Name) ?? 0).FirstOrDefault();

    // ---------------------------------------------------------------- rites at a stop

    private static void StopRites(List<Character> bots)
    {
        var t = Timing.TotalTime - dockedAt;
        if (!welcomeDone && t >= 15) { welcomeDone = true; Welcome(bots); return; }
        if (!funeralDone && t >= 30) { funeralDone = true; Funeral(bots); return; }
        if (Victory && t >= 50) { Victory = false; Toast(bots); return; }
        if (!anniversaryDone && t >= 65) { anniversaryDone = true; Anniversaries(bots); return; }
        // The crew meeting five minutes before undocking (by the captain's countdown; without a captain bot, at the same time of the stop).
        if (!meetingDone && (Captain.SecondsToDepart is { } left ? left <= 340 : t >= Captain.StopSeconds - 340)) { meetingDone = true; CrewMeeting(bots); return; }
        if (!medsDone && t >= 110) { medsDone = true; MedsToMedic(bots); }
    }

    private static void Welcome(List<Character> bots)
    {
        // Everyone not yet welcomed: hired at this stop (not counted for it yet) or at the last one.
        var fresh = bots.Where(b => Served(b) <= 2 && !congratulated.Contains("w:" + b.Name)).ToList();
        foreach (var b in bots) congratulated.Add("w:" + b.Name);
        if (fresh.Count == 0) return;
        var vets = bots.Where(b => !fresh.Contains(b)).ToList();
        var chair = Captain.Bot() is { } cap && Able(cap) ? cap : vets.FirstOrDefault();
        if (chair is null) return;
        var names = string.Join(", ", fresh.Where(f => f != chair).Select(f => f.Name));
        if (names.Length == 0) return;
        var script = new List<(Character, string)>
        {
            (chair, vets.Count == 0 && fresh.Contains(chair) ? P(TalkCollective.NewCrew, names) : P(TalkCollective.Welcome, names, Ustav.CallSign(Submarine.MainSub))),
        };
        if (vets.FirstOrDefault(v => v != chair) is { } vet) script.Add((vet, P(TalkCollective.WelcomeVet, fresh[0].Name)));
        if (fresh.FirstOrDefault(f => f != chair) is { } nw) script.Add((nw, Talk.Pick(random, TalkCollective.WelcomeReply)));
        Morale.Play(script, $"встреча новичков: {names}", log);
    }

    private static void Funeral(List<Character> bots)
    {
        var dead = Esteem.DeadDeaths().Where(d => !mourned.Contains(d.Victim)).ToList();
        if (dead.Count == 0 || PlaceFor(bots) is not { } place) return;
        foreach (var d in dead) mourned.Add(d.Victim);
        lately.AddRange(dead.Select(d => d.Victim));
        var who = bots.Where(b => Able(b) && b.Submarine == place.Submarine).Take(8).ToList();
        var names = string.Join(", ", dead.Select(d => d.Victim));
        Gather(place, who, $"поминки по {names}", sit: true, run: here =>
        {
            var chair = Chair(here) ?? here[0];
            var script = new List<(Character, string)> { (chair, P(TalkCollective.WakeOpen, names)) };
            foreach (var d in dead.Take(3))
            {
                var friend = here.Where(h => h != chair && Esteem.Of(h.Name, d.Victim) >= 15).OrderByDescending(h => Esteem.Of(h.Name, d.Victim)).FirstOrDefault()
                             ?? here.FirstOrDefault(h => h != chair);
                if (friend is null) continue;
                script.Add((friend, P(TalkCollective.WakeMemory, d.Victim)));
                if (d.Culprit is { } culprit && here.FirstOrDefault(h => h.Name != culprit && Esteem.Of(h.Name, culprit) <= -25) is { } angry)
                    script.Add((angry, P(TalkCollective.WakeBlame, d.Victim, culprit)));
            }
            script.Add((chair, Talk.Pick(random, TalkCollective.WakeClose)));
            Morale.Play(script, $"поминки по {names}", log);
            Ustav.Banner($"Минута молчания. Экипаж поминает: {names}.");
            foreach (var h in here) Moods.AddStress(h, -10);
            Esteem.Solidarity(2, "поминки");
        });
    }

    private static void Toast(List<Character> bots)
    {
        var chair = Chair(bots);
        if (chair is null) return;
        var script = new List<(Character, string)> { (chair, Talk.Pick(random, TalkCollective.Victory)) };
        foreach (var b in bots.Where(b => b != chair && Able(b)).OrderBy(_ => random.Next()).Take(2))
            script.Add((b, Talk.Pick(random, TalkCollective.Cheer)));
        Morale.Play(script, "праздник: задания выполнены, все живы", log);
        Esteem.Solidarity(2, "чистая победа в рейсе");
        foreach (var b in bots) Moods.AddStress(b, -8);
    }

    private static void Anniversaries(List<Character> bots)
    {
        foreach (var c in Crew())
        {
            var n = Served(c);
            if (n is not (10 or 25 or 50 or 100) || !congratulated.Add($"{c.Name}:{n}")) continue;
            var chair = Chair(bots, c);
            if (chair is null) return;
            var script = new List<(Character, string)> { (chair, P(TalkCollective.Anniversary, c.Name, n)) };
            foreach (var b in bots.Where(b => b != chair && b != c && Able(b)).OrderBy(_ => random.Next()).Take(2))
                script.Add((b, P(TalkCollective.AnniversaryCheer, c.Name)));
            if (c.IsBot) script.Add((c, Talk.Pick(random, TalkCollective.AnniversaryReply)));
            Morale.Play(script, $"годовщина службы: {c.Name}, {n} стоянок", log);
            foreach (var b in bots.Where(b => b != c)) Esteem.Adjust(b.Name, c.Name, 4);
            return;   // one a stop
        }
    }

    /// <summary>
    /// The crew meeting, a little over five minutes before undocking, at every stop, in the meeting hall (<see cref="MeetingHall"/>), everyone
    /// seated. First a promotion: whoever thinks best of the candidate proposes him, then each one present says yes or no and why,
    /// four seconds apart; the chair counts the votes. Then a demotion: whoever thinks worst of the crew's worst proposes bringing him
    /// down a rank, and the same. No candidate — that part is not held. Before the votes the crew talks over its affairs (<see cref="MeetingTalk"/>), always.
    /// </summary>
    private static void CrewMeeting(List<Character> bots)
    {
        // The medal of the stop: given after the meeting; if the meeting does not come together, without it.
        var hero = Medal.Best();
        var medalGiven = hero is null;
        void Award() { if (medalGiven) return; medalGiven = true; Medal.Present(hero!.Value.Who, log); }
        if (hero is not null) Later.Invoke(Award, 200);
        if (bots.Count < 3 || PlaceFor(bots) is not { } place) { Award(); return; }
        var promo = Ranks.PromotionCandidate();
        var demote = Ranks.DemotionCandidate(promo?.Subject);
        var who = bots.Where(b => Able(b) && b.Submarine == place.Submarine).ToList();
        if (who.Count < 3) { log($"собрание: на борту всего {who.Count} — собрания нет", null); Award(); return; }
        foreach (var s in new[] { promo?.Subject, demote })
            if (s is { IsBot: true } && Able(s) && !who.Contains(s)) who.Add(s);
        if (hero is { Who: { IsBot: true } h0 } && Able(h0) && !who.Contains(h0)) who.Add(h0);
        var what = string.Join("; ", new[] { hero is { } m0 ? $"медаль {m0.Who.Name}" : null, promo is { } p0 ? $"повышение {p0.Subject.Name}" : null, demote is { } d0 ? $"понижение {d0.Name}" : null, "дела экипажа" }.Where(x => x is not null));
        Gather(place, who, $"собрание: {what}", sit: true, run: here =>
        {
            var chair = Chair(here, promo?.Subject) ?? here.FirstOrDefault();
            if (chair is null) return;
            var script = new List<(Character, string)> { (chair, Talk.Pick(random, TalkCollective.AgendaOpen)) };
            // Three minutes before undocking the guard falls in: the talk is as long as the votes leave time for.
            var votes = (promo is null ? 0 : 10) + (demote is null ? 0 : 10);
            MeetingTalk.Discuss(script, here, chair, place.Submarine!, lately.Distinct().ToList(), Math.Max(10, 30 - votes));
            if (promo is { } p) Vote(script, here, chair, p.Subject, promote: true, p.Next);
            if (demote is { } d) Vote(script, here, chair, d, promote: false, 0);
            if (hero is { } best) Medal.Announce(script, chair, best.Who, best.Points);
            script.Add((chair, Talk.Pick(random, TalkCollective.AgendaClose)));
            holdFor = Morale.Play(script, $"собрание: {what}", log, gap: 3.6f);
            if (hero is not null) Later.Invoke(Award, holdFor + 1);
        });
    }

    /// <summary>One question of the meeting: the proposal, everyone's word (yes/no and why), the count, the decision, the subject's answer.</summary>
    private static void Vote(List<(Character, string)> script, List<Character> here, Character chair, Character subject, bool promote, int next)
    {
        var name = Ranks.Bare(subject);
        var rank = promote ? Ranks.TitleOf(subject, next) : Ranks.TitleOf(subject, Math.Max(1, Ranks.Of(subject) - 1));
        // Who proposes: the one who thinks best (worst) of him; else the chair.
        var proposer = (promote
                ? here.Where(h => h != subject && Of(h, subject) >= 15).OrderByDescending(h => Of(h, subject))
                : here.Where(h => h != subject && Of(h, subject) <= -15).OrderBy(h => Of(h, subject))).FirstOrDefault() ?? chair;
        script.Add((proposer, promote
            ? P(TalkCollective.ProposeUp, name, rank, Reason(proposer, subject, true, true))
            : P(TalkCollective.ProposeDown, name, rank, Reason(proposer, subject, false, true))));
        int yes = 0, no = 0, spoke = 0;
        foreach (var v in Bots().Where(b => b != subject).OrderBy(b => here.Contains(b) ? 0 : 1).ThenBy(_ => random.Next()))
        {
            var op = Of(v, subject);
            // Up: for a friend or one he respects; down: for a man he can't stand. Character bends the bar.
            var bar = Nature.Has(v, "grumbler") ? 25 : Nature.Has(v, "comrade") ? 0 : 10;
            var vote = v == proposer ? 1 : promote ? (op >= bar ? 1 : op <= -10 ? -1 : 0) : (op <= -15 ? 1 : op >= 10 ? -1 : 0);
            if (vote > 0) yes++; else if (vote < 0) no++;
            if (v == proposer || v == chair || !here.Contains(v) || spoke >= 10) continue;
            spoke++;
            script.Add((v, vote == 0 ? Talk.Pick(random, TalkCollective.VoteAbstain) : Reason(v, subject, promote, vote > 0, opener: true)));
        }
        var passed = yes > no && yes >= 2;
        script.Add((chair, promote
            ? string.Format(Talk.Pick(random, passed ? TalkLife.PromotionPassed : TalkLife.PromotionFailed), name, rank, yes, no)
            : P(passed ? TalkCollective.DownPassed : TalkCollective.DownFailed, name, rank, yes, no)));
        if (subject.IsBot && here.Contains(subject))
            script.Add((subject, Talk.Pick(random, promote ? (passed ? TalkLife.PromotionThanks : TalkLife.PromotionShrug) : (passed ? TalkCollective.Resent : TalkCollective.Forgiven))));
        if (promote) Ranks.Decided(subject, next, passed, yes, no);
        else Ranks.Demoted(subject, passed, yes, no);
        if (!subject.IsBot) Ustav.Notice(subject, promote
            ? passed ? $"Собрание присвоило вам звание {rank}." : "Собрание пока не поддержало ваше повышение."
            : passed ? $"Собрание понизило вас до звания {rank}." : "Собрание не стало понижать вас в звании. Не подведите.");
        log($"собрание: {name} — {(promote ? "повышение" : "понижение")} {(passed ? "принято" : "отклонено")} (за {yes}, против {no})", passed ? Color.LightGreen : Color.Orange);
    }

    /// <summary>
    /// Why he says yes or no — from what there is: the man's last deed (good or bad), what the speaker thinks of him, his skill in his
    /// trade, how long he has served in his rank.
    /// </summary>
    private static string Reason(Character speaker, Character subject, bool promote, bool yes, bool opener = false)
    {
        var name = Ranks.Bare(subject);
        var deed = Esteem.FullDeedOf(subject.Name);
        var good = deed is { } dg && !Esteem.IsBad(dg.Kind) ? dg.Why.Replace("о нём хорошо говорят: ", "") : null;
        var bad = deed is { } db && Esteem.IsBad(db.Kind) ? db.Why : null;
        var op = Of(speaker, subject);
        var skill = subject.Info?.Job?.PrimarySkill?.Identifier is { } id ? (int)subject.GetSkillLevel(id) : 0;
        var stops = Ranks.StopsIn(subject);
        string because;
        if (promote == yes)   // for the promotion, or against the demotion: in his favour
        {
            var options = new List<string>();
            if (good is not null) options.Add(P(TalkCollective.WhyDeedGood, name, good));
            if (op >= 30) options.Add(P(TalkCollective.WhyFriend, name));
            if (skill >= 60) options.Add(P(TalkCollective.WhySkilled, name, skill));
            if (stops >= 3) options.Add(P(TalkCollective.WhyServed, name, stops));
            if (options.Count == 0) options.Add(P(TalkCollective.WhyNothingBad, name));
            because = options[random.Next(options.Count)];
        }
        else                  // against the promotion, or for the demotion
        {
            var options = new List<string>();
            if (bad is not null) options.Add(P(TalkCollective.WhyDeedBad, name, bad));
            if (op <= -15) options.Add(P(TalkCollective.WhyDislike, name));
            if (promote && skill > 0 && skill < 50) options.Add(P(TalkCollective.WhyWeak, name, skill));
            if (promote && stops < 3) options.Add(P(TalkCollective.WhyTooSoon, name));
            if (options.Count == 0) options.Add(P(promote ? TalkCollective.WhyTooSoon : TalkCollective.WhyNoRespect, name));
            because = options[random.Next(options.Count)];
        }
        if (!opener) return because;
        var start = promote ? (yes ? TalkCollective.SayUpYes : TalkCollective.SayUpNo) : (yes ? TalkCollective.SayDownYes : TalkCollective.SayDownNo);
        return $"{Talk.Pick(random, start)} {because}";
    }

    /// <summary>A respected medic: the crew hands him the medicines they carry beyond their own two bandages.</summary>
    private static void MedsToMedic(List<Character> bots)
    {
        var medic = Crew().FirstOrDefault(c => c.HasJob("medicaldoctor") && Able(c) && c.Inventory is not null && Esteem.Respected(c));
        if (medic is null) return;
        var given = 0;
        foreach (var b in bots.Where(b => b != medic && Able(b) && b.Inventory is not null && Near(b, medic, 3000)))
        {
            var meds = b.Inventory.AllItems.Where(i => i.Prefab.Category.HasFlag(MapEntityCategory.Medical) && !b.HasEquippedItem(i) && i.ParentInventory == b.Inventory).ToList();
            foreach (var m in meds.Skip(2).Take(3))
                if (medic.Inventory.TryPutItem(m, medic, CharacterInventory.AnySlot)) given++;
            if (meds.Count > 2) b.Speak($"Доктор {medic.Name}, держите — вам нужнее.", identifier: $"ntcslogistics.medsgift.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 300);
        }
        if (given > 0) log($"коллектив: экипаж отдал врачу {medic.Name} лекарств: {given} (врача уважают)", Color.LightGreen);
    }

    private static readonly HashSet<(ushort, string)> acknowledged = new();

    /// <summary>An order from an authority aboard (+70): the bot answers it at once, the charter way.</summary>
    private static void Acknowledge(List<Character> bots)
    {
        foreach (var b in bots)
            foreach (var o in b.CurrentOrders ?? new List<Order>())
            {
                if (o.OrderGiver is not { IsBot: false } giver || !Esteem.Authority(giver)) continue;
                if (!acknowledged.Add((b.ID, $"{giver.Name}:{o.Identifier}:{o.Option}"))) continue;
                b.Speak(P(TalkCollective.AckAuthority, giver.Name), delay: 1, identifier: $"ntcslogistics.ack.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
            }
        if (acknowledged.Count > 300) acknowledged.Clear();
    }

    // ---------------------------------------------------------------- rites at sea

    private static void SeaRites(Submarine sub, List<Character> bots)
    {
        var free = bots.Where(Morale.Free).ToList();
        // The abyss: the baptism of those who never were down here.
        if (!abyssDone && Moods.AbyssSeen)
        {
            abyssDone = true;
            var novices = bots.Where(b => !baptized.Contains(b.Name)).ToList();
            var vets = bots.Where(b => baptized.Contains(b.Name)).ToList();
            foreach (var b in bots) baptized.Add(b.Name);
            if (novices.Count == 0) return;
            var chair = vets.FirstOrDefault(Able) ?? Captain.Bot() ?? novices[0];
            var script = new List<(Character, string)> { (chair, P(TalkCollective.AbyssBaptism, string.Join(", ", novices.Where(n => n != chair).Select(n => n.Name)))) };
            foreach (var n in novices.Where(n => n != chair && Able(n)).Take(2)) script.Add((n, Talk.Pick(random, TalkCollective.AbyssOath)));
            Morale.Play(script, "крещение бездной", log);
            foreach (var n in novices) Moods.AddStress(n, -10);
            return;
        }
        // A wreck in sight: hats off.
        if (!wreckDone && Submarine.Loaded.FirstOrDefault(s => s.Info?.Type == SubmarineType.Wreck && Vector2.Distance(s.WorldPosition, sub.WorldPosition) < 4000) is { } wreck)
        {
            wreckDone = true;
            var two = (free.Count > 0 ? free : bots.Where(Able).ToList()).OrderBy(_ => random.Next()).Take(2).ToList();
            if (two.Count == 0) return;
            var script = new List<(Character, string)> { (two[0], Talk.Pick(random, TalkCollective.Wreck)) };
            if (two.Count > 1) script.Add((two[1], Talk.Pick(random, TalkCollective.WreckReply)));
            Morale.Play(script, "минута молчания у обломков", log);
            foreach (var b in bots) Moods.AddStress(b, 3);
            return;
        }
        // A new biome: the old hands initiate the new ones.
        if (!biomeDone && Timing.TotalTime - levelStart > 90 && Level.Loaded is { Type: LevelData.LevelType.LocationConnection } level)
        {
            biomeDone = true;
            var key = Moods.BiomeKey();
            if (key.Length == 0) return;
            var name = level.LevelData?.Biome?.DisplayName.Value ?? key;
            HashSet<string> Seen(Character c) => biomes.TryGetValue(c.Name, out var s) ? s : biomes[c.Name] = new();
            var novices = bots.Where(b => !Seen(b).Contains(key)).ToList();
            var vets = bots.Where(b => Seen(b).Contains(key)).ToList();
            foreach (var b in bots) Seen(b).Add(key);
            if (novices.Count == 0) return;
            var chair = vets.Where(Able).OrderBy(_ => random.Next()).FirstOrDefault();
            var script = new List<(Character, string)>();
            if (chair is null)
            {
                var first = novices.Where(Able).OrderBy(_ => random.Next()).FirstOrDefault();
                if (first is null) return;
                script.Add((first, P(TalkCollective.BiomeAllNew, name)));
            }
            else
            {
                script.Add((chair, P(TalkCollective.BiomeInit, name, string.Join(", ", novices.Take(3).Select(n => n.Name)))));
                foreach (var n in novices.Where(Able).Take(2))
                {
                    script.Add((n, Talk.Pick(random, TalkCollective.BiomeInitReply)));
                    Esteem.Adjust(n.Name, chair.Name, 3);
                    Esteem.Adjust(chair.Name, n.Name, 3);
                }
            }
            Morale.Play(script, $"посвящение: {name}", log);
        }
    }

    // ---------------------------------------------------------------- rumours

    private static readonly HashSet<string> RumourKinds = ["murder", "outsider", "attack", "theft", "debt", "drunk", "defy", "wantedtrouble", "impact", "blackout", "stopwork_bad", "missionsfail"];
    private static readonly HashSet<string> ProvingKinds = ["save", "rescue", "monsters", "repair", "fire", "leak", "heal", "pirates"];

    /// <summary>Every deed (from Esteem): a bad one starts a rumour among its witnesses; a brave one in a fight proves a newcomer.</summary>
    internal static void OnDeed(Character subject, float delta, string kind, string why, string? about, Vector2 where)
    {
        if (Newcomer(subject) && delta >= 2 && ProvingKinds.Contains(kind) && Readiness.Current >= Readiness.Grade.Повышенная)
            Accept(subject);
        if (!RumourKinds.Contains(kind) || delta > -2) return;
        // He died of it: the talk of the attack is old news (it went on «чуть не прибил насмерть» about a man already dead).
        if (kind == "murder" && about is not null)
            rumors.RemoveAll(r => r.Subject == subject.Name && r.Kind == "attack" && !r.Lie && r.Why.Contains(about));
        var witnesses = Bots().Where(b => b != subject && Vector2.Distance(b.WorldPosition, where) < 1500).Select(b => b.Name).ToList();
        if (witnesses.Count == 0) return;
        if (rumors.FirstOrDefault(r => r.Subject == subject.Name && r.Kind == kind && !r.Lie) is { } old)
        {
            foreach (var w in witnesses) old.Knows.Add(w);
            return;
        }
        var rumor = new Rumor { Subject = subject.Name, Kind = kind, Why = why, Origin = witnesses[0] };
        foreach (var w in witnesses) rumor.Knows.Add(w);
        rumors.Add(rumor);
        if (rumors.Count > 12) rumors.RemoveAt(0);
    }

    private static void Rumours(List<Character> bots, bool atStop, float step)
    {
        rumorTimer -= step;
        if (rumorTimer > 0 || Morale.Busy) return;
        rumorTimer = atStop ? 20 + random.Next(20) : 35 + random.Next(35);
        // A grudge invents one.
        if (random.NextDouble() < 0.12
            && bots.Where(b => Able(b) && Morale.Free(b)).SelectMany(b => Crew().Where(s => s != b && Of(b, s) <= -35).Select(s => (b, s)))
                   .OrderBy(_ => random.Next()).FirstOrDefault() is { b: not null } lie
            && !rumors.Any(r => r.Subject == lie.s.Name && r.Lie))
        {
            var r = new Rumor { Subject = lie.s.Name, Kind = "lie", Why = Talk.Pick(random, TalkCollective.LieDeeds), Origin = lie.b.Name, Lie = true, Level = 1 };
            r.Knows.Add(lie.b.Name);
            rumors.Add(r);
            log($"коллектив: {lie.b.Name} выдумал слух про {lie.s.Name} — «{r.Why}»", Color.Orange);
        }
        var free = bots.Where(b => Able(b) && Morale.Free(b)).ToList();
        foreach (var r in rumors.OrderBy(_ => random.Next()).ToList())
        {
            var teller = free.Where(f => r.Knows.Contains(f.Name) && !r.Doubt.Contains(f.Name) && f.Name != r.Subject).OrderBy(_ => random.Next()).FirstOrDefault();
            if (teller is null) continue;
            var listener = free.Where(f => f != teller && f.Name != r.Subject && !r.Knows.Contains(f.Name) && Near(f, teller)).OrderBy(_ => random.Next()).FirstOrDefault();
            if (listener is null) continue;
            Tell(r, teller, listener);
            return;
        }
    }

    private static void Tell(Rumor r, Character teller, Character listener)
    {
        var script = new List<(Character, string)> { (teller, RumourLine(r)) };
        // A friend of his — or a man the whole crew respects: hard to believe.
        var friendly = Esteem.Of(listener.Name, r.Subject) >= 40 || Crew().FirstOrDefault(c => c.Name == r.Subject) is { } subj && Esteem.Respected(subj);
        string outcome;
        r.Told++;
        if (r.Lie && friendly && random.NextDouble() < 0.5)
        {
            // Exposed: the lie falls on the liar.
            script.Add((listener, P(TalkCollective.Expose, r.Subject)));
            script.Add((teller, P(TalkCollective.Excuse, r.Origin)));
            rumors.Remove(r);
            foreach (var k in r.Knows.Append(listener.Name).Where(k => k != r.Origin)) Esteem.Lean(k, r.Origin, -6);
            if (Crew().FirstOrDefault(c => c.Name == r.Origin) is { } liar) Escalate(listener, liar, 1);
            outcome = $"ложь раскрыта — виноват {r.Origin}";
        }
        else if (friendly && random.NextDouble() < 0.7)
        {
            script.Add((listener, P(TalkCollective.Defend, r.Subject)));
            r.Knows.Add(listener.Name);
            r.Doubt.Add(listener.Name);
            outcome = "не поверил";
        }
        else
        {
            script.Add((listener, P(TalkCollective.Believe, r.Subject)));
            r.Knows.Add(listener.Name);
            var hit = (2 + 2.5f * r.Level) * (r.Lie ? 1.2f : 1f);
            Esteem.Lean(listener.Name, r.Subject, -hit);
            if (random.NextDouble() < 0.45 && r.Level < 3) r.Level++;
            outcome = $"поверил (−{hit:0.#})";
        }
        // The man himself overhears it.
        if (Crew().FirstOrDefault(c => c.Name == r.Subject) is { IsBot: true } subject && Able(subject) && Near(subject, teller, 400))
        {
            script.Add((subject, P(TalkCollective.Overheard, teller.Name)));
            Esteem.Adjust(subject.Name, teller.Name, -8);
            Escalate(subject, teller, 1);
            outcome += $"; {subject.Name} услышал и вспылил";
        }
        Morale.Play(script, $"слух про {r.Subject} (ступень {r.Level}{(r.Lie ? ", выдумка" : "")}) — {outcome}", log);
    }

    private static string RumourLine(Rumor r)
    {
        var group = r.Kind switch
        {
            "lie" => "lie",
            "murder" or "outsider" => "murder",
            "attack" or "wantedtrouble" => "attack",
            "theft" or "debt" => "theft",
            "drunk" => "drunk",
            "defy" => "defy",
            _ => "work",
        };
        if (group == "lie") return P(TalkCollective.RumourLie[Math.Min(r.Level, 3)], r.Subject, r.Why);
        return P(TalkCollective.Rumour[group][Math.Min(r.Level, 3)], r.Subject, r.Why);
    }

    // ---------------------------------------------------------------- quarrels

    /// <summary>Raises the quarrel of <paramref name="a"/> against <paramref name="b"/> (from a meeting, a rumour, a remark).</summary>
    private static void Escalate(Character a, Character b, int by)
    {
        if (!a.IsBot) return;
        var key = (a.Name, b.Name);
        quarrels[key] = Math.Min(3, quarrels.GetValueOrDefault(key) + by);
    }

    private static void Quarrels(List<Character> bots, bool atStop, float step)
    {
        quarrelTimer -= step;
        if (quarrelTimer > 0 || Morale.Busy) return;
        quarrelTimer = atStop ? 45 + random.Next(45) : 90 + random.Next(90);
        var free = bots.Where(b => Able(b) && Morale.Free(b)).ToList();
        var pair = free.SelectMany(a => Crew().Where(b => b != a && Able(b) && Near(a, b) && Of(a, b) <= -25).Select(b => (a, b)))
            .OrderBy(p => Of(p.a, p.b) + random.Next(30)).FirstOrDefault();
        if (pair.a is null) return;
        var (x, y) = pair;
        var key = (x.Name, y.Name);
        var stage = quarrels.GetValueOrDefault(key);
        // Peace, if someone close to both is about (or the captain).
        if (stage >= 1)
        {
            var m = free.FirstOrDefault(f => f != x && f != y && Of(f, x) >= 25 && Of(f, y) >= 25)
                    ?? (Captain.Bot() is { } cap && cap != x && cap != y && Able(cap) && Near(cap, x, 1200) && random.NextDouble() < 0.5 ? cap : null);
            if (m is not null && random.NextDouble() < 0.35)
            {
                var peace = new List<(Character, string)> { (m, P(TalkCollective.Mediate, x.Name, y.Name)), (x, P(TalkCollective.MakePeace, y.Name)) };
                if (y.IsBot) peace.Add((y, P(TalkCollective.MakePeaceReply, x.Name)));
                Morale.Play(peace, $"примирение: {m.Name} мирит {x.Name} и {y.Name}", log);
                quarrels.Remove(key);
                quarrels.Remove((y.Name, x.Name));
                Esteem.Adjust(x.Name, y.Name, 12);
                if (y.IsBot) Esteem.Adjust(y.Name, x.Name, 12);
                return;
            }
        }
        var chance = Math.Clamp((-Of(x, y) - 20) / 80f, 0.15f, 0.9f);
        if (random.NextDouble() > chance) return;
        // Players are never knifed over a quarrel: with them it stops at refusing to work together.
        var next = Math.Min(y.IsBot ? 4 : 3, stage + 1);
        var script = new List<(Character, string)>();
        switch (next)
        {
            case 1:
                script.Add((x, P(TalkCollective.Remark, y.Name, Esteem.DeedOf(y.Name) ?? "")));
                if (y.IsBot) script.Add((y, P(TalkCollective.RemarkReply, x.Name)));
                break;
            case 2:
                script.Add((x, P(TalkCollective.Row, y.Name)));
                if (y.IsBot) script.Add((y, P(TalkCollective.RowBack, x.Name)));
                script.Add((x, P(TalkCollective.Row2, y.Name)));
                if (y.IsBot) script.Add((y, P(TalkCollective.RowBack2, x.Name)));
                Esteem.Adjust(x.Name, y.Name, -3);
                if (y.IsBot) Esteem.Adjust(y.Name, x.Name, -3);
                break;
            case 3:
                script.Add((x, P(TalkCollective.Refuse, y.Name)));
                break;
            default:
                script.Add((x, P(TalkCollective.LastStraw, y.Name)));
                break;
        }
        quarrels[key] = next;
        Morale.Play(script, $"ссора {x.Name} → {y.Name}: ступень {next} ({Of(x, y):0})", log);
        if (next == 4 && !Esteem.Fight(x, y, log)) quarrels[key] = 3;
        else if (next == 4) quarrels[key] = 2;   // the fight vented it
    }

    /// <summary>Stage 3: he will not stay in one room with that man — walks out when he comes in.</summary>
    private static void Avoid(List<Character> bots)
    {
        foreach (var ((a, b), stage) in quarrels)
        {
            if (stage < 3) continue;
            var x = bots.FirstOrDefault(c => c.Name == a);
            var y = Crew().FirstOrDefault(c => c.Name == b);
            if (x is null || y is null || !Able(x) || !Morale.Free(x) || x.CurrentHull is null || x.CurrentHull != y.CurrentHull) continue;
            if (avoidedAt.TryGetValue(x.ID, out var at) && Timing.TotalTime - at < 60) continue;
            avoidedAt[x.ID] = Timing.TotalTime;
            var away = Hull.HullList.Where(h => h.Submarine == x.Submarine && h != x.CurrentHull && h.WaterPercentage < 30 && h.Volume > 0)
                .OrderBy(_ => random.Next()).FirstOrDefault();
            if (away is null || x.AIController is not HumanAIController ai) continue;
            if (random.NextDouble() < 0.5)
                x.Speak(P(TalkCollective.WalkOut, y.Name), identifier: $"ntcslogistics.walkout.{x.ID}".ToIdentifier(), minDurationBetweenSimilar: 90);
            ai.ObjectiveManager.AddObjective(new GatherObjective(x, ai.ObjectiveManager, away, null, priority: 16, maxTime: 40));
        }
    }

    // ---------------------------------------------------------------- friends

    private static IEnumerable<Character> FriendsOf(Character a) =>
        Crew().Where(f => f != a && Of(a, f) >= 40 && (!f.IsBot || Of(f, a) >= 40));

    private static void FriendsInTrouble(List<Character> bots)
    {
        foreach (var id in worriedFor.ToList())
            if (Entity.FindEntityByID(id) is not Character { IsIncapacitated: true, IsDead: false }) worriedFor.Remove(id);
        foreach (var down in Crew().Where(c => c.IsIncapacitated && !worriedFor.Contains(c.ID)).ToList())
        {
            var friend = bots.Where(b => b != down && Able(b) && Of(b, down) >= 40 && b.Submarine == down.Submarine)
                .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, down.WorldPosition)).FirstOrDefault();
            if (friend?.AIController is not HumanAIController ai) continue;
            worriedFor.Add(down.ID);
            friend.Speak(P(TalkCollective.FriendDown, down.Name), identifier: $"ntcslogistics.frienddown.{friend.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            ai.ObjectiveManager.AddObjective(new GatherObjective(friend, ai.ObjectiveManager, null, down, priority: 45, maxTime: 60));
            log($"коллектив: {friend.Name} бежит к другу {down.Name}", null);
        }
    }

    private static void Friends(List<Character> bots, float step)
    {
        friendTimer -= step;
        if (friendTimer > 0) return;
        friendTimer = 50 + random.Next(40);
        foreach (var a in bots.Where(b => Able(b) && Morale.Free(b)).OrderBy(_ => random.Next()))
        {
            var f = FriendsOf(a).Where(f => Able(f) && f.Submarine == a.Submarine && f.CurrentHull != a.CurrentHull).OrderBy(_ => random.Next()).FirstOrDefault();
            if (f is null || a.AIController is not HumanAIController ai) continue;
            var obj = new GatherObjective(a, ai.ObjectiveManager, null, f, priority: 18, maxTime: 70);
            obj.OnArrive = () =>
            {
                if (Morale.Busy || !Able(f)) return;
                var script = new List<(Character, string)> { (a, P(TalkCollective.FriendHello, f.Name)) };
                if (f.IsBot && Morale.Free(f)) script.Add((f, P(TalkCollective.FriendReply, a.Name)));
                Morale.Play(script, $"друзья: {a.Name} заглянул к {f.Name}", log);
                var pairKey = a.Name + "|" + f.Name;
                if (bonded.GetValueOrDefault(pairKey) < 3)
                {
                    bonded[pairKey] = bonded.GetValueOrDefault(pairKey) + 1;
                    Esteem.Adjust(a.Name, f.Name, 1);
                    if (f.IsBot) Esteem.Adjust(f.Name, a.Name, 1);
                }
                obj.ReleaseAt(Timing.TotalTime + 20);
            };
            ai.ObjectiveManager.AddObjective(obj);
            return;
        }
    }

    // ---------------------------------------------------------------- mentors

    private static Identifier? Primary(Character c) => c.Info?.Job?.PrimarySkill?.Identifier;

    private static void Mentors(List<Character> bots, bool atStop, float step)
    {
        mentorTimer -= step;
        if (mentorTimer > 0) return;
        mentorTimer = atStop ? 60 + random.Next(60) : 150 + random.Next(120);
        var free = bots.Where(b => Able(b) && Morale.Free(b)).ToList();
        foreach (var m in free.OrderBy(_ => random.Next()))
        {
            if (Primary(m) is not { } skill) continue;
            var mine = m.GetSkillLevel(skill);
            // The Устав: a Старший краснофлотец and higher may teach.
            if (mine < 55 || Ranks.Of(m) < Ranks.Teacher) continue;
            var s = free.Where(o => o != m && Primary(o) == skill && o.GetSkillLevel(skill) <= mine - 20 && o.Submarine == m.Submarine
                    && !mentoredThisStop.Contains((m.Name, o.Name)) && Of(m, o) > -20)
                .OrderBy(o => o.GetSkillLevel(skill)).FirstOrDefault();
            if (s is null || m.AIController is not HumanAIController ai) continue;
            mentoredThisStop.Add((m.Name, s.Name));
            var obj = new GatherObjective(m, ai.ObjectiveManager, null, s, priority: 20, maxTime: 80);
            obj.OnArrive = () =>
            {
                if (Morale.Busy || !Able(s)) return;
                var job = m.Info?.Job?.Prefab.Identifier.Value ?? "";
                var tips = TalkCollective.Tips.TryGetValue(job, out var t) ? t : TalkCollective.Tips[""];
                var script = new List<(Character, string)>
                {
                    (m, P(TalkCollective.MentorOpen, s.Name)),
                    (m, Talk.Pick(random, tips)),
                    (s, Talk.Pick(random, TalkCollective.MentorReply)),
                };
                Morale.Play(script, $"наставник: {m.Name} учит {s.Name} ({skill})", log);
                var gain = 0.6f + (float)random.NextDouble() * 0.6f;
                s.Info?.IncreaseSkillLevel(skill, gain);
                Esteem.Adjust(m.Name, s.Name, 3);
                Esteem.Adjust(s.Name, m.Name, 3);
                obj.ReleaseAt(Timing.TotalTime + 25);
            };
            ai.ObjectiveManager.AddObjective(obj);
            return;
        }
    }

    // ---------------------------------------------------------------- barter between bots, pilfering

    private static float swapTimer = 120, pilferTimer = 30;
    private static readonly HashSet<string> pilferedThisStop = new();

    private static float staleTimer = 60, proposeTimer = 200;

    /// <summary>Goods kept three rounds unused: a medicine goes to the medic, anything else into the deconstructor.</summary>
    private static void Stale(float step)
    {
        staleTimer -= step;
        if (staleTimer > 0) return;
        staleTimer = 60;
        if (Barter.Stale() is not var (bot, item) || bot.AIController is not HumanAIController ai) return;
        if (Barter.Medical(item) && Crew().FirstOrDefault(c => c.HasJob("medicaldoctor") && c != bot && Able(c) && c.Inventory is not null) is { } medic)
        {
            var obj = new GatherObjective(bot, ai.ObjectiveManager, null, medic, priority: 15, maxTime: 90);
            obj.OnArrive = () =>
            {
                if (item.Removed || item.GetRootInventoryOwner() != bot) return;
                if (medic.Inventory.TryPutItem(item, medic, CharacterInventory.AnySlot))
                {
                    bot.Speak($"Доктор {medic.Name}, держите «{item.Name}» — у меня без дела лежит.", identifier: $"ntcslogistics.tomedic.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
                    log($"мена: {bot.Name} сдал медику «{item.Name}» — три рейса без дела", null);
                }
                obj.ReleaseAt(Timing.TotalTime + 5);
            };
            ai.ObjectiveManager.AddObjective(obj);
            return;
        }
        if (Item.ItemList.FirstOrDefault(i => i.Submarine == Submarine.MainSub && i.GetComponent<Barotrauma.Items.Components.Deconstructor>() is not null) is not { } machine) return;
        var go = new GatherObjective(bot, ai.ObjectiveManager, machine.CurrentHull, null, priority: 15, maxTime: 90);
        go.OnArrive = () =>
        {
            var dec = machine.GetComponent<Barotrauma.Items.Components.Deconstructor>();
            if (item.Removed || item.GetRootInventoryOwner() != bot || dec?.InputContainer?.Inventory is not { } input) return;
            if (input.TryPutItem(item, bot))
            {
                dec.SetActive(true, bot, createNetworkEvent: true);
                bot.Speak($"«{item.Name}» три рейса без дела валяется — на разбор.", identifier: $"ntcslogistics.todecon.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
                log($"мена: {bot.Name} отправил «{item.Name}» в деконструктор — три рейса без дела", null);
            }
            go.ReleaseAt(Timing.TotalTime + 5);
        };
        ai.ObjectiveManager.AddObjective(go);
    }

    /// <summary>Now and then a bot walks up to a player and offers a swap; he waits 15 s for something in his inventory.</summary>
    private static void Propose(List<Character> bots, float step)
    {
        proposeTimer -= step;
        if (proposeTimer > 0) return;
        proposeTimer = 120 + random.Next(120);
        foreach (var b in bots.Where(b => Able(b) && Aboard(b) && Morale.Free(b)).OrderBy(_ => random.Next()))
            if (Barter.Offerable(b) is { } item && OfferToPlayer(b, item)) return;
    }

    /// <summary>On our own sub: stolen things are traded there, not under the noses of the outpost's people.</summary>
    private static bool Aboard(Character c) => c.Submarine is not null && c.Submarine == Submarine.MainSub;

    /// <summary>When each player was last offered something: two bots do not queue up to one man (45 s apart).</summary>
    private static readonly Dictionary<ushort, double> offeredAt = new();

    /// <summary>Sends him to a player aboard with an offer; false when there is nobody to offer it to now.</summary>
    private static bool OfferToPlayer(Character b, Item item)
    {
        if (b.AIController is not HumanAIController ai) return false;
        // Nobody walks up to a man who has just been shooting the crew (it happened: a swap offered to the gunman mid-massacre).
        var p = Crew().Where(p => !p.IsBot && Able(p) && Aboard(p) && Of(b, p) > -10 && !Security.Violent(p)
                && (!offeredAt.TryGetValue(p.ID, out var at) || Timing.TotalTime - at > 45))
            .OrderBy(_ => random.Next()).FirstOrDefault();
        if (p is null) return false;
        offeredAt[p.ID] = Timing.TotalTime;
        var obj = new GatherObjective(b, ai.ObjectiveManager, null, p, priority: 16, maxTime: 60);
        obj.OnArrive = () =>
        {
            if (item.Removed || item.GetRootInventoryOwner() != b || Security.Violent(p) || p.IsIncapacitated) return;
            Barter.Propose(b, p, item);
            obj.ReleaseAt(Timing.TotalTime + 17);   // stands by while he waits
        };
        ai.ObjectiveManager.AddObjective(obj);
        return true;
    }

    // ---- what was just taken: straight aboard, and there offered

    private sealed class Haul
    {
        public Character Bot = null!;
        public Item Item = null!;
        public double Until;
        public int Tries;
        public GatherObjective? Walk;
    }

    private static readonly List<Haul> haul = new();

    /// <summary>He has just taken this at the outpost: he brings it aboard at once and offers it there.</summary>
    internal static void CarryHome(Character bot, Item item) => haul.Add(new Haul { Bot = bot, Item = item, Until = Timing.TotalTime + 600 });

    private static void Hauls(List<Character> bots)
    {
        for (var i = haul.Count - 1; i >= 0; i--)
        {
            var h = haul[i];
            var b = h.Bot;
            // Taken off him (a search, a swap), dead, or ten minutes gone: from here on it is ordinary trade goods.
            if (b.IsDead || b.Removed || h.Item.Removed || h.Item.GetRootInventoryOwner() != b || Timing.TotalTime > h.Until) { haul.RemoveAt(i); continue; }
            if (!Able(b) || b.AIController is not HumanAIController ai) continue;
            if (h.Walk is { } w && !w.Abandon && !w.IsCompleted && ai.ObjectiveManager.Objectives.Contains(w)) continue;   // on his way
            if (!Aboard(b))
            {
                if (h.Tries >= 4 || Submarine.MainSub is not { } sub) { haul.RemoveAt(i); continue; }
                // To the room where one of the players is, else to the hall.
                var room = h.Tries == 0 ? Crew().Where(p => !p.IsBot && Able(p) && Aboard(p) && p.CurrentHull is not null).Select(p => p.CurrentHull).FirstOrDefault() : null;
                room ??= MeetingHall(sub);
                if (room is null) { haul.RemoveAt(i); continue; }
                h.Tries++;
                var walk = new GatherObjective(b, ai.ObjectiveManager, room, null, priority: 18, maxTime: 150);
                walk.OnArrive = walk.Finish;
                h.Walk = walk;
                ai.ObjectiveManager.AddObjective(walk);
                if (h.Tries == 1) log($"мена: {b.Name} несёт «{h.Item.Name}» на подлодку", null);
                continue;
            }
            if (!Morale.Free(b)) continue;
            if (OfferToPlayer(b, h.Item)) { haul.RemoveAt(i); continue; }
            // No player at hand: one of ours who has something to give in return.
            if (bots.FirstOrDefault(o => o != b && Able(o) && Aboard(o) && Morale.Free(o) && Barter.HasLoot(o) && Of(b, o) > -10) is not { } mate) continue;
            var go = new GatherObjective(b, ai.ObjectiveManager, null, mate, priority: 16, maxTime: 60);
            go.OnArrive = () => { Barter.Swap(b, mate); go.ReleaseAt(Timing.TotalTime + 6); };
            ai.ObjectiveManager.AddObjective(go);
            haul.RemoveAt(i);
        }
    }

    private static void Swaps(List<Character> bots, bool atStop, float step)
    {
        Stale(step);
        Hauls(bots);
        Propose(bots, step);
        swapTimer -= step;
        if (swapTimer > 0 || Morale.Busy) return;
        swapTimer = atStop ? 70 + random.Next(60) : 150 + random.Next(120);
        var free = bots.Where(b => Able(b) && Aboard(b) && Morale.Free(b)).ToList();
        foreach (var a in free.OrderBy(_ => random.Next()))
        {
            var b = free.Where(o => o != a && Near(o, a, 500)).OrderBy(_ => random.Next()).FirstOrDefault();
            if (b is not null && Barter.Swap(a, b)) return;
        }
    }

    /// <summary>At a stop, now and then one bot (one at a time, each at most once a stop) quietly takes something small from the outpost.</summary>
    private static void Pilfer(List<Character> bots, float step)
    {
        pilferTimer -= step;
        if (pilferTimer > 0) return;
        if (Captain.SecondsToDepart is < 400) return;   // the meeting and the way back: no time left to carry it aboard
        pilferTimer = 40 + random.Next(40);
        if (bots.Any(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is PilferObjective))) return;
        var thief = bots.Where(b => Able(b) && Morale.Free(b) && !pilferedThisStop.Contains(b.Name) && b.Inventory is not null && Barter.Willing(b))
            .OrderBy(_ => random.Next()).FirstOrDefault();
        if (thief is null || random.NextDouble() > 0.35) return;
        pilferedThisStop.Add(thief.Name);
        if (Barter.Loot(thief) is not { } item || thief.AIController is not HumanAIController ai) return;
        ai.ObjectiveManager.AddObjective(new PilferObjective(thief, ai.ObjectiveManager, item));
    }

    // ---------------------------------------------------------------- newcomers

    private static void Hazing(List<Character> bots, bool atStop, float step)
    {
        hazeTimer -= step;
        if (hazeTimer > 0 || Morale.Busy) return;
        hazeTimer = atStop ? 60 + random.Next(60) : 180 + random.Next(120);
        var free = bots.Where(b => Able(b) && Morale.Free(b)).ToList();
        var n = free.Where(Newcomer).OrderBy(_ => random.Next()).FirstOrDefault();
        if (n is null) return;
        var v = free.Where(f => f != n && !Newcomer(f) && Near(f, n)).OrderBy(_ => random.Next()).FirstOrDefault();
        if (v is null) return;
        var script = new List<(Character, string)> { (v, P(TalkCollective.Haze, n.Name)), (n, Talk.Pick(random, TalkCollective.HazeReply)) };
        if (free.FirstOrDefault(f => f != n && f != v && !Newcomer(f) && Near(f, n)) is { } third) script.Add((third, Talk.Pick(random, TalkCollective.HazeThird)));
        Morale.Play(script, $"новичок: {v.Name} подкалывает {n.Name}", log);
    }

    private static void Accept(Character n)
    {
        if (!accepted.Add(n.Name)) return;
        var v = Bots().Where(b => b != n && !Newcomer(b) && Able(b)).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, n.WorldPosition)).FirstOrDefault();
        v?.Speak(P(TalkCollective.Accept, n.Name), delay: 2, identifier: $"ntcslogistics.accept.{v.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        foreach (var b in Bots().Where(b => b != n)) Esteem.Adjust(b.Name, n.Name, 6);
        log($"коллектив: {n.Name} проявил себя в бою — принят своим", Color.LightGreen);
    }

    // ---------------------------------------------------------------- console, save

    internal static IEnumerable<string> Describe()
    {
        var crew = Crew().ToList();
        yield return "коллектив:";
        var fresh = crew.Where(Newcomer).Select(c => $"{c.Name} ({Served(c)} ст.)").ToList();
        if (fresh.Count > 0) yield return "  новички: " + string.Join(", ", fresh);
        var friends = crew.Where(c => c.IsBot).SelectMany(a => FriendsOf(a).Where(f => string.CompareOrdinal(a.Name, f.Name) < 0).Select(f => $"{a.Name} и {f.Name}")).ToList();
        if (friends.Count > 0) yield return "  дружат: " + string.Join("; ", friends);
        foreach (var ((a, b), s) in quarrels) yield return $"  ссора: {a} → {b}, ступень {s} ({Esteem.Of(a, b):0})";
        foreach (var r in rumors) yield return $"  слух про {r.Subject}: «{r.Why}», ступень {r.Level}{(r.Lie ? $", выдумал {r.Origin}" : "")}, знают {r.Knows.Count}, пересказан {r.Told} раз";
    }

    internal static void Save(XElement root)
    {
        var el = new XElement("collective");
        foreach (var (n, s) in served) el.Add(new XElement("served", new XAttribute("name", n), new XAttribute("stops", s)));
        el.Add(new XElement("accepted", string.Join("|", accepted)));
        el.Add(new XElement("baptized", string.Join("|", baptized)));
        el.Add(new XElement("mourned", string.Join("|", mourned)));
        el.Add(new XElement("congratulated", string.Join("|", congratulated)));
        foreach (var (n, set) in biomes) el.Add(new XElement("biomes", new XAttribute("name", n), string.Join("|", set)));
        foreach (var ((a, b), s) in quarrels) el.Add(new XElement("quarrel", new XAttribute("a", a), new XAttribute("b", b), new XAttribute("stage", s)));
        foreach (var r in rumors)
            el.Add(new XElement("rumor", new XAttribute("subject", r.Subject), new XAttribute("kind", r.Kind), new XAttribute("why", r.Why),
                new XAttribute("origin", r.Origin), new XAttribute("level", r.Level), new XAttribute("told", r.Told), new XAttribute("stops", r.Stops),
                new XAttribute("lie", r.Lie), new XAttribute("knows", string.Join("|", r.Knows)), new XAttribute("doubt", string.Join("|", r.Doubt))));
        root.Add(el);
    }

    internal static void Load(XElement? root)
    {
        served.Clear(); accepted.Clear(); baptized.Clear(); mourned.Clear(); congratulated.Clear(); biomes.Clear(); quarrels.Clear(); rumors.Clear();
        if (root?.Element("collective") is not { } el) return;
        static IEnumerable<string> Split(string? s) => (s ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        foreach (var s in el.Elements("served")) served[(string?)s.Attribute("name") ?? ""] = (int?)s.Attribute("stops") ?? 0;
        foreach (var n in Split(el.Element("accepted")?.Value)) accepted.Add(n);
        foreach (var n in Split(el.Element("baptized")?.Value)) baptized.Add(n);
        foreach (var n in Split(el.Element("mourned")?.Value)) mourned.Add(n);
        foreach (var n in Split(el.Element("congratulated")?.Value)) congratulated.Add(n);
        foreach (var b in el.Elements("biomes")) biomes[(string?)b.Attribute("name") ?? ""] = Split(b.Value).ToHashSet();
        foreach (var q in el.Elements("quarrel")) quarrels[((string?)q.Attribute("a") ?? "", (string?)q.Attribute("b") ?? "")] = (int?)q.Attribute("stage") ?? 0;
        foreach (var x in el.Elements("rumor"))
        {
            var r = new Rumor
            {
                Subject = (string?)x.Attribute("subject") ?? "", Kind = (string?)x.Attribute("kind") ?? "", Why = (string?)x.Attribute("why") ?? "",
                Origin = (string?)x.Attribute("origin") ?? "", Level = (int?)x.Attribute("level") ?? 0, Told = (int?)x.Attribute("told") ?? 0,
                Stops = (int?)x.Attribute("stops") ?? 0, Lie = (bool?)x.Attribute("lie") ?? false,
            };
            foreach (var k in Split((string?)x.Attribute("knows"))) r.Knows.Add(k);
            foreach (var k in Split((string?)x.Attribute("doubt"))) r.Doubt.Add(k);
            rumors.Add(r);
        }
    }
}

/// <summary>
/// Go to a room (or to a person) and stay there: for a rite, a meeting, a visit to a friend, walking out on a rival, running to a
/// friend who is down. Low priority except for the last: real work comes first. Valid in any sub (at a stop people are in the outpost).
/// </summary>
internal sealed class GatherObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics gather".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Hull? place;
    private readonly Character? target;
    private readonly float priority, maxTime;
    private AIObjectiveGoTo? walk;
    private float elapsed;
    private double releaseAt = double.MaxValue;
    private bool arrived;
    internal Action? OnArrive;

    internal GatherObjective(Character character, AIObjectiveManager manager, Hull? place, Character? target, float priority, float maxTime)
        : base(character, manager, priorityModifier: 1)
    {
        this.place = place;
        this.target = target;
        this.priority = priority;
        this.maxTime = maxTime;
    }

    internal void ReleaseAt(double at) => releaseAt = Math.Min(releaseAt, at);
    internal void Finish() { IsCompleted = true; if (Sit) Seats.Release(character); }
    /// <summary>Sit down in the room (a meeting): a free chair, stool, bench there.</summary>
    internal bool Sit;
    private float seatRetry;
    private AIObjectiveGoTo? toSeat;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : priority;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target is { } t && (t.IsDead || t.Removed)) IsCompleted = true;
        if (Timing.TotalTime >= releaseAt) IsCompleted = true;
        if (IsCompleted && Sit) Seats.Release(character);
        return IsCompleted;
    }

    private bool There => place is not null ? character.CurrentHull == place
        : target is not null && target.CurrentHull == character.CurrentHull && Vector2.Distance(character.WorldPosition, target.WorldPosition) < 200;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > maxTime) { IsCompleted = true; return; }
        if (There)
        {
            if (walk is not null) RemoveSubObjective(ref walk);
            if (!arrived)
            {
                arrived = true;
                try { OnArrive?.Invoke(); } catch { /* a rite failing must not break the bot */ }
                if (OnArrive is not null && releaseAt == double.MaxValue) releaseAt = Timing.TotalTime + 20;
            }
            if (Sit && place is not null) TakeSeat(deltaTime);
            return;
        }
        if (subObjectives.Any()) return;
        ISpatialEntity? goal = place is not null ? place : target;
        if (goal is null) { Abandon = true; return; }
        TryAddSubObjective(ref walk,
            constructor: () => new AIObjectiveGoTo(goal, character, objectiveManager) { CloseEnough = place is not null ? 60 : 150 },
            onCompleted: () => RemoveSubObjective(ref walk),
            onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
    }

    /// <summary>To a free seat in the room and onto it (as the cabin does); none left — he stands. Every 3 s while not seated.</summary>
    private void TakeSeat(float deltaTime)
    {
        if (Seats.Sitting(character)) return;
        if (subObjectives.Any()) return;
        seatRetry -= deltaTime;
        if (seatRetry > 0) return;
        seatRetry = 3;
        var seat = Item.ItemList.Where(i => !i.Removed && i.CurrentHull == place && Collective.IsMeetingSeat(i)
                && !Character.CharacterList.Any(c => c != character && c.IsAnySelectedItem(i)))
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (seat is null) { character.AIController.SteeringManager.Reset(); return; }
        if (Vector2.Distance(character.WorldPosition, seat.WorldPosition) > 80)
        {
            TryAddSubObjective(ref toSeat, constructor: () => new AIObjectiveGoTo(seat, character, objectiveManager) { CloseEnough = 50 },
                onCompleted: () => RemoveSubObjective(ref toSeat), onAbandon: () => RemoveSubObjective(ref toSeat));
            return;
        }
        seat.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    public override void OnDeselected()
    {
        if (Sit) Seats.Release(character);
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
        toSeat = null;
    }
}
