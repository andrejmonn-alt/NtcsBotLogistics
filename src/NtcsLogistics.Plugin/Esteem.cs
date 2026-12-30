using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// What the crew thinks of each of us — players and bots alike. Every bot holds his own opinion of every crewmate (−100…100).
///
/// Deeds, during the crossing: pulling a man back from collapse (+6) or out of the sea (+10), monsters killed (+2, up to +12 a
/// round), devices repaired to full (+1, up to +10), missions done by the captain (+5 each, −4 for a failed one); a blow at a
/// crewmate (−5, up to −30), killing one (−35), a crewmate dead through someone's failure (drowned or crushed — the helmsman and
/// the mechanics −4; killed by monsters — security −5; burned — the engineers −4; of wounds or disease — the medics −6; and the
/// captain −3 for any death aboard), impacts (the helmsman −3), blackout (the engineers −2 a minute, up to −12), devices left
/// broken at a stop (−1 each to the trade); a stop with nothing broken, no impact, no death: +2 to that trade.
/// A witness (within ~15 m) feels a deed in full, the rest hear of it (30%). Nothing is felt at once: deeds pile up and at each
/// outpost stop each opinion moves by at most 10 points; the rest carries over to the next stops. Talk spreads rumours: a
/// sailor's opinion leans by up to 3 points towards what he is told.
/// A person's standing is the average of the bots' opinions.
/// Very low standing (−60 or worse, at least three bots asked): the crew strikes and demands he be struck off and handed to
/// medicine; the captain (or, without a captain bot, security) has him sentenced — if it is the captain, the crew kills him.
/// While on strike the bots (but security and medics) stop work and the sub does not leave.
/// Two bots who loathe each other (−70) may, rarely (once a round at most), come to blows — with a knife or a gun.
/// </summary>
internal static class Esteem
{
    private static readonly Dictionary<string, Dictionary<string, float>> opinion = new(), pending = new();
    private static readonly Dictionary<string, (string Why, string Kind, string? About)> lastDeed = new();   // subject → his latest notable deed
    private static readonly Dictionary<(string, string), float> roundCap = new(); // (subject, kind) → total this round
    internal static readonly List<(string Victim, string? Culprit, string Why)> Deaths = new();
    private static readonly HashSet<ushort> deathsSeen = new(), kills = new();
    private static readonly Dictionary<Item, Character?> broken = new();
    private static readonly HashSet<Hull> burning = new();
    private static readonly HashSet<Gap> leaking = new();
    private static readonly Dictionary<ushort, (Character? Carer, double Since)> ill = new();
    private static readonly Dictionary<ushort, float> playing = new();
    private static readonly HashSet<(ushort, ushort)> carried = new(), pulledOut = new();
    private static readonly Dictionary<(ushort, ushort), double> blows = new();
    private static readonly Random random = new();
    private static int savesSeen;
    private static bool fought, docked;
    private static float timer;
    internal static string? StrikeTarget { get; private set; }
    private static double strikeSince;
    private static Action<string, Color?> log = (_, _) => { };

