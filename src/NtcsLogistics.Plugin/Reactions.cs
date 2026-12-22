using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The crew reacts aloud to what goes on — by character (<see cref="Nature.Tone"/>: a coward shrieks, a brave man curses and gives
/// orders, a joker jokes, a grumbler swears, a pious man prays, a silent one says one word) and, by the settings, with a sailor's
/// language (<see cref="Mat"/>):
/// <list type="bullet">
/// <item>a creature on the sonar (far off) and then in sight — a creature of the abyss (Charybdis, the endworm, the latcher) as a
/// horror nobody has a name for, the giants (molochs, watchers…), the middling, the small fry, husks; a coward may run to the
/// farthest room from it;</item>
/// <item>a creature gnawing at the hull; one of the big ones killed;</item>
/// <item>an impact on the rocks; the depth near the crush line and past it;</item>
/// <item>a breach in the room, the room filling with water, fire breaking out, the air running out, the lights going out, the
/// reactor overheating;</item>
/// <item>a crewmate dying before his eyes; a friend attacked beside him; a crewmate's shot or blow at him; a monster close to a
/// diver outside.</item>
/// </list>
/// Each event once (a breach, a fire, a creature — until it is over), one voice at a time, a pause between: no chorus. Another in
/// the room may answer.
/// </summary>
internal static class Reactions
{
    private static readonly Random random = new();
    private static float timer;
    private static double lastAny;
    private static readonly Dictionary<ushort, double> lastSpoke = new();
    private static readonly Dictionary<string, double> lastKind = new();
    private static readonly HashSet<ushort> sonarSeen = new(), sightSeen = new(), killSeen = new(), deathSeen = new();
    private static readonly Dictionary<ushort, double> gnawAt = new();
    private static readonly HashSet<Gap> breached = new();
    private static readonly HashSet<Hull> burning = new(), flooded = new();
    private static bool dark, reactorHot;
    private static readonly Dictionary<(ushort, ushort), double> hitAt = new();
    private static List<LightComponent> lights = new();
    private static Action<string, Color?> log = (_, _) => { };

    internal static void Reset()
    {
        lastSpoke.Clear();
        lastKind.Clear();
        sonarSeen.Clear();
        sightSeen.Clear();
        killSeen.Clear();
        deathSeen.Clear();
        gnawAt.Clear();
        breached.Clear();
        burning.Clear();
        flooded.Clear();
        hitAt.Clear();
        dark = reactorHot = false;
        lights = new();
        lastAny = 0;
    }

    // ---------------------------------------------------------------- creatures

    internal enum Size { Small, Medium, Big, Abyss, Husk }

    internal static Size SizeOf(Character m)
    {
        var s = m.SpeciesName.Value.ToLowerInvariant();
        if (s.Contains("husk")) return Size.Husk;
        if (s.Contains("charybdis") || s.Contains("endworm") || s.Contains("latcher") || s.Contains("leviathan")) return Size.Abyss;
        if (s.Contains("moloch") || s.Contains("watcher") || s.Contains("matriarch") || s.Contains("bonethresher") || s.Contains("giant") || s.Contains("colossal"))
            return Size.Big;
        if (s.Contains("hammerhead") || s.Contains("thresher") || s.Contains("mudraptor") || s.Contains("broodmother") || s.Contains("guardian")
            || s.Contains("defensebot") || s.Contains("terminalcell") || s.Contains("spineling") && !s.Contains("small"))
            return Size.Medium;
        return m.Mass > 400 ? Size.Big : m.Mass > 120 ? Size.Medium : Size.Small;
    }

    private static readonly Dictionary<string, string> RussianNames = new()
    {
        ["charybdis"] = "Харибда", ["endworm"] = "червь бездны", ["latcher"] = "латчер", ["moloch"] = "моллох", ["blackmoloch"] = "чёрный моллох",
        ["watcher"] = "наблюдатель", ["hammerhead"] = "молотоглав", ["goldenhammerhead"] = "золотой молотоглав", ["hammerheadmatriarch"] = "матка молотоглавов",
        ["tigerthresher"] = "тигровый трешер", ["bonethresher"] = "костяной трешер", ["mudraptor"] = "грязевой раптор", ["crawler"] = "ползун",
        ["crawlerbroodmother"] = "матка ползунов", ["husk"] = "хаск", ["spineling"] = "шипач", ["giantspineling"] = "гигантский шипач",
        ["leucocyte"] = "лейкоцит", ["terminalcell"] = "терминальная клетка", ["swarmfeeder"] = "роевик", ["viperling"] = "гадюшник",
    };

    internal static string NameOf(Character m) =>
        RussianNames.TryGetValue(m.SpeciesName.Value.ToLowerInvariant(), out var n) ? n
        : RussianNames.FirstOrDefault(p => m.SpeciesName.Value.ToLowerInvariant().Contains(p.Key)).Value ?? m.DisplayName;

    private static bool Creature(Character m) => !m.IsDead && !m.IsHuman && m.IsHostile() && !m.Removed && m.AIController is EnemyAIController;

    // ---------------------------------------------------------------- the loop

    internal static void Update(float deltaTime, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        var now = Timing.TotalTime;
        var crew = Life.Bots().Where(b => Life.Able(b) && !b.IsUnconscious).ToList();
        if (crew.Count == 0) return;

        Creatures(sub, crew, now);
        Deaths(crew);
        Hits(crew, now);
        Rooms(sub, crew);
        Depth(sub, crew);
        Power(sub, crew);
    }

    private static void Creatures(Submarine sub, List<Character> crew, double now)
    {
        foreach (var m in Character.CharacterList.Where(Creature).ToList())
        {
            var d = Mechanic.DistanceToHull(sub, m.WorldPosition);
            if (d > 7000) continue;
            var size = SizeOf(m);
            var tag = size switch { Size.Abyss => "abyss", Size.Big => "big", Size.Medium => "medium", Size.Husk => "husk", _ => "small" };
            // On the sonar: the one at the sonar, the navigator, the captain, security.
            if (d > 2200 && size >= Size.Medium && size != Size.Husk && sonarSeen.Add(m.ID))
            {
                var watcher = crew.Where(b => b.Submarine == sub).OrderBy(b => b.SelectedItem?.HasTag("sonarmonitor".ToIdentifier()) == true || b.SelectedItem?.Prefab.Identifier.Value.Contains("sonar") == true ? 0
                    : b.HasJob("captain") || b.HasJob("assistant") ? 1 : b.HasJob("securityofficer") ? 2 : 3).FirstOrDefault();
                if (watcher is not null) Say(watcher, "sonar_" + tag, NameOf(m), crew, cooldownKind: 20);
                continue;
            }
            if (d < 1800 && sightSeen.Add(m.ID))
            {
                sonarSeen.Add(m.ID);
                var seer = crew.Where(b => b.Submarine == sub).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, m.WorldPosition)).FirstOrDefault();
                if (seer is not null && (size != Size.Small || random.NextDouble() < 0.35))
                {
                    Say(seer, "seen_" + tag, NameOf(m), crew, cooldownKind: size >= Size.Big ? 5 : 30);
                    foreach (var b in crew) Moods.AddStress(b, size == Size.Abyss ? 12 * Nature.StressFactor(b) : size == Size.Big ? 5 * Nature.StressFactor(b) : 0);
                    if (size is Size.Abyss or Size.Big) Hide(sub, m, crew);
                }
            }
            // Gnawing at the hull.
            if (d < 150 && size >= Size.Medium && m.AIController is EnemyAIController { State: AIState.Attack }
                && (!gnawAt.TryGetValue(m.ID, out var at) || now - at > 90))
            {
                gnawAt[m.ID] = now;
                var near = crew.Where(b => b.Submarine == sub).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, m.WorldPosition)).FirstOrDefault();
                if (near is not null) Say(near, "gnaw", NameOf(m), crew, cooldownKind: 40);
            }
            // A diver outside with a creature close.
            foreach (var diver in crew.Where(b => b.CurrentHull is null && Vector2.Distance(b.WorldPosition, m.WorldPosition) < 900 && size != Size.Small))
                Say(diver, "diver", NameOf(m), crew, cooldownKind: 45, perBot: 60);
        }
        // The big ones killed: a cheer.
        foreach (var m in Character.CharacterList.Where(m => m.IsDead && !m.IsHuman && sightSeen.Contains(m.ID) && killSeen.Add(m.ID)).ToList())
        {
            if (SizeOf(m) < Size.Medium) continue;
            var cheer = crew.Where(b => b.Submarine == sub).OrderBy(_ => random.Next()).FirstOrDefault();
            if (cheer is not null) Say(cheer, SizeOf(m) >= Size.Big ? "kill_big" : "kill", NameOf(m), crew, cooldownKind: 10);
        }
    }

    /// <summary>A coward (and, in half the cases, anyone free and frightened enough) runs to the room farthest from the beast.</summary>
    private static void Hide(Submarine sub, Character beast, List<Character> crew)
    {
        foreach (var b in crew.Where(b => b.Submarine == sub && Nature.Has(b, "coward") && Morale.Free(b) && random.NextDouble() < 0.6))
        {
            if (b.AIController is not HumanAIController ai) continue;
            var far = sub.GetHulls(false).Where(h => h.WaterPercentage < 30 && h.FireSources.Count == 0)
                .OrderByDescending(h => Vector2.DistanceSquared(h.WorldPosition, beast.WorldPosition)).FirstOrDefault();
            if (far is null || far == b.CurrentHull) continue;
            ai.ObjectiveManager.AddObjective(new GatherObjective(b, ai.ObjectiveManager, far, null, priority: 25, maxTime: 45));
            b.Speak(Mat.Pick(random, TalkReact.Hide, TalkReact.HideMat), delay: 2, identifier: $"ntcslogistics.hide.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            log($"реакции: {b.Name} (трус) прячется от «{NameOf(beast)}» — {far.DisplayName.Value}", null);
        }
    }

    private static void Deaths(List<Character> crew)
    {
        foreach (var dead in Character.CharacterList.Where(d => d.IsDead && d.IsHuman && d.IsOurCrew() && deathSeen.Add(d.ID)).ToList())
        {
            var witness = crew.Where(b => b != dead && b.CurrentHull is not null && (b.CurrentHull == dead.CurrentHull || Vector2.Distance(b.WorldPosition, dead.WorldPosition) < 600))
                .OrderByDescending(b => Esteem.Of(b.Name, dead.Name)).FirstOrDefault();
            if (witness is null) continue;
            var kind = Bonds.Friends(witness, dead) ? "death_friend" : Esteem.Of(witness.Name, dead.Name) <= -40 ? "death_foe" : "death";
            Say(witness, kind, Ranks.Surname(dead), crew, cooldownKind: 0, force: true);
        }
    }

    private static void Hits(List<Character> crew, double now)
    {
        foreach (var b in crew)
        {
            if (now - b.LastDamageTime > 1.5 || b.LastAttacker is not { } attacker || attacker == b) continue;
            if (!attacker.IsHuman)
            {
                // A friend in the room sees him attacked.
                var friend = crew.FirstOrDefault(f => f != b && Life.SameRoom(f, b, 900) && Bonds.Friends(f, b));
                if (friend is not null && (!hitAt.TryGetValue((friend.ID, b.ID), out var at) || now - at > 40))
                {
                    hitAt[(friend.ID, b.ID)] = now;
                    Say(friend, "friend_attacked", Ranks.Surname(b), crew, cooldownKind: 15);
                }
            }
        }
    }

    private static void Rooms(Submarine sub, List<Character> crew)
    {
        // Breaches: an outer gap opening into a room with someone in it.
        foreach (var gap in Gap.GapList.Where(g => g.Submarine == sub && !g.IsRoomToRoom && g.Open > 0.4f && !breached.Contains(g)).ToList())
        {
            breached.Add(gap);
            var hull = gap.linkedTo.OfType<Hull>().FirstOrDefault();
            var b = crew.Where(c => c.CurrentHull is not null && (c.CurrentHull == hull || Vector2.Distance(c.WorldPosition, gap.WorldPosition) < 500))
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, gap.WorldPosition)).FirstOrDefault();
            if (b is not null) Say(b, "breach", hull?.DisplayName.Value ?? "", crew, cooldownKind: 12);
        }
        breached.RemoveWhere(g => g.Removed || g.Open < 0.1f);

        foreach (var hull in sub.GetHulls(false))
        {
            if (hull.FireSources.Count > 0 && burning.Add(hull))
            {
                var b = crew.FirstOrDefault(c => c.CurrentHull == hull) ?? crew.FirstOrDefault(c => c.CurrentHull is { } h && h.linkedTo.Contains(hull));
                if (b is not null) Say(b, "fire", hull.DisplayName.Value, crew, cooldownKind: 15);
            }
            else if (hull.FireSources.Count == 0) burning.Remove(hull);

            if (hull.WaterPercentage > 55 && flooded.Add(hull))
            {
                var b = crew.FirstOrDefault(c => c.CurrentHull == hull);
                if (b is not null) Say(b, "flood", hull.DisplayName.Value, crew, cooldownKind: 20);
            }
            else if (hull.WaterPercentage < 15) flooded.Remove(hull);
        }
        foreach (var b in crew.Where(b => b.CurrentHull is { OxygenPercentage: < 25 } && !b.AnimController.HeadInWater))
            Say(b, "oxygen", "", crew, cooldownKind: 30, perBot: 90);
    }

    private static double depthSaidAt;

    private static void Depth(Submarine sub, List<Character> crew)
    {
        var crush = sub.RealWorldCrushDepth;
        if (crush <= 0 || Timing.TotalTime - depthSaidAt < 150) return;
        var ratio = sub.RealWorldDepth / crush;
        if (ratio < 0.85f) return;
        var b = crew.Where(c => c.Submarine == sub).OrderBy(_ => random.Next()).FirstOrDefault();
        if (b is null) return;
        depthSaidAt = Timing.TotalTime - (ratio >= 1 ? 90 : 0);
        Say(b, ratio >= 1 ? "depth_crush" : ratio >= 0.95f ? "depth_danger" : "depth_creak", $"{sub.RealWorldDepth:0}", crew, cooldownKind: 0, force: true);
    }

    private static float powerTimer;

    private static void Power(Submarine sub, List<Character> crew)
    {
        powerTimer -= 1;
        if (powerTimer > 0) return;
        powerTimer = 3;
        if (lights.Count == 0 || lights.Any(l => l.Item.Removed))
            lights = Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<LightComponent>()).Where(l => l is not null && l.Item.GetComponent<Powered>() is not null).Cast<LightComponent>().ToList();
        if (lights.Count >= 4)
        {
            var off = lights.Count(l => l.Voltage < 0.3f);
            var nowDark = off > lights.Count * 0.7f;
            if (nowDark && !dark)
            {
                var b = crew.Where(c => c.Submarine == sub).OrderBy(_ => random.Next()).FirstOrDefault();
                if (b is not null) Say(b, "blackout", "", crew, cooldownKind: 30);
            }
            dark = nowDark;
        }
        var reactor = Item.ItemList.FirstOrDefault(i => i.Submarine == sub && i.GetComponent<Reactor>() is not null)?.GetComponent<Reactor>();
        var hot = reactor is { TemperatureCritical: true };
        if (hot && !reactorHot)
        {
            var b = crew.Where(c => c.Submarine == sub).OrderBy(c => c.HasJob("engineer") ? 0 : 1).FirstOrDefault();
            if (b is not null) Say(b, "reactor", "", crew, cooldownKind: 30);
        }
        reactorHot = hot;
    }

    /// <summary>From <see cref="Ledger"/>: a counted blow of a crewmate at him (not a welder's sparks, not the surgeon's work).</summary>
    internal static void Blow(Character victim, Character attacker)
    {
        if (!victim.IsBot || victim.IsDead || victim.IsUnconscious || !attacker.IsHuman || attacker == victim) return;
        if (attacker.SelectedCharacter == victim && attacker.HasJob("medicaldoctor")) return;
        var now = Timing.TotalTime;
        if (hitAt.TryGetValue((victim.ID, attacker.ID), out var at) && now - at < 25) return;
        hitAt[(victim.ID, attacker.ID)] = now;
        var crew = Life.Bots().Where(b => Life.Able(b) && !b.IsUnconscious).ToList();
        Say(victim, Bonds.Friends(victim, attacker) ? "ff_friend" : "ff", Ranks.Surname(attacker), crew, cooldownKind: 0, perBot: 10, force: true);
    }

    /// <summary>From the helm's impact: the sub hit the rocks.</summary>
    internal static void Impact(Submarine sub)
    {
        var crew = Life.Bots().Where(b => Life.Able(b) && !b.IsUnconscious && b.Submarine == sub).ToList();
        var b = crew.OrderBy(_ => random.Next()).FirstOrDefault();
        if (b is not null) Say(b, "impact", "", crew, cooldownKind: 8, force: true);
    }

    // ---------------------------------------------------------------- speaking

    /// <summary>
    /// He says it in his tone; another in the room may echo. One voice every few seconds; a kind of event not again too soon.
    /// </summary>
    private static void Say(Character b, string kind, string arg, List<Character> crew, float cooldownKind, float perBot = 15, bool force = false)
    {
        var now = Timing.TotalTime;
        if (!force && now - lastAny < 4) return;
        if (lastSpoke.TryGetValue(b.ID, out var at) && now - at < perBot) return;
        if (cooldownKind > 0 && lastKind.TryGetValue(kind, out var k) && now - k < cooldownKind) return;
        if (!TalkReact.Lines.TryGetValue(kind, out var tones)) return;
        var tone = Nature.Tone(b);
        if (!tones.TryGetValue(tone, out var set)) set = tones["plain"];
        var line = Mat.Pick(random, set.Clean, set.Mat);
        line = line.Contains("{0}") ? string.Format(line, arg) : line;
        lastAny = now;
        lastSpoke[b.ID] = now;
        lastKind[kind] = now;
        b.Speak(line, identifier: $"ntcslogistics.react.{kind}.{b.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
        log($"реакции: {b.Name} ({kind}, {tone}): {line}", null);
        // An echo from the room, now and then.
        if (random.NextDouble() > 0.4 || TalkReact.Echo.Count == 0) return;
        var other = crew.FirstOrDefault(o => o != b && Life.SameRoom(o, b, 900) && (!lastSpoke.TryGetValue(o.ID, out var oa) || now - oa > 10));
        if (other is null) return;
        var otone = Nature.Tone(other);
        var echo = TalkReact.Echo.TryGetValue(otone, out var e) ? e : TalkReact.Echo["plain"];
        lastSpoke[other.ID] = now;
        other.Speak(Mat.Pick(random, echo.Clean, echo.Mat), delay: 2.5f, identifier: $"ntcslogistics.reactecho.{other.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
    }
}
