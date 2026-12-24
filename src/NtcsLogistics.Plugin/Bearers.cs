using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Our dead are carried away by whoever is free, not only by the medics. Round 5: three died on the operating beds at 02:06 and
/// lay there — the beds taken — until 02:09–02:11, two others never moved: every medic had a living patient (the body waits for
/// them) and nobody else touched the dead. Now a body of our crew lying 20 s goes to the nearest idle crewman (no medic,
/// security on a post, captain or navigator; nobody busy): he takes it off the bed, carries it to the morgue — or the medical bay
/// — and bags it. Not into a flooded or burning room, not under full alert. At most two bearers at a time. A stranger's body stays
/// for the medics and security (organs, the deconstructor).
/// </summary>
internal static class Bearers
{
    private static float timer;
    private static readonly Dictionary<Character, double> deadSince = new();

    internal static void Reset()
    {
        deadSince.Clear();
        timer = 0;
    }

    private static IEnumerable<(Character Character, CorpseObjective Job)> Carried() => Character.CharacterList
        .Where(c => c.AIController is HumanAIController)
        .SelectMany(c => ((HumanAIController)c.AIController).ObjectiveManager.Objectives.OfType<CorpseObjective>().Select(o => (c, o)))
        .Where(p => !p.o.Abandon && !p.o.IsCompleted);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is not { } sub) return;
        var now = Timing.TotalTime;
        foreach (var gone in deadSince.Keys.Where(c => c.Removed || !c.IsDead).ToList()) deadSince.Remove(gone);
        if (Readiness.Current >= Readiness.Grade.Полная) return;

        var carried = Carried().ToList();
        if (carried.Count(o => !NtcsBotAi.DutyReader.IsMedic(o.Character)) >= 2) return;
        var taken = carried.Select(o => o.Job.Corpse).ToHashSet();
        taken.UnionWith(MedicChore.GivenUp);

        var bodies = Character.CharacterList.Where(c => c.IsDead && c.IsHuman && !c.Removed && c.IsOurCrew() && c.SelectedBy is null
                && c.Submarine is { } where && (where == sub || sub.IsConnectedTo(where)) && !taken.Contains(c)
                && (c.CurrentHull?.WaterPercentage ?? 100) < 50)
            .ToList();
        foreach (var body in bodies) if (!deadSince.ContainsKey(body)) deadSince[body] = now;
        bodies.RemoveAll(b => now - deadSince[b] < 20);
        if (bodies.Count == 0) return;

        var bearers = Character.CharacterList.Where(Free).ToList();
        if (bearers.Count == 0) return;
        var bag = Census.CountOwnSub(["bodybag"])?.Count("bodybag") > 0;
        foreach (var body in bodies.OrderBy(b => deadSince[b]))
        {
            var bearer = bearers.OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, body.WorldPosition)).FirstOrDefault();
            if (bearer?.AIController is not HumanAIController ai) return;
            var room = Brig.Room() ?? Logistics.FindMedbay(bearer);
            if (room is null || room.WaterPercentage >= 30 || room.FireSources.Count > 0) return;
            if (!CorpseObjective.NeedsCare(body, room, bag)) continue;
            ai.ObjectiveManager.AddObjective(new CorpseObjective(bearer, ai.ObjectiveManager, body, room, m => print(m, Color.LightBlue)));
            print($"тела: {bearer.Name} несёт {body.Name} в {(room == Brig.Room() ? "морг" : "медотсек")} — медики заняты живыми", Color.LightBlue);
            bearers.Remove(bearer);
            if (Carried().Count(o => !NtcsBotAi.DutyReader.IsMedic(o.Character)) >= 2 || bearers.Count == 0) return;
        }
    }

    /// <summary>A crewman with nothing to do (or only sitting in his cabin or playing music), who is none of those kept at their posts.</summary>
    private static bool Free(Character c)
    {
        if (!c.IsBot || c.IsDead || c.Removed || c.IsIncapacitated || !c.IsOurCrew() || c.LockHands || c.SelectedCharacter is not null) return false;
        if (c.AIController is not HumanAIController ai) return false;
        if (NtcsBotAi.DutyReader.IsMedic(c) || c == Captain.Bot() || c == SubCache.NavigatorBot()) return false;
        if (Security.Bots().Contains(c) && Readiness.Current >= Readiness.Grade.Боевая) return false;
        if ((c.CurrentHull?.WaterPercentage ?? 100) > 50) return false;
        return ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle or CabinObjective or MusicObjective;
    }
}
