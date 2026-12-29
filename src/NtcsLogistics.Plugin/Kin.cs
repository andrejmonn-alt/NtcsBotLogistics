using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Kin at the stations. Some of our bots (three in five) have someone at an outpost of this campaign's map — a mother, a brother, a
/// wife… — kept with the campaign.
/// <list type="bullet">
/// <item>At that station: once free, he goes to one of the residents (his kin, of the right sex where one can be found) and they
/// talk; the visit eases him a lot (stress −25).</item>
/// <item>At sea, when it is calm, he speaks of them now and then.</item>
/// <item>He dies: the medic's ship's log notes whom to tell and where. At that station later, a crewmate who thought well of him
/// (or the captain) goes to the kin and tells how he died, in plain words; the kin grieves.</item>
/// <item>Dying but still conscious, he asks a player beside him (whom he likes) to carry a thing of his, or a word, to them. At that
/// station the kin comes up to that player.</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Kin
{
    private sealed class Relative
    {
        internal string Relation = "", Name = "", Station = "";
        internal bool Dead, Told;
        internal string Cause = "", DeadName = "";
        /// <summary>His last words: the player who heard them (<see cref="Life.Key"/>), and the thing given to him for the kin (may be none).</summary>
        internal string Heir = "", Thing = "", ThingName = "";
    }

    private static readonly (string Relation, bool Female)[] Relations =
    [
        ("мать", true), ("отец", false), ("брат", false), ("сестра", true), ("жена", true), ("дед", false), ("бабушка", true), ("дядя", false), ("тётка", true),
    ];

    private static readonly string[] MaleNames = ["Пётр", "Михаил", "Иван", "Николай", "Степан", "Григорий", "Андрей", "Фёдор", "Алексей", "Василий", "Юрий", "Семён"];
    private static readonly string[] FemaleNames = ["Анна", "Мария", "Ольга", "Елена", "Наталья", "Вера", "Нина", "Галина", "Татьяна", "Людмила", "Зоя", "Дарья"];

    private static readonly Dictionary<string, Relative> kin = new();
    private static readonly HashSet<string> visitedThisStop = new(), noKin = new();
    private static readonly Random random = new();
    private static bool docked;
    private static double dockedAt;
    private static float mentionTimer = 300, visitTimer = 30;
    private static Action<string, Color?> log = (_, _) => { };

    private static bool Female(string relation) => Relations.Any(r => r.Relation == relation && r.Female);

    private static string Here() => GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.DisplayName.Value ?? "";

    private static Relative? Of(Character c)
    {
        var key = Life.Key(c);
        if (kin.TryGetValue(key, out var r)) return r;
        if (noKin.Contains(key)) return null;
        var stations = GameMain.GameSession?.Campaign?.Map?.Locations.Where(l => l.Type?.HasOutpost == true).Select(l => l.DisplayName.Value)
            .Where(n => n.Length > 0).ToList();
        if (stations is not { Count: > 0 } || random.NextDouble() > 0.6) { noKin.Add(key); return null; }
        var (rel, female) = Relations[random.Next(Relations.Length)];
        r = new Relative { Relation = rel, Name = (female ? FemaleNames : MaleNames)[random.Next(12)], Station = stations[random.Next(stations.Count)] };
        kin[key] = r;
        log($"родня: у {c.Name} — {rel} {r.Name}, станция «{r.Station}»", null);
        return r;
    }

    internal static void Reset()
    {
        mentionTimer = 300 + random.Next(300);
        visitTimer = 30;
        spoken.Clear();
    }

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        if (GameMain.GameSession?.Campaign is null) return;   // the mission mode: no map, no kin
        foreach (var b in Life.Bots()) Of(b);
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) { dockedAt = Timing.TotalTime; visitedThisStop.Clear(); Survived(); }
        docked = nowDocked;
        if (nowDocked)
        {
            visitTimer -= step;
            if (visitTimer <= 0 && Timing.TotalTime - dockedAt > 40) { visitTimer = 30; Visits(); }
            return;
        }
        mentionTimer -= step;
        if (mentionTimer > 0 || Morale.Busy || !Life.Calm(sub)) return;
        mentionTimer = 500 + random.Next(500);
        Mention();
    }

    private static IEnumerable<Character> Residents()
    {
        var outpost = Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost);
        if (outpost is null) return [];
        return Character.CharacterList.Where(g => !g.IsDead && !g.IsIncapacitated && g.IsHuman && g.TeamID == CharacterTeamType.FriendlyNPC
            && g.Submarine == outpost && g.AIController is HumanAIController && !Inspection.Armed(g) && !Morale.Talking.Contains(g.ID));
    }

    private static Character? KinAmong(string relation)
    {
        var female = Female(relation);
        var all = Residents().ToList();
        return all.Where(r => r.Info?.IsFemale == female).OrderBy(_ => random.Next()).FirstOrDefault() ?? all.OrderBy(_ => random.Next()).FirstOrDefault();
    }

    private static void Visits()
    {
        var here = Here();
        if (here.Length == 0 || Morale.Busy) return;
        // The living visit theirs.
        foreach (var b in Life.Bots().Where(b => Morale.Free(b) && !visitedThisStop.Contains(Life.Key(b))))
        {
            if (Of(b) is not { Dead: false } r || r.Station != here) continue;
            if (KinAmong(r.Relation) is not { } relative || b.AIController is not HumanAIController ai) continue;
            visitedThisStop.Add(Life.Key(b));
            var obj = new GatherObjective(b, ai.ObjectiveManager, null, relative, priority: 22, maxTime: 150);
            obj.OnArrive = () =>
            {
                if (Morale.Busy) return;
                var rel = r.Relation;
                var script = new List<(Character, string)>
                {
                    (b, string.Format(Talk.Pick(random, TalkLife.KinHello[rel]), r.Name)),
                    (relative, string.Format(Talk.Pick(random, TalkLife.KinAnswer[Female(rel) ? "f" : "m"]), Ranks.Bare(b).Split(' ')[0], Ranks.Title(b, Ranks.Of(b)).ToLowerInvariant())),
                    (b, Talk.Pick(random, TalkLife.KinTalk)),
                    (relative, Talk.Pick(random, TalkLife.KinFarewell)),
                };
                Morale.Play(script, $"родня: {b.Name} у родных — {rel} {r.Name}", log);
                Moods.AddStress(b, -25);
                obj.ReleaseAt(Timing.TotalTime + 30);
            };
            ai.ObjectiveManager.AddObjective(obj);
            log($"родня: {b.Name} идёт к родным ({r.Relation} {r.Name}) — «{here}»", null);
            return;
        }
        if (Heirs(here)) return;
        // The news of a death, brought to the kin (by the one he asked, if that player is here).
        foreach (var (key, r) in kin.Where(k => k.Value.Dead && !k.Value.Told && k.Value.Station == here && Pastime.ByKey(k.Value.Heir) is null).ToList())
        {
            var teller = Life.Bots().Where(b => Morale.Free(b)).OrderByDescending(b => Esteem.Of(b.Name, r.DeadName)).FirstOrDefault();
            if (teller is null || Esteem.Of(teller.Name, r.DeadName) < -20 && !teller.HasJob("captain")) teller = Captain.Bot() is { } cap && Morale.Free(cap) ? cap : teller;
            if (teller?.AIController is not HumanAIController ai || KinAmong(r.Relation) is not { } relative) continue;
            r.Told = true;
            var obj = new GatherObjective(teller, ai.ObjectiveManager, null, relative, priority: 24, maxTime: 150);
            obj.OnArrive = () =>
            {
                var script = new List<(Character, string)>
                {
                    (teller, string.Format(Talk.Pick(random, TalkLife.KinNewsOpen), r.Relation, r.Name, Ranks.Strip(r.DeadName))),
                    (teller, string.Format(Talk.Pick(random, TalkLife.KinNewsHow), r.Cause)),
                    (relative, Talk.Pick(random, TalkLife.KinGrief)),
                    (teller, Talk.Pick(random, TalkLife.KinNewsClose)),
                };
                Morale.Play(script, $"родня: {teller.Name} несёт весть о гибели {r.DeadName} — {r.Relation} {r.Name}", log);
                Moods.AddStress(teller, 10);
                obj.ReleaseAt(Timing.TotalTime + 30);
            };
            ai.ObjectiveManager.AddObjective(obj);
            log($"родня: {teller.Name} идёт известить родных {r.DeadName} ({r.Relation} {r.Name})", Color.Orange);
            return;
        }
    }

    // ---------------------------------------------------------------- last words

    private static readonly HashSet<string> spoken = new();

    /// <summary>Every 2 s: one of ours near death, still conscious, with kin somewhere and a player he likes beside him.</summary>
    internal static void LastWords(Action<string, Color?> print)
    {
        if (!Pastime.Campaign) return;
        foreach (var b in Life.Bots())
        {
            if (b.HealthPercentage > 25 || b.IsIncapacitated || b.CurrentHull is null || spoken.Contains(Life.Key(b))) continue;
            if (Of(b) is not { Dead: false } r) continue;
            var player = Life.Crew().Where(p => !p.IsBot && Life.Able(p) && Life.SameRoom(p, b, 500) && Esteem.Of(b.Name, p.Name) >= 20)
                .OrderByDescending(p => Esteem.Of(b.Name, p.Name)).FirstOrDefault();
            if (player is null) continue;
            spoken.Add(Life.Key(b));
            r.Heir = Life.Key(player);
            r.Thing = r.ThingName = "";
            var thing = b.Inventory?.AllItems.FirstOrDefault(i => Pastime.Trifle(b, i));
            if (thing is not null && Pastime.Pass(thing, player)) { r.Thing = thing.Prefab.Identifier.Value; r.ThingName = thing.Name; }
            Pastime.Say(b, Pastime.Line(r.Thing.Length > 0 ? TalkPastime.WillThing : TalkPastime.WillWord, player.Name, r.Relation, r.Name, r.Station, r.ThingName));
            Ustav.Notice(player, $"{Ranks.Bare(b)} просит, если он умрёт: станция «{r.Station}», {r.Relation} — {r.Name}." + (r.Thing.Length > 0 ? $" Передать: «{r.ThingName}» (уже у вас)." : " Рассказать о нём."));
            print($"последние слова: {b.Name} → {player.Name}: {r.Relation} {r.Name}, «{r.Station}», {(r.Thing.Length > 0 ? r.ThingName : "на словах")}", Color.Orange);
            return;
        }
    }

    /// <summary>At a stop: those who said their last words too early.</summary>
    private static void Survived()
    {
        foreach (var (key, r) in kin.Where(k => !k.Value.Dead && k.Value.Heir.Length > 0).ToList())
        {
            if (Pastime.ByKey(key) is { } b && Pastime.ByKey(r.Heir) is { } p)
            {
                Esteem.Adjust(b.Name, p.Name, 6);
                Pastime.Say(b, Pastime.Line(TalkPastime.WillAlive, p.Name), 10);
            }
            r.Heir = r.Thing = r.ThingName = "";
        }
    }

    /// <summary>The dead man's kin comes up to the player he asked (once that player is ashore).</summary>
    private static bool Heirs(string here)
    {
        foreach (var (_, r) in kin.Where(k => k.Value is { Dead: true, Told: false, Heir.Length: > 0 } && k.Value.Station == here).ToList())
        {
            if (Pastime.ByKey(r.Heir) is not { } player || !Life.Able(player) || player.Submarine is not { Info.IsOutpost: true }) continue;
            if (KinAmong(r.Relation) is not { } relative) continue;
            return Pastime.GoTo(relative, player, () =>
            {
                if (r.Told) return;
                r.Told = true;
                var thing = r.Thing.Length > 0 ? player.Inventory?.FindItemByIdentifier(r.Thing.ToIdentifier(), recursive: true) : null;
                var name = thing?.Name ?? "";
                if (thing is not null && relative.Inventory?.TryPutItem(thing, relative, CharacterInventory.AnySlot) != true) Entity.Spawner?.AddItemToRemoveQueue(thing);
                var kept = r.Thing.Length == 0 || thing is not null;
                Morale.Play([(relative, Pastime.Line(TalkPastime.WillAsk, Ranks.Strip(r.DeadName))),
                    (relative, Pastime.Line(thing is not null ? TalkPastime.WillGiven : kept ? TalkPastime.WillHeard : TalkPastime.WillEmpty, name))],
                    $"последняя воля {r.DeadName}: {(kept ? "исполнена" : "вещь не передана")} ({player.Name})", log);
                // Those who were fond of him hear how it was done.
                foreach (var b in Life.Bots().Where(b => Esteem.Of(b.Name, r.DeadName) >= 10)) Esteem.Adjust(b.Name, player.Name, kept ? 8 : -5);
                Ustav.Notice(player, kept ? $"Последняя воля исполнена: {Ranks.Strip(r.DeadName)}." : $"Вы не сохранили вещь, которую просил передать {Ranks.Strip(r.DeadName)}.");
            }, 150);
        }
        return false;
    }

    private static void Mention()
    {
        foreach (var b in Life.Bots().Where(Morale.Free).OrderBy(_ => random.Next()))
        {
            if (Of(b) is not { Dead: false } r) continue;
            var line = string.Format(Talk.Pick(random, TalkLife.KinMention[r.Relation]), r.Name, r.Station);
            var listener = Life.Bots().FirstOrDefault(o => o != b && Morale.Free(o) && Life.SameRoom(o, b));
            if (listener is null) continue;
            Morale.Play([(b, line), (listener, Talk.Pick(random, TalkLife.KinMentionReply))], $"родня: {b.Name} вспоминает родных ({r.Relation})", log);
            return;
        }
    }

    /// <summary>From the ship's log: he died. The kin are to be told; the line for the log.</summary>
    internal static string? OnDeath(Character dead, string lay)
    {
        if (!dead.IsBot || Of(dead) is not { } r || r.Dead) return null;
        r.Dead = true;
        r.Cause = lay;
        r.DeadName = dead.Name;
        return $"Известить родных: {r.Relation} — {r.Name}, станция «{r.Station}».";
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        if (kin.Count == 0) yield break;
        yield return "родня:";
        foreach (var (k, r) in kin) yield return $"  {k}: {r.Relation} {r.Name}, «{r.Station}»{(r.Dead ? $" — погиб ({r.Cause}){(r.Told ? ", родные извещены" : ", не извещены")}" : "")}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("kin", new XAttribute("none", string.Join("|", noKin)));
        foreach (var (k, r) in kin)
            e.Add(new XElement("k", new XAttribute("key", k), new XAttribute("rel", r.Relation), new XAttribute("name", r.Name), new XAttribute("station", r.Station),
                new XAttribute("dead", r.Dead), new XAttribute("told", r.Told), new XAttribute("cause", r.Cause), new XAttribute("deadname", r.DeadName),
                new XAttribute("heir", r.Heir), new XAttribute("thing", r.Thing), new XAttribute("thingname", r.ThingName)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        kin.Clear();
        noKin.Clear();
        docked = false;
        if (root?.Element("kin") is not { } e) return;
        foreach (var n in ((string?)e.Attribute("none") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)) noKin.Add(n);
        foreach (var x in e.Elements("k"))
            kin[(string?)x.Attribute("key") ?? ""] = new Relative
            {
                Relation = (string?)x.Attribute("rel") ?? "мать", Name = (string?)x.Attribute("name") ?? "", Station = (string?)x.Attribute("station") ?? "",
                Dead = (bool?)x.Attribute("dead") ?? false, Told = (bool?)x.Attribute("told") ?? false,
                Cause = (string?)x.Attribute("cause") ?? "", DeadName = (string?)x.Attribute("deadname") ?? "",
                Heir = (string?)x.Attribute("heir") ?? "", Thing = (string?)x.Attribute("thing") ?? "", ThingName = (string?)x.Attribute("thingname") ?? "",
            };
    }
}
