using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The crew lives aboard. At a stop the game sets everybody down in the station's airlock, and there our people used to stay: the check-up, the
/// meeting and the line-up of the guard found nobody. Now each goes home at once, to the room of his trade, and sits down there; three at a time are let
/// ashore for a minute, each once a stop, to steal, to drink, to smoke. The medics with nothing to do sit in their departments, at sea too.
/// </summary>
internal static class Quarters
{
    private const float Interval = 3;
    private const int Ashore = 3;
    /// <summary>Leave is given from here on, and none later than so long before undocking (the meeting, the line-up).</summary>
    private const float LeaveFrom = 60, LastLeave = 430;
    private static readonly Random random = new();
    private static readonly HashSet<ushort> had = new();
    private static readonly Dictionary<ushort, double> next = new();
    private static float timer;
    private static double since = -1, nextLeave;
    private static bool said;

    internal static void Reset()
    {
        had.Clear();
        next.Clear();
        timer = 0;
        since = -1;
        nextLeave = 0;
        said = false;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub || Level.Loaded is null) return;
        Medics(sub, print);
        if (!Level.IsLoadedOutpost || !Outpost.Docked()) { since = -1; had.Clear(); said = false; return; }
        var now = Timing.TotalTime;
        if (since < 0) since = now;
        var home = 0;
        foreach (var c in Life.Bots().Where(Life.Able).ToList())
        {
            if (c.AIController is not HumanAIController ai) continue;
            var jobs = ai.ObjectiveManager.Objectives;
            if (c.Submarine == sub)
            {
                if (ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle && !jobs.Any(o => o is RestObjective) && now >= next.GetValueOrDefault(c.ID)
                    && !c.HasJob("medicaldoctor") && !c.HasJob("captain") && !Morale.Talking.Contains(c.ID))
                {
                    next[c.ID] = now + 20 + random.Next(40);
                    if (Place(c, sub) is { } room) ai.ObjectiveManager.AddObjective(new RestObjective(c, ai.ObjectiveManager, room, 60 + random.Next(90)));
                }
                continue;
            }
            // On an errand, on leave, stealing, under arrest: let be.
            if (jobs.Any(o => o is ErrandObjective or LeaveObjective or PilferObjective or HomeObjective or MedalObjective or InspectObjective or BloodDonationObjective)
                || ai.ObjectiveManager.CurrentObjective is AIObjectiveCombat or AIObjectiveFindSafety or NtcsBotAi.TreatPatientObjective) continue;
            if (now < next.GetValueOrDefault(c.ID)) continue;
            next[c.ID] = now + 30;
            ai.ObjectiveManager.AddObjective(new HomeObjective(c, ai.ObjectiveManager, Post(c, sub)));
            home++;
        }
        if (home > 0 && !said) { said = true; print($"стоянка: экипаж со станции идёт к себе на лодку — {home} чел.", Color.LightBlue); }
        Leave(sub, now, print);
    }

    private static void Leave(Submarine sub, double now, Action<string, Color?> print)
    {
        if (now < nextLeave || now - since < LeaveFrom || (Captain.SecondsToDepart ?? Captain.StopSeconds - (now - since)) < LastLeave) return;
        nextLeave = now + 12;
        if (Readiness.Current >= Readiness.Grade.Повышенная) return;
        bool Out(Character c) => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is LeaveObjective or PilferObjective);
        if (Life.Bots().Count(Out) >= Ashore) return;
        var bot = Life.Bots().Where(c => c.Submarine == sub && !had.Contains(c.ID) && Morale.Free(c) && !c.HasJob("captain") && !c.HasJob("medicaldoctor"))
            .OrderBy(c => Checkup.Seen(c) ? 0 : 1).ThenBy(_ => random.Next()).FirstOrDefault();
        if (bot?.AIController is not HumanAIController ai) return;
        // Where the people of the station are: the bar, the hall, the shops.
        var spots = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine is { Info.IsOutpost: true }
                && c.CurrentHull is { AvoidStaying: false } h && !h.IsWetRoom).Select(c => c.CurrentHull!).Distinct().ToList();
        if (spots.Count == 0) return;
        had.Add(bot.ID);
        ai.ObjectiveManager.AddObjective(new LeaveObjective(bot, ai.ObjectiveManager, spots[random.Next(spots.Count)], print));
        print($"стоянка: {bot.Name} отпущен на берег ненадолго", null);
    }

    /// <summary>The room of his trade.</summary>
    internal static Hull? Post(Character c, Submarine sub)
    {
        Hull? With(Func<Item, bool> what) => Item.ItemList.FirstOrDefault(i => !i.Removed && i.Submarine == sub && i.CurrentHull is { IsWetRoom: false } && what(i))?.CurrentHull;
        var job = c.Info?.Job?.Prefab.Identifier.Value;
        var room = job switch
        {
            "captain" => Cabin.Room(sub),
            "securityofficer" => Guard.FormationRoom(sub),
            "medicaldoctor" => Logistics.FindMedbay(c) is { } bay ? StayInMedbayObjective.PostOf(c, bay) : null,
            "engineer" => With(i => i.GetComponent<Reactor>() is not null),
            "mechanic" => With(i => i.GetComponent<Fabricator>() is not null) ?? With(i => i.GetComponent<Engine>() is not null),
            _ => With(i => i.GetComponent<Steering>() is not null),
        };
        if (room is { } r && r.WaterPercentage < 30 && r.FireSources.Count == 0 && Access.CanReach(c, r)) return r;
        return Collective.MeetingHall(sub);
    }

    /// <summary>Where he spends his free time: at his post, in the hall, or wherever there is a seat for him.</summary>
    private static Hull? Place(Character c, Submarine sub)
    {
        bool Good(Hull? h) => h is { IsWetRoom: false } && h.WaterPercentage < 20 && h.FireSources.Count == 0 && Seats.Chair(h, c) is not null && (h == c.CurrentHull || Access.CanReach(c, h));
        var post = Post(c, sub);
        if (random.NextDouble() < 0.5 && Good(post)) return post;
        var hall = Collective.MeetingHall(sub);
        if (random.NextDouble() < 0.5 && Good(hall)) return hall;
        var brig = Brig.Room();
        var medical = new[] { NtcsBotAi.MedicTeam.SurgeryRoomOf(sub), NtcsBotAi.MedicTeam.ResusRoomOf(sub), NtcsBotAi.MedicTeam.TraumaRoomOf(sub), Cabin.Room(sub), brig };
        return SubCache.GetHulls(sub).Where(h => !medical.Contains(h)).OrderBy(_ => random.Next()).Take(8).FirstOrDefault(Good) ?? (Good(post) ? post : null);
    }

    /// <summary>Every medic with nothing to do has his place: each at once, not one of them when the whole list of work came out empty.</summary>
    private static void Medics(Submarine sub, Action<string, Color?> print)
    {
        foreach (var m in Life.Bots().Where(c => c.HasJob("medicaldoctor") && c.Submarine == sub && Life.Able(c)).ToList())
        {
            if (m.AIController is not HumanAIController ai || ai.ObjectiveManager.CurrentObjective is not (null or AIObjectiveIdle)) continue;
            if (ai.ObjectiveManager.Objectives.Any(o => o is MedicChore) || Timing.TotalTime < next.GetValueOrDefault(m.ID) || Sobering.IsHeld(m)) continue;
            next[m.ID] = Timing.TotalTime + 20;
            if (Logistics.FindMedbay(m) is not { } bay) continue;
            ai.ObjectiveManager.AddObjective(new StayInMedbayObjective(m, ai.ObjectiveManager, StayInMedbayObjective.PostOf(m, bay), line => print(line, null)));
        }
    }
}

