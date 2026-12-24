using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The shore, at an outpost:
/// <list type="bullet">
/// <item>Errands: the captain bot walks to the outpost manager, the medic bot to the medical merchant; they talk, do their business
/// there (the captain's repairs, hiring and purchases, the medic's trade wait for them to arrive, at most two minutes), and five
/// minutes before undocking both go back aboard.</item>
/// <item>Talk: our men with residents, residents among themselves, our men among themselves — small talk, theft, the station's life.</item>
/// <item>The bar's news: two stories of the area per stop (a dome collapsed, a husk outbreak, pirates, prices, a strike…), told by
/// residents to our men and argued over by them, each by his politics; the news then travels aboard as a tale (<see cref="Tales"/>).</item>
/// </list>
/// </summary>
internal static class Shore
{
    private static readonly Random random = new();
    private const float ReturnBeforeDeparture = 300;
    private const float ArriveTimeout = 120;

    private static float dockedFor = -1;
    private static bool issued;
    private static float? captainArrivedAt, medicArrivedAt;
    private static float talkTimer = 30, timer;
    private static readonly List<(TalkShore.NewsKind Kind, string Told, string Station)> news = new();
    /// <summary>Real events of the map since the last look (type changes, radiation), waiting to be told at the next outpost.</summary>
    private static readonly List<(TalkShore.NewsKind Kind, string Told, string Station)> mapEvents = new();
    /// <summary>The map as last seen: per location index, its type and whether radiation had taken it (kept in the save).</summary>
    private static readonly Dictionary<int, (string Type, bool Radiated, string Name)> seenMap = new();
    private static bool newsMade;

    internal static void Reset()
    {
        dockedFor = -1;
        issued = false;
        captainArrivedAt = medicArrivedAt = null;
        talkTimer = 30;
        news.Clear();
        newsMade = false;
        ScanMap();
    }

    internal static void Save(System.Xml.Linq.XElement element) =>
        element.Add(new System.Xml.Linq.XAttribute("shoremap", string.Join(";", seenMap.Select(e => $"{e.Key}:{e.Value.Type}:{(e.Value.Radiated ? 1 : 0)}:{e.Value.Name.Replace(":", " ").Replace(";", " ")}"))));

