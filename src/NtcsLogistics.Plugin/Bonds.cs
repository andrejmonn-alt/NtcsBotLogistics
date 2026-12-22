using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Friendship and enmity between two, beyond the opinions (<see cref="Esteem"/>) and the visits and quarrels (<see cref="Collective"/>):
/// <list type="bullet">
/// <item>Shared hardship: two caught in the same room by the same trouble (flooding, fire, a monster at the hull, near death) within
/// a minute of each other remember it together — each thinks better of the other (+4), and later, when it is calm, one reminds
/// the other: «помнишь, как нас в балласте залило?» Kept with the campaign (the last six per pair).</item>
/// <item>Friends (both +50) tease each other kindly when they meet in a room; enemies (both −40) snipe, with a word stronger than
/// it should be (each a little worse).</item>
/// <item>At each stop, character and convictions pull people a little: a joker and a grumbler grate on each other, a chatterbox
/// tires a silent man, two drinkers get on, a comrade warms to everyone, men of one side draw together, of hostile sides apart.</item>
/// <item>A friend under attack nearby: «держись за мной!»; a friend's death hits harder (already in <see cref="Morale"/>).</item>
/// </list>
/// </summary>
[KeepNames]
internal static class Bonds
{
    internal sealed record Memory(string Kind, string Place);

    private static readonly Dictionary<(string, string), List<Memory>> memories = new();
    private static readonly List<(string Key, string Kind, string Place, double At)> recent = new();
    private static readonly Random random = new();
    private static float recallTimer = 150, banterTimer = 100;
    private static bool docked;
    private static readonly Dictionary<(string, string), double> spokeAt = new();
    private static Action<string, Color?> log = (_, _) => { };