/// <summary>From the station's airlock back to his own sub.</summary>
internal sealed class HomeObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics home".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Hull? room;
    private AIObjectiveGoTo? walk;
    private float elapsed;

    internal HomeObjective(Character character, AIObjectiveManager manager, Hull? room) : base(character, manager, priorityModifier: 1) => this.room = room;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 46;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (room is null || room.Removed || character.CurrentHull == room || !Outpost.Docked()) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if ((elapsed += deltaTime) > 180) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(room!, character, objectiveManager) { CloseEnough = 60 },
            onCompleted: () => { RemoveSubObjective(ref walk); IsCompleted = true; }, onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
    }

    public override void Reset() { base.Reset(); walk = null; }
}

/// <summary>Sits down in a room for a minute or two. Anything else at all comes first.</summary>
internal sealed class RestObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics rest".ToIdentifier();
    private readonly Hull room;
    private readonly float time;
    private AIObjectiveGoTo? walk;
    private float elapsed, retry;

    internal RestObjective(Character character, AIObjectiveManager manager, Hull room, float time) : base(character, manager, priorityModifier: 1)
    {
        this.room = room;
        this.time = time;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 4;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (elapsed > time || !Outpost.Docked() || room.WaterPercentage > 30 || room.FireSources.Count > 0) { IsCompleted = true; Seats.Release(character); }
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        if (character.CurrentHull != room) { Walk(room, 60); return; }
        character.AIController.SteeringManager.Reset();
        if (Seats.Sitting(character) || (retry -= deltaTime) > 0) return;
        retry = 3;
        if (Seats.Chair(room, character) is not { } seat) return;
        if (Vector2.Distance(character.WorldPosition, seat.WorldPosition) > 80) { Walk(seat, 50); return; }
        seat.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    private void Walk(ISpatialEntity to, float close) => TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(to, character, objectiveManager) { CloseEnough = close },
        onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); if (to is Hull) Abandon = true; });

    public override void OnDeselected()
    {
        Seats.Release(character);
        base.OnDeselected();
    }

    public override void Reset() { base.Reset(); walk = null; }
}

/// <summary>A minute ashore: to where people are, and there he drinks, smokes, steals or only looks about; then home.</summary>
internal sealed class LeaveObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics shore leave".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Hull place;
    private readonly Action<string, Color?> print;
    private AIObjectiveGoTo? walk;
    private float elapsed, there;
    private bool busy;

    internal LeaveObjective(Character character, AIObjectiveManager manager, Hull place, Action<string, Color?> print) : base(character, manager, priorityModifier: 1)
    {
        this.place = place;
        this.print = print;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // On the way above his chair; at the place below the bottle (21) and the theft (12).
        Priority = Abandon || IsCompleted ? 0 : there > 0 ? 6 : 24;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (!Outpost.Docked() || Shore.TimeToReturn || place.Removed || elapsed > 130 && there <= 0) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (there <= 0 && character.CurrentHull != place)
        {
            if (!subObjectives.Any())
                TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(place, character, objectiveManager) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        if (walk is not null) RemoveSubObjective(ref walk);
        character.AIController.SteeringManager.Reset();
        there += deltaTime;
        if (!busy && there > 2)
        {
            busy = true;
            var roll = Random.Shared.NextDouble();
            // The guard keeps sober as a rule.
            if (roll < 0.35 && Barter.Loot(character) is { } item && Barter.Willing(character)) objectiveManager.AddObjective(new PilferObjective(character, objectiveManager, item));
            else if (roll < (character.HasJob("securityofficer") ? 0.45 : 0.85)) Leisure.Treat(character, print);
        }
        if (there > 45) IsCompleted = true;
    }

    public override void Reset() { base.Reset(); walk = null; }
}
