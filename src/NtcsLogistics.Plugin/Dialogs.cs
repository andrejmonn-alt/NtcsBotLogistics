using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A person who has something to say: the game's own talk mark over his head, its own dialog when a player speaks to him, the words and the
/// answers from the mod (Rkkf/events.xml, ntcs_talk2 and ntcs_talk3). The players need nothing of the mod's code for it.
/// </summary>
internal static class Dialogs
{
    private static readonly Identifier Speaker = "ntcsspeaker".ToIdentifier(), Invoker = "ntcsinvoker".ToIdentifier();
    private static readonly System.Reflection.FieldInfo? Selected =
        typeof(ConversationAction).GetField("selectedOption", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private sealed class Open
    {
        internal required Character Who;
        internal required string Text;
        internal required string[] Options;
        internal required Action<int, Character?> Answered;
        internal ScriptedEvent? Event;
        internal int Tries;
        internal double Next;
    }

    private static readonly List<Open> open = new();
    private static double next;

    internal static void Reset() => open.Clear();

    internal static bool Has(Character c) => open.Any(o => o.Who == c);

    /// <summary>Two or three answers. <paramref name="answered"/> gets the number of the one chosen (from 0) and who chose it.</summary>
    internal static void Ask(Character who, string text, string[] options, Action<int, Character?> answered) =>
        open.Add(new Open { Who = who, Text = text, Options = options, Answered = answered });

    /// <summary>Settled without the players: the talk is taken off him, the mark over his head with it.</summary>
    internal static void Drop(Character who)
    {
        foreach (var o in open.Where(o => o.Who == who).ToList())
        {
            open.Remove(o);
            if (o.Event is not { IsFinished: false } asked) continue;
            foreach (var a in asked.Actions) a.Reset();
            asked.Finish();
        }
    }

    internal static void Update()
    {
        var now = Timing.TotalTime;
        if (now < next && next - now < 1) return;
        next = now + 0.5;
        if (open.Count == 0 || GameMain.GameSession?.EventManager is not { } events) return;
        foreach (var o in open.ToList())
        {
            if (o.Who.Removed || o.Who.IsDead) { open.Remove(o); continue; }
            if (o.Event is { } asked)
            {
                var talk = asked.Actions.OfType<ConversationAction>().FirstOrDefault();
                if (talk is not null && Selected?.GetValue(talk) is int n && n >= 0 && n < o.Options.Length && asked.IsFinished)
                {
                    open.Remove(o);
                    var by = asked.GetTargets(Invoker).OfType<Character>().FirstOrDefault();
                    try { o.Answered(n, by); }
                    catch (Exception ex) { Rkkf.Log($"разговор на станции: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red); }
                }
                // Walked away in the middle of it: he can be spoken to again a little later.
                else if (asked.IsFinished) { o.Event = null; o.Next = now + 8; }
                continue;
            }
            if (now < o.Next || o.Who.IsIncapacitated) continue;
            if (o.Tries++ >= 12 || !EventPrefab.Prefabs.TryGet($"ntcs_talk{o.Options.Length}".ToIdentifier(), out var prefab)
                || prefab.CreateInstance(Rand.Int(int.MaxValue)) is not ScriptedEvent ask) { open.Remove(o); continue; }
            if (ask.Actions.OfType<ConversationAction>().FirstOrDefault() is not { } dialog) { open.Remove(o); continue; }
            dialog.Text = o.Text;
            for (var i = 0; i < o.Options.Length && i < dialog.Options.Count; i++) dialog.Options[i].Text = o.Options[i];
            ask.AddTarget(Speaker, o.Who);
            o.Event = ask;
            events.ActivateEvent(ask);
        }
    }
}