    private static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);

    internal static float Mutual(Character a, Character b) =>
        b.IsBot ? Math.Min(Esteem.Of(a.Name, b.Name), Esteem.Of(b.Name, a.Name)) : Esteem.Of(a.Name, b.Name);

    internal static bool Friends(Character a, Character b) => Mutual(a, b) >= 50;

    internal static bool Enemies(Character a, Character b) => a.IsBot && b.IsBot && Esteem.Of(a.Name, b.Name) <= -40 && Esteem.Of(b.Name, a.Name) <= -40;

    internal static void Reset()
    {
        recent.Clear();
        recallTimer = 150 + random.Next(120);
        banterTimer = 100 + random.Next(80);
    }

    /// <summary>From <see cref="Morale"/>: he went through a hardship here. Another one who went through the same here within a minute — a shared memory.</summary>
    internal static void Experienced(Character c, string kind, string place)
    {
        if (!c.IsBot || !c.IsOurCrew()) return;
        var k = kind switch { "flood" or "drowning" => "flood", "fire" or "burn" => "fire", "monsters" => "monsters", "neardeath" => "neardeath", _ => null };
        if (k is null || string.IsNullOrEmpty(place)) return;
        var key = Life.Key(c);
        var now = Timing.TotalTime;
        recent.RemoveAll(r => now - r.At > 60);
        foreach (var r in recent.Where(r => r.Kind == k && r.Key != key && (r.Place == place || k == "neardeath")).ToList())
        {
            var pair = Pair(key, r.Key);
            var list = memories.TryGetValue(pair, out var l) ? l : memories[pair] = new();
            if (list.Any(m => m.Kind == k && m.Place == place)) continue;
            list.Add(new Memory(k, place));
            if (list.Count > 6) list.RemoveAt(0);
            if (Character.CharacterList.FirstOrDefault(o => !o.Removed && Life.Key(o) == r.Key) is { } other)
            {
                Esteem.Adjust(c.Name, other.Name, 4);
                Esteem.Adjust(other.Name, c.Name, 4);
                log($"связи: {c.Name} и {other.Name} вместе пережили — {KindName(k)} ({place})", Color.LightGreen);
            }
        }
        recent.Add((key, k, place, now));
    }

    private static string KindName(string k) => k switch { "flood" => "затопление", "fire" => "пожар", "monsters" => "тварь у борта", _ => "были на волосок" };

    // ---------------------------------------------------------------- the loop

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        var nowDocked = Outpost.Docked();
        if (nowDocked && !docked) Chemistry();
        docked = nowDocked;
        if (Morale.Busy || !Life.Calm(sub)) return;
        recallTimer -= step;
        banterTimer -= step;
        if (recallTimer <= 0 && Recall()) recallTimer = 140 + random.Next(160);
        else if (recallTimer <= 0) recallTimer = 30;
        if (banterTimer <= 0 && Banter()) banterTimer = 90 + random.Next(120);
        else if (banterTimer <= 0) banterTimer = 25;
    }

    private static IEnumerable<(Character A, Character B)> PairsInRooms()
    {
        var free = Life.Bots().Where(Morale.Free).ToList();
        for (var i = 0; i < free.Count; i++)
            for (var j = i + 1; j < free.Count; j++)
                if (Life.SameRoom(free[i], free[j])) yield return (free[i], free[j]);
    }

    /// <summary>One reminds the other of what they went through together.</summary>
    private static bool Recall()
    {
        foreach (var (a0, b0) in PairsInRooms().OrderBy(_ => random.Next()))
        {
            if (!memories.TryGetValue(Pair(Life.Key(a0), Life.Key(b0)), out var list) || list.Count == 0) continue;
            if (Esteem.Of(a0.Name, b0.Name) < -20) continue;
            var (a, b) = random.NextDouble() < Nature.Chatty(a0) / (Nature.Chatty(a0) + Nature.Chatty(b0)) ? (a0, b0) : (b0, a0);
            var m = list[random.Next(list.Count)];
            var script = new List<(Character, string)>
            {
                (a, string.Format(Talk.Pick(random, TalkLife.RecallOpen[m.Kind]), m.Place, Ranks.Surname(b))),
                (b, Talk.Pick(random, Nature.Has(b, "joker") ? TalkLife.RecallJoke : Nature.Has(b, "coward") ? TalkLife.RecallShudder : TalkLife.RecallReply)),
            };
            if (random.NextDouble() < 0.5) script.Add((a, Talk.Pick(random, TalkLife.RecallClose)));
            Morale.Play(script, $"вспоминают вместе: {KindName(m.Kind)} ({m.Place})", log);
            Esteem.Adjust(a.Name, b.Name, 0.5f);
            Esteem.Adjust(b.Name, a.Name, 0.5f);
            return true;
        }
        return false;
    }

    /// <summary>Friends tease, enemies snipe.</summary>
    private static bool Banter()
    {
        foreach (var (a0, b0) in PairsInRooms().OrderBy(_ => random.Next()))
        {
            var pair = Pair(Life.Key(a0), Life.Key(b0));
            if (spokeAt.TryGetValue(pair, out var at) && Timing.TotalTime - at < 400) continue;
            var (a, b) = random.NextDouble() < 0.5 ? (a0, b0) : (b0, a0);
            List<(Character, string)> script;
            string what;
            if (Friends(a, b))
            {
                script =
                [
                    (a, string.Format(Talk.Pick(random, TalkLife.FriendTease), Ranks.Surname(b))),
                    (b, string.Format(Talk.Pick(random, TalkLife.FriendTeaseBack), Ranks.Surname(a))),
                ];
                what = "друзья подначивают";
            }
            else if (Enemies(a, b))
            {
                script =
                [
                    (a, string.Format(Mat.Pick(random, TalkLife.EnemyBarb, TalkLife.EnemyBarbMat), Ranks.Surname(b))),
                    (b, string.Format(Mat.Pick(random, TalkLife.EnemyRetort, TalkLife.EnemyRetortMat), Ranks.Surname(a))),
                ];
                what = "враги огрызаются";
                Esteem.Adjust(a.Name, b.Name, -1);
                Esteem.Adjust(b.Name, a.Name, -1);
            }
            else continue;
            spokeAt[pair] = Timing.TotalTime;
            Morale.Play(script, what, log);
            return true;
        }
        return false;
    }

    /// <summary>At a stop: character and convictions draw people together or apart a little.</summary>
    private static void Chemistry()
    {
        var bots = Life.Bots().ToList();
        foreach (var a in bots)
            foreach (var b in bots)
            {
                if (a == b) continue;
                float d = 0;
                if (Nature.Has(a, "comrade")) d += 1;
                if (Nature.Has(a, "grumbler") && Nature.Has(b, "joker")) d -= 1;
                if (Nature.Has(a, "silent") && Nature.Has(b, "chatty")) d -= 1;
                if (Nature.Has(a, "drunkard") && Nature.Has(b, "drunkard")) d += 1.5f;
                if (Nature.Has(a, "pious") && Morale.Of(b).Side == "rkkf") d -= 0.5f;
                if (Nature.Has(a, "pedant") && Nature.Has(b, "drunkard")) d -= 1;
                var sa = Morale.Of(a).Side;
                var sb = Morale.Of(b).Side;
                if (sa != "none" && sa == sb) d += 0.7f;
                else if (Hostile(sa, sb)) d -= 0.7f;
                if (d != 0) Esteem.Adjust(a.Name, b.Name, d);
            }
    }

    internal static bool Hostile(string a, string b) =>
        (a, b) is ("rkkf", "coalition") or ("coalition", "rkkf") or ("separatists", "coalition") or ("coalition", "separatists")
            or ("huskcult", "clowns") or ("clowns", "huskcult") or ("huskcult", "coalition") or ("coalition", "huskcult");

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        if (memories.Count == 0) yield break;
        yield return "пережили вместе:";
        foreach (var ((a, b), list) in memories) yield return $"  {a} и {b}: {string.Join(", ", list.Select(m => $"{KindName(m.Kind)} ({m.Place})"))}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("bonds");
        foreach (var ((a, b), list) in memories)
        {
            var x = new XElement("pair", new XAttribute("a", a), new XAttribute("b", b));
            foreach (var m in list) x.Add(new XElement("m", new XAttribute("kind", m.Kind), new XAttribute("place", m.Place)));
            e.Add(x);
        }
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        memories.Clear();
        spokeAt.Clear();
        docked = false;
        if (root?.Element("bonds") is not { } e) return;
        foreach (var x in e.Elements("pair"))
            memories[((string?)x.Attribute("a") ?? "", (string?)x.Attribute("b") ?? "")] =
                x.Elements("m").Select(m => new Memory((string?)m.Attribute("kind") ?? "", (string?)m.Attribute("place") ?? "")).ToList();
    }
}

/// <summary>Swearing, by the settings: with it on, a strong word comes often; with it off, never.</summary>
internal static class Mat
{
    internal static string Pick(Random r, IReadOnlyList<string> clean, IReadOnlyList<string> mat, double share = 0.6) =>
        ModSettings.Swearing && mat.Count > 0 && (clean.Count == 0 || r.NextDouble() < share) ? mat[r.Next(mat.Count)] : clean[r.Next(clean.Count)];
}
