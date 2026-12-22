using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Each bot's character: two or three traits for life, given when he is first seen and kept with the campaign. Players have their
/// own.
/// <list type="bullet">
/// <item>храбрец — fears grow in him at a third of the usual rate, scares strain him less, he curses but stands;</item>
/// <item>трус — fears grow faster, scares strain him more, he shrieks;</item>
/// <item>болтун — starts conversations three times as often and speaks up at every turn; молчун — seldom opens his mouth and
/// answers in a word;</item>
/// <item>пьяница — at a stop he drinks four times out of five (instead of one in three), and longs for a bottle at sea;</item>
/// <item>педант — notices every broken device, leak and mess and says so;</item>
/// <item>шутник — jokes, and a joke eases the room (stress −3 for those who hear it); gallows humour in danger;</item>
/// <item>ворчун — grumbles, swears more, is harder to please (the meeting's vote);</item>
/// <item>набожный — prays in danger and at the wakes; the RKKF men tease him;</item>
/// <item>товарищ — first to help without an order, shares, votes kindly.</item>
/// </list>
/// Now and then, when it is calm, one of them says something in his character, and whoever is in the room answers in his.
/// </summary>
[KeepNames]
internal static class Nature
{
    internal static readonly string[] All = ["brave", "coward", "chatty", "silent", "drunkard", "pedant", "joker", "grumbler", "pious", "comrade"];

    private static readonly Dictionary<string, string> Names = new()
    {
        ["brave"] = "храбрец", ["coward"] = "трус", ["chatty"] = "болтун", ["silent"] = "молчун", ["drunkard"] = "пьяница",
        ["pedant"] = "педант", ["joker"] = "шутник", ["grumbler"] = "ворчун", ["pious"] = "набожный", ["comrade"] = "товарищ",
    };

    private static readonly (string, string)[] Opposites = [("brave", "coward"), ("chatty", "silent")];

    private static readonly Dictionary<string, List<string>> traits = new();
    private static readonly Random random = new();
    private static float sayTimer = 60;
    private static readonly Dictionary<ushort, double> lastSaid = new();
    private static Action<string, Color?> log = (_, _) => { };

    internal static string TraitName(string t) => Names.GetValueOrDefault(t, t);

    internal static IReadOnlyList<string> Of(Character c)
    {
        if (!c.IsBot) return [];
        var key = Life.Key(c);
        if (traits.TryGetValue(key, out var list)) return list;
        list = new List<string>();
        var count = random.NextDouble() < 0.5 ? 2 : 3;
        foreach (var t in All.OrderBy(_ => random.Next()))
        {
            if (list.Count >= count) break;
            if (Opposites.Any(o => o.Item1 == t && list.Contains(o.Item2) || o.Item2 == t && list.Contains(o.Item1))) continue;
            list.Add(t);
        }
        traits[key] = list;
        log($"характер: {c.Name} — {string.Join(", ", list.Select(TraitName))}", null);
        return list;
    }

    internal static bool Has(Character c, string t) => c.IsBot && Of(c).Contains(t);

    // ---------------------------------------------------------------- what the traits change

    /// <summary>How fast a fear takes hold in him.</summary>
    internal static double FearFactor(Character c) => Has(c, "brave") ? 0.35 : Has(c, "coward") ? 1.8 : 1;

    /// <summary>How hard a scare strains him (only scares: rest and talk ease everyone alike).</summary>
    internal static float StressFactor(Character c) => Has(c, "brave") ? 0.6f : Has(c, "coward") ? 1.35f : Has(c, "grumbler") ? 1.1f : 1;

    /// <summary>How eager he is to start a conversation.</summary>
    internal static double Chatty(Character c) => Has(c, "chatty") ? 3 : Has(c, "silent") ? 0.3 : Has(c, "joker") ? 1.5 : 1;

    /// <summary>His chance of a drink at a stop.</summary>
    internal static double DrinkChance(Character c, double usual) => Has(c, "drunkard") ? 0.8 : Has(c, "pious") ? usual * 0.5 : usual;

    /// <summary>How readily he gives what he has to someone in need.</summary>
    internal static float Helpfulness(Character c) => Has(c, "comrade") ? 2f : Has(c, "coward") ? 0.6f : Has(c, "grumbler") ? 0.8f : 1f;

    /// <summary>The tone of his reaction to a scare: a trait if he has one that speaks, else plain.</summary>
    internal static string Tone(Character c)
    {
        if (!c.IsBot) return "plain";
        var t = Of(c);
        var options = new List<string>();
        if (t.Contains("coward")) options.AddRange(["scared", "scared"]);
        if (t.Contains("brave")) options.AddRange(["brave", "brave"]);
        if (t.Contains("joker")) options.Add("joke");
        if (t.Contains("grumbler")) options.AddRange(["grumble", "grumble"]);
        if (t.Contains("pious")) options.Add("pray");
        if (t.Contains("silent")) options.Add("silent");
        options.Add("plain");
        return options[random.Next(options.Count)];
    }