    internal static void Load(System.Xml.Linq.XElement? element)
    {
        seenMap.Clear();
        mapEvents.Clear();
        foreach (var part in (element?.Attribute("shoremap")?.Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = part.Split(':');
            if (f.Length >= 3 && int.TryParse(f[0], out var i)) seenMap[i] = (f[1], f[2] == "1", f.Length > 3 ? f[3] : "");
        }
    }

    private static TalkShore.NewsKind MapKind(string id) => TalkShore.MapNews.First(k => k.Id == id);

    /// <summary>
    /// Compares the campaign map with how it was last seen: a location that changed its type (an outpost abandoned — «потеряна связь»,
    /// a city grown, a lair cleared, a new outpost, the Coalition's military moving in) or that Jupiter's radiation took becomes news
    /// for the next outpost, in the game's own words where it has them.
    /// </summary>
    private static void ScanMap()
    {
        if (GameMain.GameSession?.Campaign?.Map is not { } map) return;
        var first = seenMap.Count == 0;
        for (var i = 0; i < map.Locations.Count; i++)
        {
            var loc = map.Locations[i];
            var type = loc.Type?.Identifier.Value ?? "";
            var radiated = loc.IsCriticallyRadiated();
            var name = loc.DisplayName.Value;
            if (!first && seenMap.TryGetValue(i, out var was))
            {
                if (was.Type != type && type.Length > 0)
                {
                    var from = was.Type.ToLowerInvariant();
                    var to = type.ToLowerInvariant();
                    var tag = $"locationchange.{from}.changeto.{to}";
                    var told = TextManager.ContainsTag(tag)
                        ? TextManager.GetWithVariables(tag, ("[previousname]", was.Name.Length > 0 ? was.Name : name), ("[name]", name)).Value
                        : $"«{name}» теперь — {loc.Type?.Name.Value ?? type}.";
                    var kind = to.Contains("abandon") ? "map_abandoned" : to.Contains("city") ? "map_grew" : from.Contains("lair") ? "map_lair"
                        : to.Contains("military") ? "map_military" : to.Contains("research") || to.Contains("mine") ? "map_work"
                        : loc.Type?.HasOutpost == true ? "map_settled" : "map_abandoned";
                    mapEvents.Add((MapKind(kind), told, name));
                }
                if (!was.Radiated && radiated) mapEvents.Add((MapKind("map_radiation"), $"Излучение Юпитера накрыло «{name}». Станцию эвакуируют.", name));
            }
            seenMap[i] = (type, radiated, name);
        }
        if (mapEvents.Count > 0) Rkkf.Log($"карта: события с прошлого раза — {string.Join(" | ", mapEvents.Select(e => e.Told))}", null);
    }

    /// <summary>The area's missions, as the bar tells them: a sub sunk with cargo, pirates, a silent beacon, a monster.</summary>
    private static IEnumerable<(TalkShore.NewsKind Kind, string Told, string Station)> MissionNews()
    {
        var map = GameMain.GameSession?.Campaign?.Map;
        if (map is null) yield break;
        foreach (var loc in map.Locations.Where(l => l != map.CurrentLocation).OrderBy(_ => random.Next()))
            foreach (var m in loc.AvailableMissions.Where(m => m.Prefab.ShowInMenus))
            {
                var type = m.Prefab.Type.Value.ToLowerInvariant();
                var id = m.Prefab.Identifier.Value.ToLowerInvariant();
                var name = loc.DisplayName.Value;
                if (id.Contains("wreck") || type.Contains("salvage") && id.Contains("sub"))
                    yield return (MapKind("map_wreck"), $"У «{name}» затонула подлодка. Ищут, кто поднимет груз.", name);
                else if (type.Contains("pirate"))
                    yield return (MapKind("map_pirates"), $"У «{name}» хозяйничают пираты. За них награду объявили.", name);
                else if (type.Contains("beacon"))
                    yield return (MapKind("map_beacon"), $"Маяк у «{name}» замолчал. Лодки там ходят вслепую.", name);
                else if (type.Contains("monster") || type.Contains("nest"))
                    yield return (MapKind("map_monster"), $"У «{name}» опять твари. {m.Name.Value} — так и пишут в заявках.", name);
            }
    }

    /// <summary>The medic's business may start: he reached the merchant, or two minutes passed (then it is done by phone).</summary>
    internal static bool MedicReady => medicArrivedAt is not null || dockedFor >= ArriveTimeout || dockedFor < 0;

    /// <summary>How far the captain's business is put off: until he reaches the manager, at most two minutes.</summary>
    internal static float CaptainShift => captainArrivedAt ?? (dockedFor >= ArriveTimeout ? ArriveTimeout : 1e6f);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        var docked = GameMain.GameSession?.Campaign is not null && Level.IsLoadedOutpost && Outpost.Docked();
        if (docked)
        {
            if (dockedFor < 0) dockedFor = 0;
            dockedFor += deltaTime;
        }
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (docked && !issued && dockedFor >= 5) Issue(print);
        Chatter(print);
    }

    // ---------------------------------------------------------------- errands

    private static Character? Resident(Func<Character, bool> what) => Character.CharacterList
        .FirstOrDefault(c => c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.TeamID == CharacterTeamType.FriendlyNPC && what(c));

    private static string Npc(Character c) => c.Info?.HumanPrefabIds.NpcIdentifier.Value ?? "";

