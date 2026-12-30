using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The inner life of our crew bots: what they went through (remembered across rounds), the fears that grow out of it, and their
/// politics.
///
/// Experiences, watched every 2 s: flooded to the neck, attacked outside, burned or caught in a fire, badly wounded, knocked out,
/// near death, husk in the blood, killed a man, handcuffed by our own, a crewmate lost. Kept per sailor (last eight).
/// Fears: flooding → water (40%), attacked outside → Europa outside (60%), fire → fire (40%), monsters at the hull → monsters (25%);
/// a fear grows a step at each new scare (to 3) and fades a step every four outpost stops without one. Afraid of water or of the
/// outside, he refuses any trip out (mining, escort, rescue, nests); in water, outside, by a fire, with a monster near, he panics
/// aloud.
/// Politics: each sailor, when first seen, takes a side — the RKKF (Marxists), the Coalition, the separatists, the Descendants,
/// the clowns, the Husk church, or none.
/// Talk, among free bots close to each other: at an outpost every 45–90 s (at sea, rarely and only when calm) — stories of the
/// last rounds and the fears they left, agitation for one's side, debates between two sides.
/// Agitating at an outpost for a side we are on bad terms with (−20 or worse), or for the enemy of the outpost's own faction while
/// we are on bad terms with it, may get him arrested by the outpost's guards: cuffed, put to sleep, into its cell.
/// </summary>
internal static class Morale
{
    internal sealed class Sailor
    {
        internal string Side = "none";
        internal readonly Dictionary<string, int> Fears = new();
        internal int CalmStops;
        internal readonly List<(string Kind, string Detail)> Events = new();
    }

    private static readonly Dictionary<string, Sailor> sailors = new();
    private static readonly Random random = new();
    private static readonly HashSet<(string, string)> seenThisRound = new();     // (sailor, event kind): once a round
    private static readonly HashSet<ushort> deathsSeen = new();
    private static readonly Dictionary<ushort, double> lastPanic = new();
    private static float watch, talk = 40;
    private static double busyUntil;
    internal static readonly HashSet<ushort> Talking = new();

    /// <summary>Forgets grief for those alive now (a rolled-back round, a respawn): nobody mourns the living.</summary>
    internal static void ForgetLost(HashSet<string> living)
    {
        foreach (var s in sailors.Values) s.Events.RemoveAll(e => e.Kind == "lostfriend" && living.Contains(e.Detail));
        seenThisRound.RemoveWhere(x => x.Item2.StartsWith("lost:") && living.Contains(x.Item2[5..]));
    }

    internal static Sailor Of(Character c)
    {
        if (!sailors.TryGetValue(c.Name, out var s))
        {
            s = new Sailor { Side = Ideology.SideFor(random) };
            sailors[c.Name] = s;
        }
        return s;
    }

    internal static int Fear(Character c, string kind) => sailors.TryGetValue(c.Name, out var s) ? s.Fears.GetValueOrDefault(kind) : 0;

    private static readonly Dictionary<ushort, float> submerged = new();