    private static IEnumerable<Character> Bots() => Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew());

    private static Dictionary<string, float> Map(Dictionary<string, Dictionary<string, float>> d, string who) =>
        d.TryGetValue(who, out var m) ? m : d[who] = new();

    static Esteem() => NtcsBotAi.RoundCoordinator.Ended += OnTreated;

    /// <summary>
    /// A medic finished with a patient: +1 for treating him (wounds dressed, bones set — up to +5 a round), +2 for a surgery carried
    /// out (up to +10). A session that found nothing to do, or a medic tending himself, earns nothing.
    /// </summary>
    private static void OnTreated(int medicId, int patientId, NtcsBotAi.SessionOutcome outcome)
    {
        if (outcome.Kind != NtcsBotAi.OutcomeKind.Completed || medicId == patientId || !Logistics.RunsAi) return;
        if (Entity.FindEntityByID((ushort)medicId) is not Character medic || Entity.FindEntityByID((ushort)patientId) is not Character patient) return;
        if (!medic.IsOurCrew() || !patient.IsOurCrew() || patient.IsDead) return;
        Addict.Tended(patient);
        if (outcome.Reason.StartsWith("surgery completed")) Awards.Operated(medic, outcome.Reason[(outcome.Reason.IndexOf(':') + 1)..].Trim());
        if (outcome.Reason.StartsWith("surgery completed"))
            Deed(medic, 2, "surgery", $"прооперировал {patient.Name}", patient.WorldPosition, cap: 10, about: patient.Name);
        else if (outcome.Reason == "completed")
            Deed(medic, 1, "treat", $"подлатал {patient.Name}", patient.WorldPosition, cap: 5, about: patient.Name);
    }

    internal static float Of(string observer, string subject) => opinion.TryGetValue(observer, out var m) ? m.GetValueOrDefault(subject) : 0;

    /// <summary>A personal change of heart, felt at once (a gift, a theft from him).</summary>
    internal static void Adjust(string observer, string subject, float delta)
    {
        var m = Map(opinion, observer);
        m[subject] = Math.Clamp(m.GetValueOrDefault(subject) + delta, -100, 100);
    }

    internal static bool IsBad(string kind) => kind is "attack" or "murder" or "impact" or "blackout" or "stopwork_bad" or "drunk" or "theft"
        or "wantedtrouble" or "debt" or "defy" or "missionsfail" or "outsider" || kind.StartsWith("death");

    /// <summary>The crew's standing of a person: the average of the bots' opinions of him (null: nobody to ask).</summary>
    internal static float? Standing(string subject)
    {
        var votes = Bots().Where(b => b.Name != subject).Select(b => Of(b.Name, subject)).ToList();
        return votes.Count == 0 ? null : votes.Average();
    }

    internal static void ForgetDeaths(HashSet<string> living) => Deaths.RemoveAll(d => living.Contains(d.Victim));

    /// <summary>The deaths still mourned: not of anyone who is alive again now (a player who respawned).</summary>
    internal static List<(string Victim, string? Culprit, string Why)> DeadDeaths() =>
        Deaths.Where(d => !Character.CharacterList.Any(c => c.Name == d.Victim && !c.IsDead && !c.Removed)).ToList();

    // ---------------------------------------------------------------- standing perks

    /// <summary>Respected aboard: the crew's average opinion of him is +40 or more.</summary>
    internal static bool Respected(Character? c) => c is not null && !c.IsDead && Standing(c.Name) is >= 40;

    /// <summary>An authority aboard: +70 or more.</summary>
    internal static bool Authority(Character? c) => c is not null && !c.IsDead && Standing(c.Name) is >= 70;

    /// <summary>The share of blame for a respected man: half.</summary>
    private static float Blame(Character c, float delta) => Respected(c) ? delta / 2 : delta;

    internal static string? DeedOf(string subject) => lastDeed.TryGetValue(subject, out var d) ? d.Why : null;

    internal static (string Why, string Kind, string? About)? FullDeedOf(string subject) => lastDeed.TryGetValue(subject, out var d) ? d : null;

    /// <summary>
    /// How much a deed done to <paramref name="about"/> matters to <paramref name="observer"/>: his friend's harm (or rescue) twice as
    /// much and more, a man he loathes hardly at all. 1 for a stranger.
    /// </summary>
    internal static float Concern(string observer, string? about) =>
        about is null || about == observer ? 1 : Math.Clamp(1 + Of(observer, about) / 100f * 1.5f, 0.1f, 2.5f);

    /// <summary>
    /// A deed of <paramref name="subject"/>: felt in full by witnesses near <paramref name="at"/>, by the rest at 30%; if it was done
    /// to someone (<paramref name="about"/>), each one weighs it by how close he was to that man.
    /// </summary>
    internal static void Deed(Character subject, float delta, string kind, string why, Vector2? at = null, bool everyone = false, float cap = 0,
        string? about = null)
    {
        if (subject is null || !subject.IsOurCrew()) return;
        Nicknames.OnDeed(subject, kind);
        Awards.OnDeed(subject, kind);
        if (cap > 0)
        {
            var key = (subject.Name, kind);
            var so = roundCap.GetValueOrDefault(key);
            if (Math.Abs(so) >= cap) return;
            delta = Math.Sign(delta) * Math.Min(Math.Abs(delta), cap - Math.Abs(so));
            roundCap[key] = so + delta;
        }
        var where = at ?? subject.WorldPosition;
        foreach (var o in Bots().Where(b => b != subject))
        {
            var weight = (everyone || Vector2.Distance(o.WorldPosition, where) < 1500 ? 1f : 0.3f) * Concern(o.Name, about);
            var p = Map(pending, o.Name);
            p[subject.Name] = p.GetValueOrDefault(subject.Name) + delta * weight;
        }
        if (Math.Abs(delta) >= 2) lastDeed[subject.Name] = (why, kind, about);
        Medal.Score(subject, kind, delta);
        log($"экипаж: {subject.Name} {delta:+0;-0} — {why}", null);
        React(subject, kind, about, delta, where);
        Collective.OnDeed(subject, delta, kind, why, about, where);
        Apprentice.OnDeed(subject, delta, kind);
        // A good deed worth telling: those who saw it will tell it (Tales).
        if (delta >= 2 && kind != "tale_good") Tales.Witness("good", subject.Name, why, where, subject.CurrentHull);
    }

    private static readonly Dictionary<string, double> reactedAt = new();

    /// <summary>
    /// A witness blurts out what he thinks of it: praise or outrage (always for a killing or a death, 70% for other bad deeds, 50%
    /// for good ones; each kind at most every 25 s). One who loathed the victim gloats instead.
    /// </summary>
    private static void React(Character subject, string kind, string? about, float delta, Vector2 where)
    {
        if (!TalkDeeds.React.TryGetValue(kind, out var lines)) return;
        var grave = kind is "murder" || kind.StartsWith("death");
        if (!grave && random.NextDouble() > (delta < 0 ? 0.7 : 0.5)) return;
        if (reactedAt.TryGetValue(kind, out var at) && Timing.TotalTime - at < 25) return;
        var witness = Bots().Where(b => b != subject && b.Name != about && !b.IsIncapacitated && !Morale.Talking.Contains(b.ID)
                && Vector2.Distance(b.WorldPosition, where) < 1500)
            .OrderByDescending(b => Math.Abs(Of(b.Name, about ?? subject.Name))).FirstOrDefault();
        if (witness is null) return;
        reactedAt[kind] = Timing.TotalTime;
        var text = about is not null && kind is "attack" or "murder" && Of(witness.Name, about) <= -30
            ? Talk.Pick(random, TalkDeeds.Gloat)
            : Talk.Pick(random, lines);
        witness.Speak(string.Format(text, subject.Name, about ?? ""), delay: 1.5f,
            identifier: $"ntcslogistics.react.{kind}.{witness.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
        // A respected officer of the guard: the crew reports trouble to him on its own.
        if (kind is "attack" or "drunk" or "theft" or "murder" && Trade("securityofficer").FirstOrDefault(s => s != subject && s != witness && Respected(s)) is { } sec)
        {
            var what = kind switch { "attack" => "распускает руки", "drunk" => "пьян на борту", "theft" => "ворует", _ => "убил человека" };
            witness.Report($"{Ustav.Title(sec)} {sec.Name}, докладываю: {subject.Name} {what}. {witness.CurrentHull?.DisplayName.Value ?? "за бортом"}.", Channel.Guard,
                delay: 4, identifier: $"ntcslogistics.tip.{subject.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        }
    }

    /// <summary>Everyone holding a trade: players by job, bots by job.</summary>
    private static IEnumerable<Character> Trade(string job) => Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.HasJob(job));

    private static Character? Helmsman(Submarine sub) =>
        Character.CharacterList.FirstOrDefault(c => !c.IsDead && c.IsOurCrew() && c.SelectedItem?.GetComponent<Steering>() is not null && c.SelectedItem.Submarine == sub)
        ?? Navigator.Bot();

    // ---------------------------------------------------------------- hooks

    /// <summary>One of ours struck a crewmate (not by duty): from the security office's hook.</summary>
    internal static void Attacked(Character attacker, Character victim)
    {
        if (blows.TryGetValue((attacker.ID, victim.ID), out var at) && Timing.TotalTime - at < 10) return;
        blows[(attacker.ID, victim.ID)] = Timing.TotalTime;
        Deed(attacker, -5, "attack", $"напал на {victim.Name}", victim.WorldPosition, cap: 30, about: victim.Name);
    }

    internal static void Impact(Submarine sub)
    {
        Collective.ImpactThisCrossing = true;
        Navigator.OnImpact();
        if (Helmsman(sub) is { } h) Deed(h, Blame(h, -3), "impact", "посадил лодку на скалы", everyone: true, cap: 12);
    }

    internal static void BlackoutMinute() { foreach (var e in Trade("engineer")) Deed(e, Blame(e, -2), "blackout", "оставил лодку без света", everyone: true, cap: 12); }

    internal static void OnRoundEnded()
    {
        if (GameMain.GameSession is not { Campaign: not null } session || Level.Loaded?.Type == LevelData.LevelType.Outpost) return;
        var missions = Ledger.Voyage(session).Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective).ToList();
        Awards.OnRoundEnded(missions.Count(m => m.Completed));
        foreach (var cap in Trade("captain"))
        {
            var done = missions.Count(m => m.Completed);
            var failed = missions.Count - done;
            if (done > 0) Deed(cap, 5 * done, "missions", $"привёл нас к {done} выполненным заданиям", everyone: true);
            Collective.Victory = done > 0 && !roundCap.Keys.Any(k => k.Item2.StartsWith("death"));
            if (failed > 0) Deed(cap, -4 * failed, "missionsfail", $"провалил {failed} заданий", everyone: true);
        }
    }

    /// <summary>Unsubscribes from the medic engine and forgets what it tracked (unload; tester's leak fix).</summary>
    internal static void Shutdown()
    {
        NtcsBotAi.RoundCoordinator.Ended -= OnTreated;
        broken.Clear();
        burning.Clear();
        leaking.Clear();
        ill.Clear();
        playing.Clear();
        carried.Clear();
        pulledOut.Clear();
        blows.Clear();
        deathsSeen.Clear();
        kills.Clear();
        reactedAt.Clear();
    }

    internal static void Reset()
    {
        roundCap.Clear();
        deathsSeen.Clear();
        kills.Clear();
        broken.Clear();
        burning.Clear();
        leaking.Clear();
        ill.Clear();
        playing.Clear();
        carried.Clear();
        pulledOut.Clear();
        blows.Clear();
        savesSeen = 0;
        fought = false;
        if (Deaths.Count > 12) Deaths.RemoveRange(0, Deaths.Count - 12);
    }

    // ---------------------------------------------------------------- watching

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        log = print;
        if (!Logistics.RunsAi || Submarine.MainSub is not { } sub) return;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;   // every 3 s (tester's fix; was 2)
        Watch(sub);
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) Stop(sub, print);
        docked = nowDocked;
        if (StrikeTarget is not null) Strike(print);
        // At sea, once in a long while: a fight between two who loathe each other.
        if (!nowDocked && !fought && random.NextDouble() < 0.0015) Brawl(print);
    }

    private static void Watch(Submarine sub)
    {
        // Pulled back from collapse (the medic's ledger): each saver.
        while (savesSeen < Ledger.Saves.Count)
        {
            var (patient, savers) = Ledger.Saves[savesSeen++];
            foreach (var s in savers)
                if (Character.CharacterList.FirstOrDefault(c => c.Name == s && !c.Removed) is { } saver)
                    Deed(saver, 6, "save", $"вытащил {patient} с того света", about: patient);
        }
        // Carried out of the sea: someone dragging a helpless crewmate who was outside, now inside our sub.
        foreach (var c in Character.CharacterList.Where(c => !c.IsDead && c.IsOurCrew() && c.SelectedCharacter is { } v && v.IsOurCrew() && v.IsIncapacitated))
        {
            var v = c.SelectedCharacter!;
            if (v.CurrentHull is null) carried.Add((c.ID, v.ID));
            else if (carried.Contains((c.ID, v.ID)) && v.Submarine == sub && !v.IsDead && pulledOut.Add((c.ID, v.ID)))
                Deed(c, 10, "rescue", $"вытащил {v.Name} из моря", everyone: true, about: v.Name);
        }
        // Deaths: monsters killed; our dead and who is to blame.
        foreach (var dead in Character.CharacterList.Where(d => d.IsDead && deathsSeen.Add(d.ID)).ToList())
        {
            RailNuke.OnDeath(dead);
            if (!dead.IsHuman)
            {
                if (dead.WasHostile()) Awards.OnKill(dead, ours: dead.CauseOfDeath?.Killer is { } by && by.IsOurCrew());
                if (dead.CauseOfDeath?.Killer is { } k && k.IsOurCrew() && dead.WasHostile())
                {
                    Nicknames.OnKill(k, dead);
                    Deed(k, 2, "monsters", "бьёт тварей исправно", cap: 12);
                }
                continue;
            }
            if (!dead.IsOurCrew())
            {
                if (dead.CauseOfDeath?.Killer is not { } slayer || !slayer.IsOurCrew()) continue;
                if (dead.IsHuman && Wanted.FactionOf(dead) is { } deadFaction) Ideology.Offended(slayer, deadFaction, $"убил {dead.Name}", killed: true);
                if (Prisoners.Is(dead)) Deed(slayer, -6, "outsider", $"убил пленного {dead.Name}, которого надо было довезти живым", everyone: true, cap: 18);
                // They only fought back: no pirates.
                else if (!PasserVisit.Was(dead) && (dead.WasHostile() || Foes.Was(dead))) { Awards.OnKill(dead, ours: true); Deed(slayer, 3, "pirates", "отбивался от пиратов", everyone: true, cap: 12); }
                else if (!Storm.Active && !Wanted.LawfulArrest(slayer))
                {
                    // A man who was no enemy, killed by one of ours: shock all round.
                    Deed(slayer, -6, "outsider", $"убил ни в чём не повинного {dead.Name}", dead.WorldPosition, cap: 18);
                }
                continue;
            }
            Blame(dead, sub);
        }
        // Tester's fix: the crew, hulls, outer gaps, musicians and repairables come from the shared cache (SubCache) instead of a
        // scan of the whole world each, and nothing below is quadratic any more.
        var ourCrew = SubCache.GetOurCrew();
        // Fires put out: whoever is in that room with an extinguisher in hand (or right there).
        foreach (var hull in SubCache.GetHulls(sub))
        {
            if (hull.FireSources.Count > 0) { burning.Add(hull); continue; }
            if (!burning.Remove(hull)) continue;
            var hero = ourCrew.Where(c => c.CurrentHull == hull || Vector2.Distance(c.WorldPosition, hull.WorldPosition) < 400)
                .OrderByDescending(c => c.HeldItems.Any(i => i.Prefab.Identifier.Value.Contains("extinguisher"))).FirstOrDefault();
            if (hero is not null) Deed(hero, 2, "fire", $"потушил пожар в «{hull.DisplayName.Value}»", hull.WorldPosition, cap: 8);
        }
        // Hull breaches welded shut: whoever is at the spot with a welding tool.
        foreach (var gap in SubCache.GetOuterGaps(sub))
        {
            if (gap.Open > 0.01f)
            {
                leaking.Add(gap);
                // Whoever made it — the rock, a creature or a gun: the crossing was not «without a blow».
                if (gap.Open > 0.1f && !Outpost.Docked() && Leaks.Real(gap, sub)) Collective.BreachThisCrossing = true;
                continue;
            }
            if (!leaking.Remove(gap)) continue;
            var welder = ourCrew.Where(c => Vector2.Distance(c.WorldPosition, gap.WorldPosition) < 300
                    && c.HeldItems.Any(i => i.Prefab.Identifier.Value.Contains("weld")))
                .OrderBy(c => Vector2.Distance(c.WorldPosition, gap.WorldPosition)).FirstOrDefault();
            if (welder is not null) Deed(welder, 2, "leak", "заварил пробоину", gap.WorldPosition, cap: 10);
        }
        // Brought back to health: the last one who tended him while he was in a bad way.
        Dictionary<Character, Character>? carers = null;
        for (int i = 0; i < ourCrew.Count; i++)
        {
            var m = ourCrew[i];
            if (m.SelectedCharacter != null && m.SelectedCharacter != m) (carers ??= new Dictionary<Character, Character>())[m.SelectedCharacter] = m;
        }
        for (int i = 0; i < ourCrew.Count; i++)
        {
            var c = ourCrew[i];
            var bad = c.Vitality < c.MaxVitality * 0.5f;
            Character? carer = null;
            carers?.TryGetValue(c, out carer);
            if (bad)
            {
                var prev = ill.GetValueOrDefault(c.ID, (null, Timing.TotalTime));
                ill[c.ID] = (carer ?? prev.Carer, prev.Since);
            }
            else if (c.Vitality > c.MaxVitality * 0.85f && ill.Remove(c.ID, out var was) && was.Carer is { IsDead: false } healer)
                Deed(healer, 3, "heal", $"поставил на ноги {c.Name}", c.WorldPosition, cap: 15, about: c.Name);
        }
        // Music for the crew: anyone playing an instrument with somebody near (players count too).
        var musicians = SubCache.GetMusicians();
        for (int i = 0; i < musicians.Count; i++)
        {
            var c = musicians[i];
            if (c.IsBot) continue;
            for (int j = 0; j < ourCrew.Count; j++)
            {
                var o = ourCrew[j];
                if (o == c || !o.IsBot || Vector2.DistanceSquared(o.WorldPosition, c.WorldPosition) >= 700 * 700) continue;
                playing[c.ID] = playing.GetValueOrDefault(c.ID) + 3;
                if (playing[c.ID] >= 60) { playing[c.ID] = 0; Deed(c, 1, "music", "играет для экипажа", cap: 3); }
                break;
            }
        }
        // Repairs to full.
        var repairables = SubCache.GetRepairables(sub);
        for (int i = 0; i < repairables.Count; i++)
        {
            var (item, rep) = repairables[i];
            if (item.Removed || item.Submarine != sub) continue;
            if (rep.IsBelowRepairThreshold) { broken[item] = rep.CurrentFixer ?? broken.GetValueOrDefault(item); continue; }
            if (rep.CurrentFixer is { } fixer && broken.ContainsKey(item)) broken[item] = fixer;
            if (broken.TryGetValue(item, out var who) && item.ConditionPercentage >= 90)
            {
                broken.Remove(item);
                if (who is not null && who.IsOurCrew()) Deed(who, 1, "repair", "чинит исправно", cap: 10);
            }
        }
    }

    /// <summary>Who wounded him this round, by the ledger of blows (a human of our crew), when the game no longer remembers.</summary>
    private static Character? Wounder(Character dead) => Ledger.Wounder(dead);
    /// <summary>A reactor of our sub that is wrecked, and the player who last set it by hand.</summary>
    private static Character? Meltdown(Submarine sub) =>
        Item.ItemList.Where(i => i.Submarine == sub && i.Condition <= 0).Select(i => i.GetComponent<Reactor>())
            .FirstOrDefault(r => r is { LastUserWasPlayer: true, LastUser: { IsHuman: true } u } && u.IsOurCrew())?.LastUser;

    private static readonly (string Poison, string Antidote)[] Poisons =
        [("sufforinpoisoning", "sufforinantidote"), ("morbusinepoisoning", "morbusineantidote"), ("cyanidepoisoning", "cyanideantidote")];

    /// <summary>A deadly poison in him and no antidote to it anywhere aboard (nor in anyone's pocket): its name.</summary>
    private static string? NoAntidote(Character dead)
    {
        foreach (var (poison, antidote) in Poisons)
        {
            if (Blood.Strength(dead, poison) < 10) continue;
            if (Item.ItemList.Any(i => !i.Removed && i.Prefab.Identifier.Value == antidote && (i.Submarine == dead.Submarine || i.GetRootInventoryOwner() is Character { IsDead: false } c && c.IsOurCrew()))) return null;
            return AfflictionPrefab.Prefabs.TryGet(poison.ToIdentifier(), out var p) ? p.Name.Value : poison;
        }
        return null;
    }

    private static void Blame(Character dead, Submarine sub)
    {
        string why;
        Character? culprit = null;
        // Sentenced (his card went to medicine): his death is the sentence, not a crewmate's murder nor the medic's failure — the
        // guard who stunned him was getting −35 "убил", and the medic −3 "не спас".
        if (Security.IsSentenced(dead))
        {
            Deaths.Add((dead.Name, null, "по приговору"));
            return;
        }
        // A player who left the server: the game ends his body, not the medics nor the captain.
        if (dead.CauseOfDeath?.Type == CauseOfDeathType.Disconnected)
        {
            ill.Remove(dead.ID);
            Deaths.Add((dead.Name, null, "вышел из игры"));
            return;
        }
        // Gave himself to medicine (or was given, by his card): no murder and no failed cure.
        if (Justice.GivenToMedicine.Contains(dead))
        {
            ill.Remove(dead.ID);
            Deaths.Add((dead.Name, null, "отдан медицине"));
            return;
        }
        // He took his own life: nobody to blame.
        if (Moods.IsSuicide(dead))
        {
            Deaths.Add((dead.Name, null, "не выдержал"));
            return;
        }
        // The game often records no killer for a death by wounds a monster dealt: then the last one who hurt him.
        // Neither: the one who wounded him this round (the game had forgotten the shooter of those who bled out minutes later — their
        // deaths went to the medics as "не вылечил").
        var killer = Ledger.KillerOf(dead) ?? Wounder(dead);
        var aff0 = dead.CauseOfDeath?.Affliction?.Identifier.Value ?? "";
        // Burned in the fire of a reactor a player drove to meltdown: his doing, not the engineers' wiring.
        if (aff0.Contains("burn") && Meltdown(sub) is { } blower && blower != dead)
        {
            culprit = blower;
            why = $"расплавил реактор — в огне сгорел {dead.Name}";
            Deed(blower, -35, "murder", why, everyone: true, about: dead.Name);
            Revenge(blower, dead);
        }
        else if (killer is { IsHuman: true } && killer.IsOurCrew() && killer != dead && Security.Accident(killer, dead))
        {
            // A stray round in a fight: a misfortune, not a murder (the captain, shooting at a husk, got −35 «убил» and a cry of
            // «Убийца!» for a man he had hit by accident four minutes before).
            culprit = killer;
            why = $"в бою случайно подстрелил {dead.Name}, тот умер от ран";
            Deed(killer, -8, "death_accident", why, everyone: true, about: dead.Name);
        }
        else if (killer is { IsHuman: true } && killer.IsOurCrew() && killer != dead)
        {
            culprit = killer;
            why = $"убил {dead.Name}";
            Deed(killer, -35, "murder", why, everyone: true, about: dead.Name);
            Revenge(killer, dead);
        }
        else
        {
            var type = dead.CauseOfDeath?.Type;
            var aff = dead.CauseOfDeath?.Affliction?.Identifier.Value ?? "";
            if (type is CauseOfDeathType.Drowning or CauseOfDeathType.Pressure or CauseOfDeathType.Suffocation || aff.Contains("pressure") || aff.Contains("barotrauma"))
            {
                why = $"не уберёг {dead.Name} от воды";
                culprit = Helmsman(sub);
                if (culprit is not null) Deed(culprit, Blame(culprit, -4), "death_water", why, everyone: true, cap: 12, about: dead.Name);
                // Only mechanics aboard: one out on a mining trip could not have welded the hole (the miner was blamed from outside).
                foreach (var m in Trade("mechanic").Where(m => m.Submarine is not null)) Deed(m, Blame(m, -4), "death_water", why, everyone: true, cap: 12, about: dead.Name);
            }
            else if (killer is { IsHuman: false })
            {
                why = $"не защитил {dead.Name} от тварей";
                foreach (var s in Trade("securityofficer")) { culprit ??= s; Deed(s, Blame(s, -5), "death_monsters", why, everyone: true, cap: 15, about: dead.Name); }
            }
            else if (aff.Contains("burn"))
            {
                why = $"допустил пожар, в котором сгорел {dead.Name}";
                foreach (var e in Trade("engineer")) { culprit ??= e; Deed(e, -4, "death_fire", why, everyone: true, cap: 12, about: dead.Name); }
            }
            else if (NoAntidote(dead) is { } poison)
            {
                // The medics could do nothing but keep the heart going: nobody's fault.
                why = $"{dead.Name} отравлен ({poison}), антидота на борту не было";
            }
            else
            {
                why = $"не вылечил {dead.Name}";
                foreach (var m in Trade("medicaldoctor")) { culprit ??= m; Deed(m, -6, "death_medic", why, everyone: true, cap: 18, about: dead.Name); }
            }
        }
        // He lay dying for 20 s or more (wounded, not crushed in an instant): the medics share the blame — less for one who was at
        // his side trying, the full share for one who never came.
        if (!why.StartsWith("не вылечил") && NoAntidote(dead) is null && ill.TryGetValue(dead.ID, out var sick) && Timing.TotalTime - sick.Since >= 20)
        {
            var secs = (int)(Timing.TotalTime - sick.Since);
            foreach (var m in Trade("medicaldoctor").Where(m => m != dead && !m.IsIncapacitated))
            {
                if (m == sick.Carer) Deed(m, -1, "death_medic", $"пытался, но не успел спасти {dead.Name}", everyone: true, cap: 18, about: dead.Name);
                else Deed(m, -3, "death_medic", $"не спас {dead.Name}, а тот умирал {secs} с", everyone: true, cap: 18, about: dead.Name);
            }
        }
        ill.Remove(dead.ID);
        foreach (var cap in Trade("captain").Where(c => c != dead)) Deed(cap, -3, "deathaboard", $"потерял {dead.Name} на своём корабле", everyone: true, cap: 12, about: dead.Name);
        Deaths.Add((dead.Name, culprit?.Name, why));
    }

    /// <summary>
    /// A murder: a bot who was the dead man's close friend (60 or more) may (50%) go for the killer himself — one avenger at most.
    /// </summary>
    private static void Revenge(Character killer, Character dead)
    {
        var avenger = Bots().Where(b => b != killer && !b.IsIncapacitated && !b.IsHandcuffed && Of(b.Name, dead.Name) >= 60)
            .OrderByDescending(b => Of(b.Name, dead.Name)).FirstOrDefault();
        if (avenger?.AIController is not HumanAIController ai || random.NextDouble() > 0.5) return;
        if (avenger.Inventory?.FindItem(i => i.GetComponent<RangedWeapon>() is not null || i.Components.Any(c => c.GetType().Name == "MeleeWeapon"), recursive: true) is null
            && ItemPrefab.Prefabs.TryGet("divingknife".ToIdentifier(), out var knife))
            Entity.Spawner?.AddItemToSpawnQueue(knife, avenger.Inventory);
        avenger.Speak(string.Format(Talk.Pick(random, Talk.Vengeance), killer.Name, dead.Name),
            identifier: $"ntcslogistics.revenge.{avenger.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(avenger, killer, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
        log($"экипаж: месть — {avenger.Name} (друг {dead.Name}, {Of(avenger.Name, dead.Name):0}) бросился на убийцу {killer.Name}", Color.OrangeRed);
    }

    // ---------------------------------------------------------------- the stop

    private static void Stop(Submarine sub, Action<string, Color?> print)
    {
        // Steady work: a trade with nothing broken, no impact, no death this crossing.
        var brokenNow = Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<Repairable>() is { IsBelowRepairThreshold: true }).ToList();
        int Count(string skill) => brokenNow.Count(i => i.GetComponent<Repairable>()!.RequiredSkills.Any(s => s.Identifier == skill));
        var elec = Count("electrical");
        var mech = Count("mechanical");
        foreach (var e in Trade("engineer")) Deed(e, elec == 0 ? 2 : -Math.Min(8, elec), elec == 0 ? "stopwork_good" : "stopwork_bad", elec == 0 ? "держит электрику в порядке" : $"оставил сломанными {elec} приборов", everyone: true);
        foreach (var m in Trade("mechanic")) Deed(m, mech == 0 ? 2 : -Math.Min(8, mech), mech == 0 ? "stopwork_good" : "stopwork_bad", mech == 0 ? "держит механику в порядке" : $"оставил сломанными {mech} механизмов", everyone: true);
        if (!roundCap.Keys.Any(k => k.Item2 == "impact") && !Collective.ImpactThisCrossing && !Collective.BreachThisCrossing && Helmsman(sub) is { } h) Deed(h, 2, "stopwork_good", "провёл лодку без единого удара", everyone: true);
        if (!roundCap.Keys.Any(k => k.Item2.StartsWith("death"))) foreach (var m in Trade("medicaldoctor")) Deed(m, 2, "stopwork_good", "сберёг всех", everyone: true);

        // What was heard and seen sinks in: at most 10 points a stop.
        foreach (var (o, map) in pending)
        {
            var op = Map(opinion, o);
            foreach (var s in map.Keys.ToList())
            {
                var step = Math.Clamp(map[s], -10, 10);
                op[s] = Math.Clamp(op.GetValueOrDefault(s) + step, -100, 100);
                map[s] -= step;
                if (Math.Abs(map[s]) < 0.05f) map.Remove(s);
            }
        }
        // Every player hears where he stands.
        foreach (var p in Character.CharacterList.Where(c => !c.IsBot && !c.IsDead && c.IsOurCrew()))
            if (Standing(p.Name) is { } st)
                Ustav.Notice(p, $"Отношение экипажа к вам: {st:+0;-0} (от −100 до 100). {Talk.StandingWord(st)}");
        print($"экипаж: доверие — {string.Join(", ", Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew()).Select(c => $"{c.Name} {Standing(c.Name) ?? 0:+0;-0}"))}", null);

        // A strike against the worst, if he is far gone.
        if (StrikeTarget is null)
        {
            var target = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && Bots().Count(b => b != c) >= 3)
                .Select(c => (c, s: Standing(c.Name) ?? 0)).Where(x => x.s <= -60).OrderBy(x => x.s).Select(x => x.c).FirstOrDefault();
            if (target is not null) StartStrike(target, print);
        }
        if (random.NextDouble() < 0.04) Brawl(print);
    }

    // ---------------------------------------------------------------- strike

    internal static bool OnStrike(Character bot) => StrikeTarget is not null && bot.IsBot && !bot.HasJob("securityofficer") && !bot.HasJob("medicaldoctor")
        && !bot.HasJob("captain") && bot.Name != StrikeTarget;

    private static void StartStrike(Character target, Action<string, Color?> print)
    {
        StrikeTarget = target.Name;
        strikeSince = Timing.TotalTime;
        var st = Standing(target.Name) ?? 0;
        Ustav.Banner($"Забастовка! Экипаж требует списать {target.Name} из флота и отдать на органы (доверие {st:0}). Пока он на борту, вахту не несут.");
        print($"экипаж: забастовка против {target.Name} (доверие {st:0})", Color.OrangeRed);
        foreach (var b in Bots().Where(OnStrike).Take(4))
            b.Speak(string.Format(Talk.Pick(random, Talk.StrikeChant), target.Name), delay: (float)random.NextDouble() * 6,
                identifier: $"ntcslogistics.strike.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        foreach (var b in Bots().Where(OnStrike))
            if (b.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<StrikeObjective>().Any())
                ai.ObjectiveManager.AddObjective(new StrikeObjective(b, ai.ObjectiveManager));

        if (target.HasJob("captain"))
        {
            // The captain himself: the crew turns on him.
            foreach (var b in Bots().Where(b => b != target).OrderBy(b => b.HasJob("securityofficer") ? 0 : 1).Take(3))
            {
                if (b.AIController is not HumanAIController ai) continue;
                b.Speak(string.Format(Talk.Pick(random, Talk.Mutiny), target.Name), identifier: $"ntcslogistics.mutiny.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
                ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(b, target, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
            }
            print($"экипаж: бунт — капитана {target.Name} убивают", Color.OrangeRed);
            return;
        }
        var judge = Captain.Bot() ?? Security.Bots().FirstOrDefault();
        judge?.Speak(string.Format(Talk.Pick(random, Talk.Verdict), target.Name), delay: 8, identifier: "ntcslogistics.verdict".ToIdentifier(), minDurationBetweenSimilar: 60);
        Security.SentenceNow(target, "по требованию экипажа (забастовка)");
    }

    private static void Strike(Action<string, Color?> print)
    {
        var target = Character.CharacterList.FirstOrDefault(c => c.Name == StrikeTarget && !c.Removed);
        // Over: he is dead, gone, or 15 minutes passed (the crew cools down).
        if (target is null || target.IsDead || Timing.TotalTime - strikeSince > 900)
        {
            print($"экипаж: забастовка окончена{(target is null || target.IsDead ? $" — {StrikeTarget} больше нет" : " — остыли")}", Color.Orange);
            Ustav.Banner("Забастовка окончена. Экипаж возвращается к работе.");
            StrikeTarget = null;
        }
    }

    // ---------------------------------------------------------------- brawl

    private static void Brawl(Action<string, Color?> print)
    {
        if (fought) return;
        var pair = Bots().SelectMany(a => Bots().Where(b => b != a && Of(a.Name, b.Name) <= -70 && !a.IsIncapacitated && !b.IsIncapacitated
                && a.Submarine == b.Submarine).Select(b => (a, b))).OrderBy(_ => random.Next()).FirstOrDefault();
        if (pair.a is null) return;
        Fight(pair.a, pair.b, print);
    }

    /// <summary>The last stage of a quarrel (or a brawl between two who loathe each other): <paramref name="a"/> goes for <paramref name="b"/>.</summary>
    internal static bool Fight(Character a, Character b, Action<string, Color?> print)
    {
        if (fought || a.AIController is not HumanAIController ai) return false;
        // A respected captain: nobody raises a hand against him.
        if (b.HasJob("captain") && Respected(b)) return false;
        fought = true;
        // A respected officer of the guard near: one shout and it stops.
        if (Trade("securityofficer").FirstOrDefault(s => s != a && s != b && !s.IsIncapacitated && Respected(s) && Vector2.Distance(s.WorldPosition, a.WorldPosition) < 1500) is { } sec)
            Later.Invoke(() =>
            {
                if (a.IsDead || a.Removed) return;
                ai.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveCombat c && c.Enemy == b);
                sec.Speak($"Отставить! {a.Name}, руки по швам!", identifier: $"ntcslogistics.stopfight.{sec.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                a.Speak("Есть... Виноват.", delay: 2, identifier: $"ntcslogistics.stopfight.{a.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                print($"экипаж: {sec.Name} остановил драку {a.Name} и {b.Name} — его уважают", Color.LightGreen);
            }, 5f);
        // A knife or a gun: what he has, else a knife from nowhere.
        if (a.Inventory?.FindItem(i => i.GetComponent<RangedWeapon>() is not null || i.Components.Any(c => c.GetType().Name == "MeleeWeapon"), recursive: true) is null
            && ItemPrefab.Prefabs.TryGet("divingknife".ToIdentifier(), out var knife))
            Entity.Spawner?.AddItemToSpawnQueue(knife, a.Inventory);
        a.Speak(string.Format(Talk.Pick(random, Talk.Brawl), b.Name), identifier: $"ntcslogistics.brawl.{a.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(a, b, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
        print($"экипаж: драка — {a.Name} бросился на {b.Name} (мнение {Of(a.Name, b.Name):0})", Color.OrangeRed);
        return true;
    }

    /// <summary>Opinions waiting to sink in (a rumour, a meeting): felt at the next stops like any deed.</summary>
    internal static void Lean(string observer, string subject, float delta)
    {
        var p = Map(pending, observer);
        p[subject] = p.GetValueOrDefault(subject) + delta;
    }

    /// <summary>The crew pulls together: every bot thinks a little better of every crewmate (felt at the next stops).</summary>
    internal static void Solidarity(float amount, string why)
    {
        var crew = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew()).ToList();
        foreach (var o in Bots())
        {
            var p = Map(pending, o.Name);
            foreach (var s in crew.Where(s => s != o)) p[s.Name] = p.GetValueOrDefault(s.Name) + amount;
        }
        log($"экипаж: сплочённость +{amount:0} — {why}", Color.LightGreen);
    }

    // ---------------------------------------------------------------- rumours

    /// <summary>A told B what he thinks of S: B's view leans towards A's (up to 3 points, felt at the next stops).</summary>
    internal static void Rumour(Character teller, Character listener, string subject)
    {
        var diff = Of(teller.Name, subject) - Of(listener.Name, subject);
        if (Math.Abs(diff) < 1) return;
        var p = Map(pending, listener.Name);
        p[subject] = p.GetValueOrDefault(subject) + Math.Clamp(diff * 0.2f, -3, 3);
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        yield return $"доверие экипажа{(StrikeTarget is null ? "" : $" — ЗАБАСТОВКА против {StrikeTarget}")}:";
        foreach (var c in Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew()).OrderBy(c => Standing(c.Name) ?? 0))
        {
            var worst = Bots().Where(b => b != c).OrderBy(b => Of(b.Name, c.Name)).FirstOrDefault();
            yield return $"  {c.Name}: {Standing(c.Name) ?? 0:+0;-0}" + (worst is null ? "" : $" (хуже всех думает {worst.Name}: {Of(worst.Name, c.Name):0})")
                + (DeedOf(c.Name) is { } d ? $"; последнее: {d}" : "");
        }
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("esteem");
        foreach (var (o, map) in opinion)
            foreach (var (s, v) in map)
                e.Add(new XElement("opinion", new XAttribute("of", o), new XAttribute("about", s), new XAttribute("value", v),
                    new XAttribute("pending", pending.TryGetValue(o, out var p) ? p.GetValueOrDefault(s) : 0)));
        foreach (var (o, map) in pending)
            foreach (var (s, v) in map.Where(x => !opinion.TryGetValue(o, out var m) || !m.ContainsKey(x.Key)))
                e.Add(new XElement("opinion", new XAttribute("of", o), new XAttribute("about", s), new XAttribute("value", 0), new XAttribute("pending", v)));
        foreach (var (s, d) in lastDeed)
            e.Add(new XElement("deed", new XAttribute("about", s), new XAttribute("text", d.Why), new XAttribute("kind", d.Kind), new XAttribute("to", d.About ?? "")));
        foreach (var (n, v) in Medal.Points) e.Add(new XElement("merit", new XAttribute("of", n), new XAttribute("value", v)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        // A new campaign (or another save): the dead of the old one are not ours to mourn.
        Deaths.Clear();
        opinion.Clear();
        pending.Clear();
        lastDeed.Clear();
        Medal.Points.Clear();
        StrikeTarget = null;
        if (root?.Element("esteem") is not { } e) return;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var x in e.Elements("opinion"))
        {
            var o = x.Attribute("of")?.Value ?? "";
            var s = x.Attribute("about")?.Value ?? "";
            if (float.TryParse(x.Attribute("value")?.Value, System.Globalization.NumberStyles.Float, ci, out var v) && v != 0) Map(opinion, o)[s] = v;
            if (float.TryParse(x.Attribute("pending")?.Value, System.Globalization.NumberStyles.Float, ci, out var p) && p != 0) Map(pending, o)[s] = p;
        }
        foreach (var x in e.Elements("merit"))
            if (float.TryParse(x.Attribute("value")?.Value, System.Globalization.NumberStyles.Float, ci, out var m)) Medal.Points[x.Attribute("of")?.Value ?? ""] = m;
        foreach (var x in e.Elements("deed"))
            lastDeed[x.Attribute("about")?.Value ?? ""] = (x.Attribute("text")?.Value ?? "", x.Attribute("kind")?.Value ?? "",
                x.Attribute("to")?.Value is { Length: > 0 } to ? to : null);
    }
}

/// <summary>On strike: stands where he is and does no work (fights, fires and floods still come first).</summary>
internal sealed class StrikeObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics strike".ToIdentifier();
    protected override bool AllowInAnySub => true;

    internal StrikeObjective(Character character, AIObjectiveManager manager) : base(character, manager, priorityModifier: 1) { }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 75;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Esteem.StrikeTarget is null) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime) => character.AIController.SteeringManager.Reset();
}