    private static void Issue(Action<string, Color?> print)
    {
        issued = true;
        var sub = Submarine.MainSub!;
        var subName = sub.Info?.DisplayName.Value ?? "";
        var manager = Resident(c => Npc(c).Contains("manager", StringComparison.OrdinalIgnoreCase));
        var merchant = Resident(c => Npc(c).Contains("merchantmed", StringComparison.OrdinalIgnoreCase)
            || c.MerchantIdentifier.Value.Contains("med", StringComparison.OrdinalIgnoreCase));
        if (Captain.Bot() is { AIController: HumanAIController cai } captain && manager is not null)
        {
            cai.ObjectiveManager.AddObjective(new ErrandObjective(captain, cai.ObjectiveManager, manager, sub.GetHulls(false).FirstOrDefault(h => h.DisplayName.Value.Contains("Пункт управления") || h.DisplayName.Value.Contains("ommand")),
                arrived: () =>
                {
                    captainArrivedAt = dockedFor;
                    Morale.Play([(captain, string.Format(Talk.Pick(random, TalkShore.CaptainToManager), captain.Name, subName)),
                        (manager, string.Format(Talk.Pick(random, TalkShore.ManagerToCaptain), captain.Name, subName)),
                        (captain, Talk.Pick(random, TalkShore.CaptainAfter))], "капитан у начальника станции", print);
                }, print));
            print($"стоянка: капитан {captain.Name} идёт к начальнику станции {manager.Name}", Color.LightBlue);
        }
        else captainArrivedAt = 0;   // no captain bot or no manager here: his business is not put off
        var medic = Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob("medicaldoctor"))
            .OrderByDescending(c => c.GetSkillLevel("medical".ToIdentifier())).FirstOrDefault();
        if (medic is { AIController: HumanAIController mai } && merchant is not null)
        {
            mai.ObjectiveManager.AddObjective(new ErrandObjective(medic, mai.ObjectiveManager, merchant, Logistics.FindMedbay(medic),
                arrived: () =>
                {
                    medicArrivedAt = dockedFor;
                    Morale.Play([(medic, string.Format(Talk.Pick(random, TalkShore.MedicToMerchant), medic.Name, subName)),
                        (merchant, Talk.Pick(random, TalkShore.MerchantToMedic)),
                        (medic, Talk.Pick(random, TalkShore.MedicAfter))], "медик у торговца лекарствами", print);
                }, print));
            print($"стоянка: медик {medic.Name} идёт к торговцу лекарствами {merchant.Name}", Color.LightBlue);
        }
        else medicArrivedAt = 0;
    }

    /// <summary>Time to go back aboard: five minutes before the captain undocks.</summary>
    internal static bool TimeToReturn => dockedFor >= Captain.StopSeconds - ReturnBeforeDeparture;

    // ---------------------------------------------------------------- talk

    private static IEnumerable<Character> OurBots() => Character.CharacterList
        .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && !Morale.Talking.Contains(c.ID));

    private static IEnumerable<Character> Residents() => Character.CharacterList
        .Where(c => c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.TeamID == CharacterTeamType.FriendlyNPC && !c.IsHostile()
            && c.ActiveConversation is null && !Morale.Talking.Contains(c.ID));

    private static bool OnOutpost(Character c) => c.Submarine is { Info.IsOutpost: true };

    private static void Chatter(Action<string, Color?> print)
    {
        if (!Level.IsLoadedOutpost || Morale.Busy || Readiness.Current >= Readiness.Grade.Повышенная) return;
        talkTimer -= 1;
        if (talkTimer > 0) return;
        talkTimer = 40 + random.Next(40);
        MakeNews();
        var ours = OurBots().Where(OnOutpost).ToList();
        var locals = Residents().ToList();
        var roll = random.NextDouble();
        if (roll < 0.45 && Pair(ours, locals, 350) is { } cr) CrewWithResident(cr.A, cr.B, print);
        else if (roll < 0.75 && Pair(locals, locals, 300) is { } rr) Morale.Play(Scene(TalkShore.ResidentScenes[random.Next(TalkShore.ResidentScenes.Length)], rr.A, rr.B), "жители станции болтают", print);
        else if (Pair(ours, ours, 400) is { } cc) CrewAmongThemselves(cc.A, cc.B, ours, print);
    }

    private static (Character A, Character B)? Pair(List<Character> first, List<Character> second, float range)
    {
        foreach (var a in first.OrderBy(_ => random.Next()))
            if (second.Where(b => b != a && a.CurrentHull is not null && b.CurrentHull == a.CurrentHull && Vector2.Distance(a.WorldPosition, b.WorldPosition) < range)
                    .OrderBy(_ => random.Next()).FirstOrDefault() is { } b)
                return (a, b);
        return null;
    }

    private static List<(Character, string)> Scene(string[] lines, Character a, Character b) =>
        lines.Select((l, i) => (i % 2 == 0 ? a : b, l)).ToList();

    private static bool StolenThisStop() => Item.ItemList.Any(i => !i.Removed && Inspection.Forbidden(i));

    private static void CrewWithResident(Character ours, Character local, Action<string, Color?> print)
    {
        var script = new List<(Character, string)>();
        var unheard = news.Where(n => !Tales.Knows(ours, n.Told)).ToList();
        if (unheard.Count > 0 && random.NextDouble() < 0.6)
        {
            var n = unheard[random.Next(unheard.Count)];
            script.Add((local, n.Kind.Id.StartsWith("map_") ? "Слыхали? " + n.Told : n.Told));
            script.Add((ours, Talk.Pick(random, TalkShore.NewsHeard)));
            Tales.Hear("news", n.Kind.Id, n.Told, [ours], n.Station);
            Morale.Play(script, $"новость в баре: {n.Kind.Id}", print);
            return;
        }
        if (StolenThisStop() && random.NextDouble() < 0.5)
        {
            script.Add((local, Talk.Pick(random, TalkShore.ResidentTheft)));
            script.Add((ours, Talk.Pick(random, TalkShore.CrewTheftReply)));
            Morale.Play(script, "жители о краже", print);
            return;
        }
        script.Add((local, Talk.Pick(random, TalkShore.ResidentHello)));
        script.Add((ours, Talk.Pick(random, TalkShore.CrewToResident)));
        script.Add((local, Talk.Pick(random, TalkShore.ResidentLife)));
        Morale.Play(script, "разговор с жителем станции", print);
    }

    private static void CrewAmongThemselves(Character a, Character b, List<Character> ours, Action<string, Color?> print)
    {
        // A news one of them heard: argued over by everyone near, each by his politics.
        var known = news.Where(n => Tales.Knows(a, n.Told) && !Tales.Knows(b, n.Told)).ToList();
        if (known.Count > 0)
        {
            var n = known[random.Next(known.Count)];
            var others = ours.Where(o => o != a && o.CurrentHull == a.CurrentHull && Vector2.Distance(o.WorldPosition, a.WorldPosition) < 450).Take(3).ToList();
            Morale.Play(Discussion(n.Kind, n.Told, n.Station, a, others), $"обсуждают новость: {n.Kind.Id}", print);
            Tales.Hear("news", n.Kind.Id, n.Told, others, n.Station);
            return;
        }
        // Loot from the outpost's stores, bragged about.
        if (Barter.HasLoot(a) && random.NextDouble() < 0.5)
        {
            Morale.Play([(a, Talk.Pick(random, TalkShore.CrewBrag)), (b, Talk.Pick(random, TalkShore.CrewBragReply))], "хвастается добычей", print);
            return;
        }
        Morale.Play(Scene(TalkShore.CrewScenes[random.Next(TalkShore.CrewScenes.Length)], a, b), "о станции", print);
    }

    /// <summary>The teller tells it; each listener answers by his side (or plainly); the teller has the last word by his.</summary>
    internal static List<(Character, string)> Discussion(TalkShore.NewsKind kind, string told, string station, Character teller, List<Character> listeners)
    {
        string Opinion(Character c)
        {
            var side = Morale.Of(c).Side;
            var lines = kind.BySide.TryGetValue(side, out var own) ? own : kind.Plain;
            return string.Format(Talk.Pick(random, lines), station);
        }
        var script = new List<(Character, string)> { (teller, string.Format(Talk.Pick(random, TalkShore.NewsRetell), told)) };
        foreach (var l in listeners) script.Add((l, Opinion(l)));
        if (listeners.Count > 0) script.Add((teller, Opinion(teller)));
        return script;
    }

    private static void MakeNews()
    {
        if (newsMade) return;
        newsMade = true;
        var here = GameMain.GameSession?.Campaign?.Map?.CurrentLocation;
        var names = GameMain.GameSession?.Campaign?.Map?.Locations.Where(l => l != here && l.Type?.HasOutpost == true)
            .Select(l => l.DisplayName.Value).Where(n => n.Length > 0).ToList() ?? new();
        if (names.Count < 2) names = TalkShore.StationFallback.ToList();
        // The real ones first: what happened on the map since the last look, then the area's missions; made-up stories only to fill up.
        news.AddRange(mapEvents.Take(3));
        mapEvents.Clear();
        foreach (var m in MissionNews().GroupBy(m => m.Kind.Id).Select(g => g.First()).Take(Math.Max(0, 3 - news.Count))) news.Add(m);
        foreach (var kind in TalkShore.News.OrderBy(_ => random.Next()).Take(Math.Max(0, 2 - news.Count)))
        {
            var station = names[random.Next(names.Count)];
            news.Add((kind, string.Format(Talk.Pick(random, kind.Tell), station), station));
        }
        Rkkf.Log($"стоянка: новости в баре — {string.Join(" | ", news.Select(n => n.Told))}", null);
    }
}

