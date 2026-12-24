using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The outpost's inspection: every time we dock, a squad of the outpost's guards (up to three of its armed people) comes aboard,
/// walks every room of our sub and leaves. What they look for: things stolen at this outpost (the game marks them) and calyx extract;
/// whatever they find, in the rooms, in containers or on people, is confiscated. Starts 20 s after docking, once per stop.
/// </summary>
internal static class Inspection
{
    private const double StartAfter = 20;
    private const int SquadSize = 3;
    internal static readonly string[] Contraband = ["huskeggs"];

    private static double? dockedSince;
    private static bool done;
    private static float timer;
    internal static readonly List<string> Seized = new();

    internal static void Reset()
    {
        dockedSince = null;
        done = false;
        Seized.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 2;
        if (!Outpost.Docked() || Submarine.MainSub is not { } us)
        {
            dockedSince = null;
            done = false;
            return;
        }
        var now = Timing.TotalTime;
        dockedSince ??= now;
        if (done || now - dockedSince < StartAfter) return;
        done = true;
        Seized.Clear();

        var squad = Character.CharacterList
            .Where(c => !c.IsDead && !c.IsIncapacitated && c.IsHuman && c.TeamID == CharacterTeamType.FriendlyNPC && c.AIController is HumanAIController
                && c.Submarine is { Info.IsOutpost: true } && Armed(c))
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, us.WorldPosition)).Take(SquadSize).ToList();
        if (squad.Count == 0) { print("досмотр: на аванпосте нет вооружённой охраны — досмотра не будет", Color.Gray); return; }

        // −30 and worse with the outpost's faction: one of the squad takes him to the outpost's cell (the rest search).
        var arrested = new List<string>();
        if (squad[0].Submarine is { } outpost && Prison.BrigOf(outpost) is { } brig
            && GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value is { } faction)
            foreach (var target in Wanted.WantedAboard(faction, Wanted.Inspected).Where(t => !Wanted.BeingArrested(t)).ToList())
            {
                if (squad.Count == 0) break;
                var guard = squad.OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, target.WorldPosition)).First();
                var who = target;
                if (Wanted.Arrest(guard, who, brig, paralyse: false, () => Outpost.Docked() || who.IsHandcuffed, () => Prison.Lock(who, faction, brig, print)) is null) continue;
                squad.Remove(guard);
                arrested.Add(who.Name);
                print($"досмотр: {guard.Name} арестовывает разыскиваемого {who.Name}", Color.OrangeRed);
            }
        if (arrested.Count > 0) Ustav.Banner($"Досмотр аванпоста: ордер на арест — {string.Join(", ", arrested)}. Не препятствовать!");
        if (squad.Count == 0) return;

        var rooms = Rooms(us);
        Rkkf.GrantAccess(squad);
        // The crossing between the outpost and us must exist for them to walk it (custom subs often lack a waypoint at the hatch).
        if (Barotrauma.Items.Components.DockingPort.List.FirstOrDefault(p => p.Item.Submarine == us && p.Docked && p.DockingTarget?.Item.Submarine is { Info.IsOutpost: true }) is { } port)
            Boarding.Bridge(port, print);
        for (var i = 0; i < squad.Count; i++)
        {
            var mine = rooms.Where((_, k) => k % squad.Count == i).ToList();
            if (squad[i].AIController is HumanAIController ai)
                ai.ObjectiveManager.AddObjective(new InspectObjective(squad[i], ai.ObjectiveManager, mine, print, Outpost.Docked, "Досмотр аванпоста"));
        }
        var line = $"Досмотр аванпоста: на борт поднимается военный отряд ({squad.Count} чел.). Ищут краденое и экстракт каликса.";
        Ustav.Banner(line);
        Captain.Bot()?.Report(line, channel: Channel.Emergency, identifier: "ntcslogistics.inspection".ToIdentifier(), minDurationBetweenSimilar: 60);
        print($"досмотр: {string.Join(", ", squad.Select(c => c.Name))} — {rooms.Count} отсеков", Color.Orange);
    }

    /// <summary>The rooms worth searching: dry ones (no ballast tanks or flooded rooms), left to right.</summary>
    internal static List<Hull> Rooms(Submarine sub) => Hull.HullList
        .Where(h => h.Submarine == sub && !h.IsWetRoom && h.WaterPercentage < 50 && !h.RoomName.Contains("ballast", StringComparison.OrdinalIgnoreCase))
        .OrderBy(h => h.WorldPosition.X).ToList();

    internal static bool Armed(Character c) =>
        c.Inventory?.FindItem(i => i.GetComponent<Barotrauma.Items.Components.RangedWeapon>() is not null || i.HasTag("weapon".ToIdentifier())
            || i.HasTag(Tags.StunnerItem), recursive: true) is not null || c.HasJob("securityofficer");

    /// <summary>Stolen here (the game's mark) or contraband by kind.</summary>
    internal static bool Forbidden(Item i) => i.StolenDuringRound || Contraband.Contains(i.Prefab.Identifier.Value);

    /// <summary>Takes away everything forbidden in the room: lying there, in its containers, on the people in it.</summary>
    internal static void Search(Character guard, Hull room)
    {
        // Never out of the running reactor: a sub without fuel at 1500 m is a dead sub (stolen or not, the rods stay in it).
        var found = Item.ItemList.Where(i => !i.Removed && Forbidden(i) && i.Container?.GetComponent<Barotrauma.Items.Components.Reactor>() is null
                && (i.CurrentHull == room || i.GetRootInventoryOwner() is Character owner && owner.CurrentHull == room
                    || i.GetRootInventoryOwner() is Item box && box.CurrentHull == room))
            .ToList();
        foreach (var item in found)
        {
            Seized.Add(item.Name);
            Entity.Spawner?.AddEntityToRemoveQueue(item);
        }
        if (found.Count > 0)
            guard.Speak($"Изъято в отсеке {room.DisplayName}: {string.Join(", ", found.Select(f => f.Name).Distinct())}.",
                identifier: $"ntcslogistics.inspection.{room.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
    }
}

