using Barotrauma;
using Microsoft.Xna.Framework;
using NtcsBotAi;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// A player who is a medic says at the start of each round who he will be: the surgeon, the reanimator, the traumatologist — the bots do
/// not take that trade (<see cref="MedicTeam"/>) — or the expedition's medic: the bots keep all three, as without him. The question is the
/// game's own dialog (Rkkf/events.xml), so the player needs nothing of the mod's code on his side.
/// </summary>
internal static class MedicChoice
{
    private static readonly Identifier EventId = "ntcs_medicchoice".ToIdentifier();
    private static readonly Identifier Target = "ntcsmedic".ToIdentifier();

    /// <summary>The order of the options in events.xml.</summary>
    private static readonly MedicRole[] Options = [MedicRole.Surgeon, MedicRole.Resus, MedicRole.Trauma, MedicRole.None];

    /// <summary>The answer; the client's build has no property for it (single player).</summary>
    private static readonly System.Reflection.FieldInfo? Selected =
        typeof(ConversationAction).GetField("selectedOption", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>By the player's name (his character may be another after a respawn); None — the expedition's medic.</summary>
    private static readonly Dictionary<string, MedicRole> chosen = new();
    private static readonly Dictionary<string, (ScriptedEvent Event, double At)> asking = new();
    private static readonly Dictionary<string, (int Times, double Next)> tries = new();
    private static float timer, sinceStart;

    internal static void Reset()
    {
        chosen.Clear();
        asking.Clear();
        tries.Clear();
        timer = sinceStart = 0;
    }

    private static string KeyOf(Character c)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(x => x.Character == c) is { } client) return client.Name;
#endif
        return c.Name;
    }

    private static IEnumerable<Character> Players() => Character.CharacterList.Where(c => c.IsPlayer && c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew() && DutyReader.IsMedicByJob(c));

    /// <summary>The trades the players of this team have taken; one who is dead, unconscious or gone gives his back to the bots.</summary>
    internal static MedicRole Taken(int team)
    {
        var taken = MedicRole.None;
        if (chosen.Count == 0) return taken;
        foreach (var c in Players())
            if (!c.IsIncapacitated && RoundCoordinator.CareTeam(c) == team && chosen.TryGetValue(KeyOf(c), out var role)) taken |= role;
        return taken;
    }

    /// <summary>The player who took surgery, on his feet and aboard: operations are his (<see cref="WaitsForPlayer"/>).</summary>
    private static Character? Surgeon(Character medic)
    {
        if (chosen.Count == 0) return null;
        return Players().FirstOrDefault(c => !c.IsIncapacitated && c.Submarine is not null && c.Submarine == medic.Submarine
            && RoundCoordinator.CareTeam(c) == RoundCoordinator.CareTeam(medic) && chosen.GetValueOrDefault(KeyOf(c)) == MedicRole.Surgeon);
    }

    private static readonly Dictionary<ushort, (double Since, double Last)> waiting = new();

    /// <summary>
    /// An operation is left to the player who is the surgeon: a planned one for as long as he can operate; a life-saving one for a minute
    /// (a dead heart: 15 s), then the bot does it rather than let the man die.
    /// </summary>
    internal static bool WaitsForPlayer(Character medic, Character patient, bool lifeSaving, bool vitalOrgan, string operation)
    {
        if (Surgeon(medic) is not { } surgeon || surgeon == patient) return false;
        var now = Timing.TotalTime;
        if (!waiting.TryGetValue(patient.ID, out var w) || now < w.Last || now - w.Last > 120) w = (now, now);
        waiting[patient.ID] = (w.Since, now);
        if (lifeSaving && surgeon.SelectedCharacter != patient && now - w.Since > (vitalOrgan ? 15 : 60)) return false;
        medic.Report($"{surgeon.Name}, тебе на стол: {patient.Name} — {operation}.{(lifeSaving ? " Срочно!" : "")}", Channel.Medic,
            identifier: $"ntcslogistics.foryou.{patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 45);
        return true;
    }

    /// <summary>Where the bots' AI runs.</summary>
    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        sinceStart += deltaTime;
        timer -= deltaTime;
        if (timer > 0 || sinceStart < 5) return;
        timer = 0.5f;
        if (GameMain.GameSession?.EventManager is not { } events) return;
        var now = Timing.TotalTime;
        foreach (var player in Players().ToList())
        {
            var key = KeyOf(player);
            if (asking.TryGetValue(key, out var question))
            {
                var answer = question.Event.Actions.OfType<ConversationAction>().FirstOrDefault() is { } dialog && Selected?.GetValue(dialog) is int option ? option : -1;
                if (answer >= 0 && answer < Options.Length)
                {
                    asking.Remove(key);
                    chosen[key] = Options[answer];
                    var name = Options[answer] == MedicRole.None ? "экспедиционный медик" : MedicTeam.Name(Options[answer]);
                    print($"медслужба: {player.Name} выбрал роль — {name}", Color.LightGreen);
                    if (Character.CharacterList.FirstOrDefault(b => b.IsBot && !b.IsDead && !b.IsIncapacitated && b.IsOurCrew() && DutyReader.IsMedicByJob(b)) is { } bot)
                        bot.Report(Options[answer] == MedicRole.None ? $"{player.Name} — экспедиционный медик. Работаем полным составом." : $"{player.Name} — {name}. Остальное на нас.",
                            Channel.Medic, identifier: $"ntcslogistics.medchoice.{player.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
                }
                // Closed without an answer (he was knocked out, the event ended): once more a little later.
                else if (question.Event.IsFinished || player.Removed) { asking.Remove(key); tries[key] = (tries.GetValueOrDefault(key).Times, now + 20); }
                continue;
            }
            if (chosen.ContainsKey(key) || player.IsIncapacitated || tries.TryGetValue(key, out var t) && (t.Times >= 3 || now < t.Next)) continue;
            // Without a bot medic there is nobody to share the work with.
            if (!Character.CharacterList.Any(b => b.IsBot && !b.IsDead && b.IsOurCrew() && DutyReader.IsMedicByJob(b))) continue;
            if (!EventPrefab.Prefabs.TryGet(EventId, out var prefab) || prefab.CreateInstance(Rand.Int(int.MaxValue)) is not ScriptedEvent ask) { tries[key] = (3, now); continue; }
            tries[key] = (tries.GetValueOrDefault(key).Times + 1, now);
            ask.AddTarget(Target, player);
            asking[key] = (ask, now);
            events.ActivateEvent(ask);
        }
    }
}
