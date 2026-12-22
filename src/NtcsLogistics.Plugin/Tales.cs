using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// What the crew saw, retold. A death (from <see cref="ShipLog"/>), a good deed (from <see cref="Esteem"/>) or the bar's news (from
/// <see cref="Shore"/>) is remembered by those who saw or heard it; in calm moments a knower tells it to one who does not know, and
/// each retelling grows (four stages, from «I saw» to a legend). A good tale raises the man a little in the listener's eyes.
/// The bad deeds have their own rumours (<see cref="Collective"/>).
/// </summary>
internal static class Tales
{
    private static readonly Random random = new();
    private const float Range = 1200, TellRange = 600;

    private sealed class Tale
    {
        internal required string Kind;      // death, good, news
        internal required string Subject;   // a man's name, or the news kind
        internal required string Text;      // what happened (for news: the story as told)
        internal readonly HashSet<string> Knows = new();
        internal int Stage;
        internal int Told;
        internal string Station = "";
    }

    private static readonly List<Tale> tales = new();
    private static readonly HashSet<string> seen = new();
    private static float timer = 60;

    internal static void Reset() { tales.Clear(); seen.Clear(); timer = 60; }

    private static float purge;

    /// <summary>
    /// The round was rolled back (or a player respawned): someone «dead» is alive. Every memory of his death goes — the tales, the
    /// grief, the mourning list, the blame — so nobody buries a living man.
    /// </summary>
    private static void ForgetLiving()
    {
        var living = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew()).Select(c => c.Name).ToHashSet();
        if (living.Count == 0) return;
        tales.RemoveAll(t => t.Kind == "death" && living.Contains(t.Subject));
        seen.RemoveWhere(k => k.StartsWith("death|") && living.Contains(k.Split('|')[1]));
        Esteem.ForgetDeaths(living);
        Morale.ForgetLost(living);
        Collective.Unmourn(living);
    }

    private static IEnumerable<Character> Bots() => Character.CharacterList
        .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew());

    /// <summary>Something happened at <paramref name="where"/>: our men near enough (or in the same room) remember it.</summary>
    internal static void Witness(string kind, string subject, string text, Vector2 where, Hull? hull = null)
    {
        if (!seen.Add($"{kind}|{subject}|{text}")) return;
        var witnesses = Bots().Where(b => b.Name != subject && (Vector2.Distance(b.WorldPosition, where) < Range || hull is not null && b.CurrentHull == hull)).ToList();
        if (witnesses.Count == 0) return;
        var tale = new Tale { Kind = kind, Subject = subject, Text = text };
        foreach (var w in witnesses) tale.Knows.Add(w.Name);
        tales.Add(tale);
        if (tales.Count > 40) tales.RemoveAt(0);
    }

    /// <summary>Heard it (the bar's news): added to what these men know.</summary>
    internal static void Hear(string kind, string subject, string text, IEnumerable<Character> who, string station = "")
    {
        var tale = tales.FirstOrDefault(t => t.Kind == kind && t.Text == text);
        if (tale is null)
        {
            tale = new Tale { Kind = kind, Subject = subject, Text = text, Station = station };
            tales.Add(tale);
            seen.Add($"{kind}|{subject}|{text}");
        }
        foreach (var c in who) tale.Knows.Add(c.Name);
    }

    internal static bool Knows(Character c, string text) => tales.Any(t => t.Text == text && t.Knows.Contains(c.Name));

    /// <summary>In a calm moment (no alarm, nobody talking), a knower tells one who does not know.</summary>
    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        purge -= deltaTime;
        if (purge <= 0) { purge = 5; ForgetLiving(); }
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 45 + random.Next(60);
        if (tales.Count == 0 || Morale.Busy || Readiness.Current >= Readiness.Grade.Повышенная) return;
        if (Character.CharacterList.Any(c => c.IsHostile() && Submarine.MainSub is { } sub && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 3000)) return;
        var bots = Bots().Where(b => !Morale.Talking.Contains(b.ID)).ToList();
        foreach (var tale in tales.OrderBy(t => t.Told).ThenBy(_ => random.Next()))
        {
            var teller = bots.Where(b => tale.Knows.Contains(b.Name)).OrderBy(_ => random.Next()).FirstOrDefault(t =>
                bots.Any(l => !tale.Knows.Contains(l.Name) && l.Name != tale.Subject && Together(l, t)));
            if (teller is null) continue;
            var listeners = bots.Where(l => !tale.Knows.Contains(l.Name) && l.Name != tale.Subject && Together(l, teller)).Take(2).ToList();
            Tell(tale, teller, listeners, print);
            return;
        }
    }

    private static bool Together(Character a, Character b) =>
        a.CurrentHull is not null && a.CurrentHull == b.CurrentHull && Vector2.Distance(a.WorldPosition, b.WorldPosition) < TellRange;

    private static void Tell(Tale tale, Character teller, List<Character> listeners, Action<string, Color?> print)
    {
        List<(Character, string)> script;
        if (tale.Kind == "news" && TalkShore.News.Concat(TalkShore.MapNews).FirstOrDefault(n => n.Id == tale.Subject) is { } kind)
            script = Shore.Discussion(kind, tale.Text, tale.Station, teller, listeners);
        else
        {
            var stage = Math.Min(tale.Stage, 3);
            var lines = (tale.Kind == "death" ? TalkShore.DeathTale : TalkShore.GoodTale)[stage];
            script = [(teller, string.Format(Talk.Pick(random, lines), tale.Subject, tale.Text))];
            foreach (var l in listeners) script.Add((l, Talk.Pick(random, tale.Kind == "death" ? TalkShore.DeathReply : TalkShore.GoodReply)));
        }
        Morale.Play(script, $"байка ({tale.Kind}, ступень {tale.Stage}) про {tale.Subject}", print);
        foreach (var l in listeners) tale.Knows.Add(l.Name);
        tale.Stage++;
        tale.Told++;
        // A good tale: the man rises a little in the crew's eyes (capped per round).
        if (tale.Kind == "good" && Character.CharacterList.FirstOrDefault(c => c.Name == tale.Subject && !c.IsDead && c.IsOurCrew()) is { } hero)
            Esteem.Deed(hero, 1, "tale_good", $"о нём хорошо говорят: {tale.Text}", at: teller.WorldPosition, cap: 3);
    }
}