    internal static void Reset()
    {
        sayTimer = 60 + random.Next(60);
        lastSaid.Clear();
    }

    // ---------------------------------------------------------------- speaking in character

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        foreach (var b in Life.Bots()) Of(b);
        sayTimer -= step;
        if (sayTimer > 0 || Morale.Busy || !Life.Calm(sub)) return;
        sayTimer = (Outpost.Docked() ? 50 : 90) + random.Next(90);
        var candidates = Life.Bots().Where(b => Morale.Free(b) && Of(b).Any(t => TalkLife.TraitSay.ContainsKey(t))
                && (!lastSaid.TryGetValue(b.ID, out var at) || Timing.TotalTime - at > 240))
            .OrderBy(b => random.NextDouble() / Chatty(b)).ToList();
        foreach (var a in candidates)
        {
            var trait = Of(a).Where(t => TalkLife.TraitSay.ContainsKey(t)).OrderBy(_ => random.Next()).First();
            string? line = trait switch
            {
                "pedant" => PedantLine(a, sub),
                "drunkard" when Outpost.Docked() => null,   // at a stop he drinks instead of talking about it
                _ => Talk.Pick(random, TalkLife.TraitSay[trait]),
            };
            if (line is null) continue;
            lastSaid[a.ID] = Timing.TotalTime;
            var script = new List<(Character, string)> { (a, line) };
            var b = Life.Bots().FirstOrDefault(o => o != a && Morale.Free(o) && Life.SameRoom(o, a));
            if (b is not null) script.Add((b, Reply(b, a, trait)));
            if (script.Count == 1) { a.Speak(line, identifier: $"ntcslogistics.trait.{a.ID}".ToIdentifier(), minDurationBetweenSimilar: 60); log($"характер: {a.Name} ({TraitName(trait)}) — сам с собой", null); }
            else Morale.Play(script, $"характер: {a.Name} ({TraitName(trait)})", log);
            // A joke heard eases the room; a grumble sours it a little.
            if (trait == "joker") foreach (var h in Life.Bots().Where(h => h != a && Life.SameRoom(h, a))) Moods.AddStress(h, -3);
            if (trait == "grumbler") foreach (var h in Life.Bots().Where(h => h != a && Life.SameRoom(h, a) && !Has(h, "grumbler"))) Esteem.Adjust(h.Name, a.Name, -0.3f);
            return;
        }
    }

    /// <summary>The pedant names what is wrong where he stands, or grumbles in general.</summary>
    private static string PedantLine(Character a, Submarine sub)
    {
        var broken = Item.ItemList.FirstOrDefault(i => i.Submarine == sub && i.CurrentHull == a.CurrentHull && i.Repairables.Any()
            && i.ConditionPercentage < 50 && !i.Removed);
        if (broken is not null) return string.Format(Talk.Pick(random, TalkLife.PedantBroken), broken.Name);
        if (a.CurrentHull is { WaterPercentage: > 5 and < 40 }) return Talk.Pick(random, TalkLife.PedantWater);
        return Talk.Pick(random, TalkLife.TraitSay["pedant"]);
    }

    /// <summary>The answer of the one who heard: by what he thinks of the speaker and by his own character.</summary>
    internal static string Reply(Character b, Character a, string trait)
    {
        var op = Esteem.Of(b.Name, a.Name);
        if (Has(b, "silent")) return Talk.Pick(random, TalkLife.SilentReply);
        if (trait == "pious" && Morale.Of(b).Side == "rkkf" && random.NextDouble() < 0.6) return Talk.Pick(random, TalkLife.PiousRedReply);
        if (TalkLife.TraitReply.TryGetValue(trait, out var byTrait) && random.NextDouble() < 0.6)
        {
            var set = op <= -30 ? byTrait.Cold : byTrait.Warm;
            return Talk.Pick(random, set);
        }
        if (Has(b, "joker")) return Talk.Pick(random, TalkLife.JokerReply);
        if (Has(b, "grumbler")) return Talk.Pick(random, TalkLife.GrumblerReply);
        return Talk.Pick(random, op <= -30 ? TalkLife.ColdReply : TalkLife.WarmReply);
    }

    // ---------------------------------------------------------------- save, console

    internal static IEnumerable<string> Describe()
    {
        yield return "характеры:";
        foreach (var b in Life.Bots()) yield return $"  {b.Name}: {string.Join(", ", Of(b).Select(TraitName))}";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("nature");
        foreach (var (k, t) in traits) e.Add(new XElement("n", new XAttribute("key", k), string.Join("|", t)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        traits.Clear();
        if (root?.Element("nature") is not { } e) return;
        foreach (var x in e.Elements("n"))
            traits[(string?)x.Attribute("key") ?? ""] = x.Value.Split('|', StringSplitOptions.RemoveEmptyEntries).Where(All.Contains).ToList();
    }
}
