using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The outpost's missions come from talks with its manager: the game's mission events (vanilla and DLC «missionevent_…») wait until a
/// player talks to the «outpostmanager», and only then unlock their missions. A bot cannot press «Talk», and a player forgets — so
/// in the first 50 s at an outpost the captain does it: every event that waits at the manager and holds a mission is answered with
/// the option that leads to the mission, its missions are unlocked, the talk is closed. The route (Captain) is planned right after.
/// Talks without a mission (trade, the DLC owner's menu, ordinary chat) are left alone.
/// </summary>
internal static class MissionDesk
{
    internal const float Until = 50;
    private static readonly Identifier Manager = "outpostmanager".ToIdentifier();
    private static float timer;
    private static readonly HashSet<ScriptedEvent> done = new();

    internal static void Reset() => done.Clear();

    /// <param name="docked">Seconds since docking at this outpost.</param>
    internal static void Update(float deltaTime, double docked, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0 || docked < 5 || docked > Until) return;
        timer = 2;
        if (GameMain.GameSession is not { EventManager: { } events, Campaign: { } campaign }) return;
        var here = campaign.Map?.CurrentLocation;
        foreach (var e in events.ActiveEvents.OfType<ScriptedEvent>().ToList())
        {
            if (e.IsFinished || done.Contains(e)) continue;
            try
            {
                if (Answer(e, here, print)) done.Add(e);
            }
            catch (Exception ex)
            {
                done.Add(e);
                print($"администратор: событие {e.Prefab.Identifier} — ошибка {ex.GetType().Name}: {ex.Message}", Color.Orange);
            }
        }
    }

    private static bool Answer(ScriptedEvent e, Location? here, Action<string, Color?> print)
    {
        var all = e.GetAllActions().Select(a => a.action).ToList();
        if (!all.OfType<MissionAction>().Any()) return false;
        // The talk waiting for a player at the manager.
        var talk = all.OfType<ConversationAction>().FirstOrDefault(c => c.SpeakerTag == Manager && c.Speaker is { } s && !s.Removed
            && s.ActiveConversation == c && s.CampaignInteractionType == CampaignMode.InteractionType.Talk);
        if (talk is null) return false;

        // The missions it leads to: those under the option that has one (an «accept»); with no options, the ones that follow it.
        List<MissionAction> missions;
        if (talk.Options.Count > 0)
        {
            var option = talk.Options.FirstOrDefault(o => Below(o.Actions).OfType<MissionAction>().Any());
            if (option is null) return false;
            missions = Below(option.Actions).OfType<MissionAction>().ToList();
        }
        else
        {
            var index = all.IndexOf(talk);
            missions = all.Skip(index + 1).OfType<MissionAction>().Take(1).ToList();
        }
        if (missions.Count == 0) return false;

        var before = here?.AvailableMissions.ToHashSet() ?? new HashSet<Mission>();
        foreach (var m in missions) m.Update(0);
        var got = here?.AvailableMissions.Where(m => !before.Contains(m)).Select(m => m.Name.Value).ToList() ?? new List<string>();
        // The talk is over: the manager is free again, the event ends.
        talk.Reset(shouldEndConversations: true);
        e.Finish();

        var line = got.Count > 0 ? string.Join(", ", got) : "задание выдано в другом месте карты";
        print($"администратор: капитан забрал задания ({e.Prefab.Identifier}) — {line}", Color.LightBlue);
        Captain.Bot()?.Report($"Получил у администратора: {line}.", channel: Channel.Command,
            identifier: $"ntcslogistics.desk.{e.Prefab.Identifier}".ToIdentifier(), minDurationBetweenSimilar: 10);
        return true;
    }

    /// <summary>The actions under these, at any depth (options of conversations included).</summary>
    private static IEnumerable<EventAction> Below(IEnumerable<EventAction> actions)
    {
        foreach (var a in actions)
        {
            yield return a;
            foreach (var sub in Below(a.GetSubActions())) yield return sub;
        }
    }
}