    /// <summary>Wears a diving suit or at least a mask (anything tagged for diving, on the head or the body).</summary>
    private static bool Suited(Character c) =>
        c.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes)?.HasTag("diving".ToIdentifier()) == true
        || c.Inventory?.GetItemInLimbSlot(InvSlotType.Head)?.HasTag("diving".ToIdentifier()) == true;

    internal static int FearTotal(Character c) => sailors.TryGetValue(c.Name, out var s) ? s.Fears.Values.Sum() : 0;

    /// <summary>A husk came close to him.</summary>
    internal static void NoteHusk(Character c) => Note(c, "huskseen", "", log);

    private static Action<string, Color?> log = (_, _) => { };

    /// <summary>How much each experience strains a man.</summary>
    private static readonly Dictionary<string, float> Strain = new()
    {
        ["flood"] = 8, ["drowning"] = 25, ["outside"] = 20, ["fire"] = 10, ["burn"] = 5, ["wounded"] = 10, ["knockedout"] = 10, ["neardeath"] = 25,
        ["husk"] = 15, ["huskseen"] = 10, ["killed"] = 10, ["arrested"] = 5, ["monsters"] = 10,
    };

    private static readonly Dictionary<string, double> overriddenUntil = new(), threatenedAt = new();

    /// <summary>Afraid of going out (of the outside, or of water): he will not take a trip out — unless the captain broke it.</summary>
    internal static bool AfraidOutside(Character c) => c.IsBot && (Fear(c, "outside") > 0 || Fear(c, "water") > 1)
        && !(overriddenUntil.TryGetValue(c.Name, out var until) && Timing.TotalTime < until)
        // An order from an authority aboard (+70): fear or not, he goes.
        && c.CurrentOrders?.Any(o => o.OrderGiver is { IsBot: false } g && (Esteem.Authority(g) || Ranks.Of(g) >= Ranks.Officer)) != true;

    /// <summary>
    /// He says why he will not go out; a captain bot aboard threatens him with the firing squad (once in 15 minutes): the fear gives
    /// way (for 10 minutes) with 70% at its first step, 50% at the second, 30% at the third — else he stands his ground, and the two
    /// think a little worse of each other.
    /// </summary>
    internal static void Refuse(Character c)
    {
        // The whole scene once in 15 minutes for each man; between times he just does not go.
        if (threatenedAt.TryGetValue(c.Name, out var at) && Timing.TotalTime - at is >= 0 and < 900) return;
        threatenedAt[c.Name] = Timing.TotalTime;
        var lines = Fear(c, "outside") > 0 ? Talk.RefuseOutside : Talk.RefuseWater;
        c.Speak(Talk.Pick(random, lines), identifier: "ntcslogistics.morale.refuse".ToIdentifier(), minDurationBetweenSimilar: 60);
        if (Captain.Bot() is not { } cap || cap == c)
        {
            // Nobody to order him (a player commands): he may pull himself together, with the same odds — else a player's sub never sees its ore.
            if (random.NextDouble() < 0.9 - 0.2 * Math.Max(Fear(c, "outside"), Fear(c, "water"))) overriddenUntil[c.Name] = Timing.TotalTime + 600;
            return;
        }
        cap.Speak(string.Format(Talk.Pick(random, Talk.Threat), c.Name), delay: 3, identifier: $"ntcslogistics.threat.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        var level = Math.Max(Fear(c, "outside"), Fear(c, "water"));
        // A respected captain's word is enough.
        if (Esteem.Respected(cap) || random.NextDouble() < 0.9 - 0.2 * level)
        {
            overriddenUntil[c.Name] = Timing.TotalTime + 600;
            c.Speak(Talk.Pick(random, Talk.Yield), delay: 7, identifier: $"ntcslogistics.yield.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        }
        else
        {
            c.Speak(Talk.Pick(random, Talk.Resist), delay: 7, identifier: $"ntcslogistics.resist.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            Esteem.Deed(c, -2, "defy", "отказался выполнить приказ", cap.WorldPosition);
        }
    }

    internal static void Reset()
    {
        seenThisRound.Clear();
        deathsSeen.Clear();
        lastPanic.Clear();
        Talking.Clear();
        busyUntil = 0;
        Moods.Reset();
        Collective.Reset();
        Life.Reset();
    }

    private static bool docked;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        log = print;
        if (!Logistics.RunsAi || Submarine.MainSub is not { } sub) return;
        Tick();
        Moods.Update(deltaTime, sub, print);
        try { Collective.Update(deltaTime, sub, print); }
        catch (Exception ex) { print($"коллектив: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red); }
        Life.Update(deltaTime, sub, print);
        watch -= deltaTime;
        if (watch <= 0)
        {
            watch = 2;
            Watch(sub, print);
        }
        // Each outpost stop: fears that were not stirred fade.
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) Stop(print);
        docked = nowDocked;
        talk -= deltaTime;
        if (talk > 0 || Timing.TotalTime < busyUntil) return;
        talk = nowDocked ? 45 + random.Next(45) : 150 + random.Next(150);
        Converse(sub, nowDocked, print);
    }

    // ---------------------------------------------------------------- experiences and fears

    private static void Note(Character c, string kind, string detail, Action<string, Color?> print)
    {
        if (!seenThisRound.Add((c.Name, kind))) return;
        Moods.AddStress(c, Strain.GetValueOrDefault(kind));
        Bonds.Experienced(c, kind, c.CurrentHull?.DisplayName.Value ?? "");
        var s = Of(c);
        s.Events.Add((kind, detail));
        if (s.Events.Count > 8) s.Events.RemoveAt(0);
        var fear = kind switch
        {
            "flood" => ("water", 0.1), "drowning" => ("water", 0.7), "outside" => ("outside", 0.6), "fire" or "burn" => ("fire", 0.4), "monsters" => ("monsters", 0.25),
            "husk" => ("husk", 0.5), "huskseen" => ("husk", 0.35), _ => (null, 0.0),
        };
        if (fear.Item1 is { } f && random.NextDouble() < fear.Item2 * Nature.FearFactor(c))
        {
            var was = s.Fears.GetValueOrDefault(f);
            s.Fears[f] = Math.Min(3, was + 1);
            s.CalmStops = 0;
            print($"мораль: у {c.Name} {(was == 0 ? "появился" : "усилился")} страх — {Talk.FearName(f)} ({s.Fears[f]}/3)", Color.Orange);
        }
    }

    private static void Watch(Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew()).ToList())
        {
            var s = Of(c);
            var hull = c.CurrentHull;
            var monster = Character.CharacterList.FirstOrDefault(m => !m.IsDead && !m.IsHuman && m.IsHostile() && Vector2.Distance(m.WorldPosition, c.WorldPosition) < 1500);
            // Under water without a suit for 3 s or more (a flooded room, or swimming out bare): that is what makes a man afraid of
            // water. In a suit, a flooded room is only a strain.
            if (c.AnimController.HeadInWater && (hull is null || hull.WaterPercentage > 70))
            {
                if (Suited(c)) { if (hull is not null) Note(c, "flood", hull.DisplayName.Value, print); }
                else if ((submerged[c.ID] = submerged.GetValueOrDefault(c.ID) + 2) >= 3) Note(c, "drowning", hull?.DisplayName.Value ?? "за бортом", print);
            }
            else submerged.Remove(c.ID);
            if (hull is null && now - c.LastDamageTime < 3 && c.LastAttacker is { IsHuman: false }) Note(c, "outside", c.LastAttacker.DisplayName, print);
            if (hull is { FireSources.Count: > 0 }) Note(c, "fire", hull.DisplayName.Value, print);
            if (Blood.Strength(c, "burn") > 20) Note(c, "burn", "", print);
            if (c.Vitality < c.MaxVitality * 0.3f && c.Vitality > 0) Note(c, "wounded", "", print);
            if (c.IsUnconscious) Note(c, "knockedout", "", print);
            if (c.Vitality <= 0 || Blood.Strength(c, "cardiacarrest") > 0) Note(c, "neardeath", "", print);
            if (Blood.Strength(c, "huskinfection") > 10) Note(c, "husk", "", print);
            if (c.IsHandcuffed) Note(c, "arrested", "", print);
            if (hull is not null && hull.Submarine == sub && monster is not null && now - c.LastDamageTime < 3 && c.LastAttacker == monster) Note(c, "monsters", monster.DisplayName, print);

            // Fear at work: panic aloud (at most every 40 s).
            string? scare = null;
            if (s.Fears.GetValueOrDefault("water") > 0 && (c.AnimController.InWater || hull is { WaterPercentage: > 30 })) scare = "water";
            else if (s.Fears.GetValueOrDefault("outside") > 0 && hull is null) scare = "outside";
            else if (s.Fears.GetValueOrDefault("fire") > 0 && hull is { FireSources.Count: > 0 }) scare = "fire";
            else if (s.Fears.GetValueOrDefault("husk") > 0 && Character.CharacterList.Any(m => !m.IsDead && !m.IsHuman
                         && m.SpeciesName.Value.ToLowerInvariant().Contains("husk") && Vector2.Distance(m.WorldPosition, c.WorldPosition) < 1500)) scare = "husk";
            else if (s.Fears.GetValueOrDefault("monsters") > 0 && monster is not null) scare = "monsters";
            if (scare is not null && (!lastPanic.TryGetValue(c.ID, out var at) || now - at > 40))
            {
                lastPanic[c.ID] = now;
                s.CalmStops = 0;
                c.Speak(Talk.Pick(random, Talk.Panic[scare]), identifier: $"ntcslogistics.panic.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
        }
        // Killings by our bots, and our dead.
        foreach (var dead in Character.CharacterList.Where(d => d.IsDead && d.IsHuman && deathsSeen.Add(d.ID)).ToList())
        {
            if (dead.CauseOfDeath?.Killer is { IsBot: true } killer && killer.IsOurCrew() && !dead.IsOurCrew() && !dead.IsHostile())
                Note(killer, "killed", dead.Name, print);
            if (!dead.IsOurCrew()) continue;
            foreach (var mate in Character.CharacterList.Where(m => m.IsBot && !m.IsDead && m.IsOurCrew() && m != dead))
            {
                if (seenThisRound.Contains((mate.Name, "lost:" + dead.Name)) || Esteem.Of(mate.Name, dead.Name) <= -30) continue;
                seenThisRound.Add((mate.Name, "lost:" + dead.Name));
                var s = Of(mate);
                Moods.AddStress(mate, 15 * Esteem.Concern(mate.Name, dead.Name));
                s.Events.Add(("lostfriend", dead.Name));
                if (s.Events.Count > 8) s.Events.RemoveAt(0);
            }
        }
    }

    /// <summary>An outpost stop: every fear not stirred for four stops fades a step.</summary>
    private static void Stop(Action<string, Color?> print)
    {
        Moods.Stop();
        foreach (var (name, s) in sailors)
        {
            if (s.Fears.Count == 0) continue;
            if (++s.CalmStops < 4) continue;
            s.CalmStops = 0;
            foreach (var f in s.Fears.Keys.ToList())
            {
                if (--s.Fears[f] <= 0) s.Fears.Remove(f);
                print($"мораль: у {name} страх слабеет — {Talk.FearName(f)} ({s.Fears.GetValueOrDefault(f)}/3)", null);
            }
        }
    }

    // ---------------------------------------------------------------- talk

    internal static bool Free(Character c) => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed && c.IsOurCrew()
        && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle or RestObjective } && !Talking.Contains(c.ID);

    private static void Converse(Submarine sub, bool atOutpost, Action<string, Color?> print)
    {
        // At sea only when calm: no monsters about, no raised readiness.
        if (!atOutpost && (Readiness.Current > Readiness.Grade.Боевая || Character.CharacterList.Any(m => !m.IsDead && m.IsHostile() && Vector2.Distance(m.WorldPosition, sub.WorldPosition) < 8000)))
            return;
        var free = Character.CharacterList.Where(Free).OrderBy(c => random.NextDouble() / Nature.Chatty(c)).ToList();
        if (free.Count == 0) return;
        var a = free[0];
        var b = free.Skip(1).FirstOrDefault(o => o.CurrentHull is not null && o.CurrentHull == a.CurrentHull && Vector2.Distance(o.WorldPosition, a.WorldPosition) < 700);
        var sa = Of(a);
        var roll = random.NextDouble();
        List<(Character Who, string Line)> script;
        string what;
        if (b is null)
        {
            if (sa.Side == "none" || roll < 0.4) return;
            script = Talk.Agitation(random, a, sa.Side, null, null);
            what = $"агитация за «{Talk.SideName(sa.Side)}»";
        }
        else
        {
            var sb = Of(b);
            var political = sa.Side != "none" && roll < (atOutpost ? 0.45 : 0.35);
            if (political && sb.Side != "none" && sb.Side != sa.Side)
            {
                script = Talk.Debate(random, a, sa.Side, b, sb.Side);
                what = $"спор: «{Talk.SideName(sa.Side)}» против «{Talk.SideName(sb.Side)}»";
            }
            else if (political)
            {
                script = Talk.Agitation(random, a, sa.Side, b, sb.Side);
                what = $"агитация за «{Talk.SideName(sa.Side)}»";
            }
            else if (Esteem.DeadDeaths().Count > 0 && roll < 0.65)
            {
                var dead = Esteem.DeadDeaths();
                var d = dead[dead.Count - 1 - random.Next(Math.Min(3, dead.Count))];
                script = Talk.MournDeath(random, a, b, d.Victim, d.Culprit, d.Why, d.Culprit is null ? 0 : Esteem.Of(a.Name, d.Culprit), Esteem.Of(a.Name, d.Victim));
                what = $"поминают {d.Victim}" + (d.Culprit is null ? "" : $", винят {d.Culprit}");
                if (d.Culprit is not null) Esteem.Rumour(a, b, d.Culprit);
            }
            else if (roll < 0.85 && Character.CharacterList
                         .Where(c => c != a && c != b && c.IsHuman && !c.IsDead && c.IsOurCrew() && Math.Abs(Esteem.Of(a.Name, c.Name)) >= 20)
                         .OrderBy(_ => random.Next()).FirstOrDefault() is { } subject)
            {
                var full = Esteem.FullDeedOf(subject.Name);
                script = Talk.Gossip(random, a, b, subject.Name, Esteem.Of(a.Name, subject.Name), Esteem.Of(b.Name, subject.Name), Esteem.DeedOf(subject.Name),
                    full?.Kind, full?.About);
                what = $"обсуждают {subject.Name}";
                Esteem.Rumour(a, b, subject.Name);
            }
            else if (random.NextDouble() < 0.55)
            {
                script = Talk.Chat(random, a, b);
                what = "болтают";
            }
            else
            {
                script = Talk.Story(random, a, sa, b, Of(b));
                what = "рассказ о пережитом";
            }
        }
        if (script.Count == 0) return;
        var delay = Play(script, what, print);
        var talkers = script.Select(s => s.Who).Distinct().ToList();
        // Agitation at an outpost, on bad terms: the outpost's guards may take him.
        if (atOutpost && what.StartsWith("агитация") || what.StartsWith("спор") && atOutpost)
            foreach (var speaker in talkers)
                MaybeArrest(speaker, Of(speaker).Side, delay, print);
    }

    /// <summary>Someone is talking now (a conversation, a meeting, a ritual): no new one starts over it.</summary>
    internal static bool Busy => Timing.TotalTime < busyUntil;

    /// <summary>
    /// Says a script line by line (each waits for the one before), marks the speakers as talking until it ends, logs it. Returns how
    /// long it takes. Used by conversations, meetings, rituals and rumours alike.
    /// </summary>
    internal static float Play(List<(Character Who, string Line)> script, string what, Action<string, Color?> print, float start = 0, float? gap = null)
    {
        // A conversation happens in one room: whoever is not in the first speaker's room is not part of it (his lines are not said);
        // with nobody left to answer, there is no conversation. They used to talk through walls, from one end of the sub to the other.
        var room = script.FirstOrDefault(s => !s.Who.IsDead && !s.Who.Removed).Who?.CurrentHull;
        var speakers = script.Select(s => s.Who).Distinct().Count();
        if (speakers > 1)
        {
            script = script.Where(s => s.Who.CurrentHull == room && room is not null).ToList();
            if (script.Select(s => s.Who).Distinct().Count() < 2) return 0;
        }
        var delay = start;
        foreach (var (who, line) in script)
        {
            if (who.IsDead || who.Removed) continue;
            who.Speak(line, delay: delay, identifier: $"ntcslogistics.talk.{who.ID}.{delay}".ToIdentifier(), minDurationBetweenSimilar: 1);
            delay += gap ?? 4.5f + Math.Min(5, line.Length / 30f);
        }
        busyUntil = Math.Max(busyUntil, Timing.TotalTime + delay + 5);
        var talkers = script.Select(s => s.Who).Distinct().ToList();
        foreach (var who in talkers) { Moods.AddStress(who, -2); Talking.Add(who.ID); }
        CoroutineEnd(talkers, delay);
        print($"разговор: {string.Join(" и ", talkers.Select(t => t.Name))} — {what}", null);
        return delay;
    }

    private static readonly List<(double At, List<Character> Who)> endings = new();

    private static void CoroutineEnd(List<Character> who, float after) => endings.Add((Timing.TotalTime + after, who));

    /// <summary>Lets the talkers go when their lines are said (called from Update via <see cref="Tick"/>).</summary>
    internal static void Tick()
    {
        for (var i = endings.Count - 1; i >= 0; i--)
        {
            if (Timing.TotalTime < endings[i].At) continue;
            foreach (var c in endings[i].Who) Talking.Remove(c.ID);
            endings.RemoveAt(i);
        }
    }

    private static readonly Dictionary<string, string[]> Enemies = new()
    {
        ["coalition"] = ["separatists", "rkkf", "huskcult"],
        ["separatists"] = ["coalition"],
        ["huskcult"] = ["clowns", "coalition"],
        ["clowns"] = ["huskcult"],
        ["descendants"] = [],
    };

    private static float Rep(string faction) => GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Reputation.Value ?? 0;

    private static void MaybeArrest(Character speaker, string side, float after, Action<string, Color?> print)
    {
        if (side == "none" || GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value is not { } here) return;
        var badWithSide = side != here && Rep(side) <= -20;
        var enemyOfHost = Enemies.TryGetValue(here, out var foes) && foes.Contains(side) && Rep(here) <= -20;
        if (!(badWithSide || enemyOfHost) || random.NextDouble() > 0.6) return;
        if (Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost) is not { } outpost || Prison.BrigOf(outpost) is not { } brig) return;
        var guard = Character.CharacterList
            .Where(g => !g.IsDead && !g.IsIncapacitated && g.IsHuman && g.TeamID == CharacterTeamType.FriendlyNPC && g.AIController is HumanAIController
                && g.Submarine == outpost && Inspection.Guardsman(g) && !Wanted.Arrests.Any(a => a.Arrester == g && a.Live))
            .OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, speaker.WorldPosition)).FirstOrDefault();
        if (guard is null) return;
        var name = Talk.SideName(side);
        guard.Speak($"{speaker.Name}! Агитация за «{name}» здесь запрещена. Вы задержаны.", delay: after + 2,
            identifier: $"ntcslogistics.agitarrest.{speaker.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        Wanted.Arrest(guard, speaker, brig, paralyse: false, () => Outpost.Docked() || speaker.IsHandcuffed,
            () => Prison.Lock(speaker, here, brig, print));
        Ustav.Banner($"Охрана аванпоста задерживает {speaker.Name} за агитацию в пользу «{name}». Вызволите его, пока не отплыли!");
        print($"агитация: {speaker.Name} задержан охраной ({guard.Name}) — агитировал за «{name}», репутация {(badWithSide ? $"с «{name}» {Rep(side):0}" : $"аванпоста {Rep(here):0}")}", Color.OrangeRed);
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        yield return $"мораль экипажа ({sailors.Count} чел.):";
        foreach (var (name, s) in sailors.OrderBy(p => p.Key))
            yield return $"  {name}: {Talk.SideName(s.Side)}"
                + (s.Fears.Count > 0 ? $"; страхи: {string.Join(", ", s.Fears.Select(f => $"{Talk.FearName(f.Key)} {f.Value}/3"))}" : "")
                + (s.Events.Count > 0 ? $"; пережил: {string.Join(", ", s.Events.Select(e => e.Kind))}" : "");
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("morale");
        foreach (var (name, s) in sailors)
        {
            var x = new XElement("sailor", new XAttribute("name", name), new XAttribute("side", s.Side), new XAttribute("calm", s.CalmStops));
            foreach (var (f, v) in s.Fears) x.Add(new XElement("fear", new XAttribute("kind", f), new XAttribute("level", v)));
            foreach (var (k, d) in s.Events) x.Add(new XElement("event", new XAttribute("kind", k), new XAttribute("detail", d)));
            e.Add(x);
        }
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        sailors.Clear();
        Ideology.FreshCrew = root?.Element("morale") is null;
        if (root?.Element("morale") is not { } e) return;
        foreach (var x in e.Elements("sailor"))
        {
            var s = new Sailor { Side = x.Attribute("side")?.Value ?? "none", CalmStops = (int?)x.Attribute("calm") ?? 0 };
            foreach (var f in x.Elements("fear")) s.Fears[f.Attribute("kind")?.Value ?? ""] = (int?)f.Attribute("level") ?? 1;
            foreach (var ev in x.Elements("event")) s.Events.Add((ev.Attribute("kind")?.Value ?? "", ev.Attribute("detail")?.Value ?? ""));
            sailors[x.Attribute("name")?.Value ?? ""] = s;
        }
    }
}