/// <summary>Goes to an outpost person, says his piece there, waits nearby, and goes back aboard five minutes before undocking.</summary>
internal sealed class ErrandObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics errand".ToIdentifier();
    protected override bool AllowInAnySub => true;

    private readonly Character target;
    private readonly Hull? home;
    private readonly Action arrived;
    private readonly Action<string, Color?> print;
    private AIObjectiveGoTo? walk;
    private bool there, returning;
    private float elapsed;

    internal ErrandObjective(Character character, AIObjectiveManager manager, Character target, Hull? home, Action arrived, Action<string, Color?> print)
        : base(character, manager, priorityModifier: 1)
    {
        this.target = target;
        this.home = home;
        this.arrived = arrived;
        this.print = print;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Walking: above idling and chores; waiting there: low, so any real work comes first.
        Priority = Abandon || IsCompleted ? 0 : there && !returning ? 15 : 45;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (!Outpost.Docked()) { IsCompleted = true; return; }
        if (!returning && (Shore.TimeToReturn || target.Removed || target.IsDead || !there && elapsed > 150))
        {
            returning = true;
            RemoveSubObjective(ref walk);
            if (there) character.Speak(Talk.Pick(new Random(), TalkShore.BackAboard), identifier: $"ntcslogistics.backaboard.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"стоянка: {character.Name} возвращается на борт", null);
        }
        if (returning)
        {
            var sub = Submarine.MainSub;
            var dest = home is { Removed: false } ? home : sub?.GetHulls(false).FirstOrDefault();
            if (dest is null || character.Submarine == sub && Vector2.Distance(character.WorldPosition, dest.WorldPosition) < 200) { IsCompleted = true; return; }
            if (!subObjectives.Any())
                TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(dest, character, objectiveManager) { CloseEnough = 150 },
                    onCompleted: () => { RemoveSubObjective(ref walk); IsCompleted = true; }, onAbandon: () => { RemoveSubObjective(ref walk); IsCompleted = true; });
            return;
        }
        if (Vector2.Distance(character.WorldPosition, target.WorldPosition) > 140)
        {
            if (!subObjectives.Any())
                TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 110 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => RemoveSubObjective(ref walk));
            return;
        }
        if (!there)
        {
            there = true;
            RemoveSubObjective(ref walk);
            arrived();
        }
        character.AIController.SteeringManager.Reset();
    }
}