/// <summary>An outpost guard walks his share of our rooms, searches each, then goes back to where he stood.</summary>
internal sealed class InspectObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics inspect".ToIdentifier();
    // Guests in our sub (outpost guards, a patrol) and our men on their shuttle: the game allows an objective only in the bot's own
    // team's sub unless told otherwise — without this it was dropped the moment they crossed the hatch (0 rooms searched in 0 s).
    protected override bool AllowInAnySub => true;
    public override bool IgnoreUnsafeHulls => true;
    private readonly Queue<Hull> rooms;
    private readonly Hull? homeHull;
    private readonly Action<string, Color?> log;
    private readonly Func<bool> stillOn;
    private readonly string title;
    private AIObjectiveGoTo? walk;
    private float pause, elapsed;
    private bool returning;
    private readonly int total;
    private readonly List<string> searched = new(), unreachable = new();

    /// <summary>Done (searched his rooms and back home, or gave up).</summary>
    internal bool Finished => IsCompleted || Abandon;

    /// <param name="stillOn">While false the search is called off (the outpost undocked, the patrol turned hostile).</param>
    /// <param name="title">Who searches, for the closing notice ("Досмотр аванпоста").</param>
    private readonly bool seize;

    /// <param name="seize">Take what is forbidden (false: only look — our men on their shuttle).</param>
    /// <param name="home">Where to go when done (default: where he stood).</param>
    internal InspectObjective(Character character, AIObjectiveManager manager, IEnumerable<Hull> rooms, Action<string, Color?> log,
        Func<bool> stillOn, string title, bool seize = true, Hull? home = null)
        : base(character, manager, priorityModifier: 1)
    {
        this.rooms = new Queue<Hull>(rooms);
        total = this.rooms.Count;
        this.seize = seize;
        homeHull = home ?? character.CurrentHull;
        this.log = log;
        this.stillOn = stillOn;
        this.title = title;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 70;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 420 || !stillOn()) { Finish(); return; }
        if (subObjectives.Any()) return;
        if (pause > 0) { pause -= deltaTime; return; }

        if (returning)
        {
            if (homeHull is null || character.CurrentHull == homeHull) { Finish(); return; }
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(homeHull, character, objectiveManager),
                onCompleted: () => { RemoveSubObjective(ref walk); Finish(); }, onAbandon: () => { RemoveSubObjective(ref walk); Finish(); });
            return;
        }
        if (rooms.Count == 0) { returning = true; return; }
        var room = rooms.Peek();
        if (character.CurrentHull == room)
        {
            rooms.Dequeue();
            searched.Add(room.DisplayName.Value);
            if (seize) Inspection.Search(character, room);
            pause = 3;
            return;
        }
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(room, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () =>
            {
                RemoveSubObjective(ref walk);
                // A path the game lost for a moment (a door closing, the inspector pushed aside in a scuffle): once more in 5 s
                // before the room is written off. Vasili Klein and Edgar Whitely wrote off all 8 rooms each «in 0 s» (22:16).
                if (retried.Add(room)) { pause = 5; return; }
                unreachable.Add(rooms.Dequeue().DisplayName.Value);
            });
    }

    private readonly HashSet<Hull> retried = new();

    private void Finish()
    {
        if (IsCompleted) return;
        IsCompleted = true;
        log($"досмотр: {character.Name} осмотрел {searched.Count} из {total} отсеков за {elapsed:0} с"
            + (unreachable.Count > 0 ? $"; не смог пройти в: {string.Join(", ", unreachable.Distinct())}" : "")
            + (rooms.Count > 0 ? $"; не успел: {rooms.Count}" : ""), unreachable.Count > total / 2 ? Color.Orange : null);
        // The last of the squad to finish reports the result.
        var stillWorking = Character.CharacterList.Any(c => c != character && c.AIController is HumanAIController a
            && a.ObjectiveManager.Objectives.OfType<InspectObjective>().Any(o => !o.IsCompleted && !o.Abandon));
        if (stillWorking) return;
        var result = Inspection.Seized.Count == 0 ? "нарушений нет" : $"изъято: {string.Join(", ", Inspection.Seized.GroupBy(s => s).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key))}";
        Ustav.Banner($"{title} окончен — {result}.");
        log($"досмотр окончен — {result}", Color.Orange);
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
