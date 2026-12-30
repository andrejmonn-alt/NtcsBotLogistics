using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The outpost's inspection: once per stop a squad of the outpost's guards (up to three of its armed people) comes aboard, walks
/// every room of our sub one after another, says what it sees there, and leaves. They take only what was stolen at this very outpost
/// (<see cref="Forbidden"/>), in the rooms, in containers or on people. Starts 3 minutes after docking: at 20 s nobody could have
/// stolen anything yet.
/// </summary>
internal static class Inspection
{
    private const double StartAfter = 180;
    private const int SquadSize = 3;

    private static double? dockedSince;
    private static bool done;
    private static float timer, doors;
    internal static readonly List<string> Seized = new();

    private static HarmonyLib.Harmony? harmony;

    /// <summary>
    /// Doors are no wall to those who search: on 30 Dec the station's guards could not get into nineteen rooms of twenty-four. The game finds no way through
    /// a door whose button is on the far side of its wall, or answers to a sensor of ours. They are let through every inner door, and it opens before them.
    /// </summary>
    internal static void Patch()
    {
        try
        {
            harmony ??= new HarmonyLib.Harmony("ntcs.logistics.inspection");
            var may = HarmonyLib.AccessTools.Method(typeof(IndoorsSteeringManager), nameof(IndoorsSteeringManager.CanAccessDoor));
            if (may is not null) harmony.Patch(may, postfix: new HarmonyLib.HarmonyMethod(typeof(Inspection), nameof(AfterCanAccess)));
        }
        catch (Exception ex) { Rkkf.Log($"досмотр: патч дверей не встал: {ex.GetType().Name}: {ex.Message}", Color.Orange); }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        searching.Clear();
        opened.Clear();
    }

    private static readonly HarmonyLib.AccessTools.FieldRef<IndoorsSteeringManager, Character>? who =
        HarmonyLib.AccessTools.Field(typeof(IndoorsSteeringManager), "character") is not null ? HarmonyLib.AccessTools.FieldRefAccess<IndoorsSteeringManager, Character>("character") : null;
    private static readonly HashSet<Character> searching = new();
    private static readonly Dictionary<Barotrauma.Items.Components.Door, double> opened = new();

    private static void AfterCanAccess(IndoorsSteeringManager __instance, Barotrauma.Items.Components.Door door, ref bool __result)
    {
        if (__result || searching.Count == 0 || who is null || door?.Item is null) return;
        try { if (who(__instance) is { } c && searching.Contains(c) && Free(door)) __result = true; }
        catch { /* the game's own answer stands */ }
    }

    /// <summary>A door between two dry rooms of ours that is not welded; the hatches into the sea stay as they are.</summary>
    private static bool Free(Barotrauma.Items.Components.Door door) => door.Item.Submarine == Submarine.MainSub && !door.IsStuck && !door.IsJammed
        && door.LinkedGap is { IsRoomToRoom: true } gap && !Brig.IsDisposal(door) && !gap.linkedTo.OfType<Hull>().Any(h => h.WaterPercentage > 20 || h.FireSources.Count > 0);

    internal static void Searching(Character c, bool on) { if (on) searching.Add(c); else searching.Remove(c); }

    /// <summary>Opens what stands shut in a searcher's way, and shuts it behind him.</summary>
    internal static void Doors()
    {
        searching.RemoveWhere(c => c.IsDead || c.Removed);
        if (searching.Count == 0 && opened.Count == 0) return;
        var now = Timing.TotalTime;
        foreach (var c in searching)
        {
            if (c.Submarine != Submarine.MainSub || c.AnimController.TargetMovement.LengthSquared() < 0.01f && !c.IsClimbing) continue;
            foreach (var h in c.CurrentHull?.ConnectedGaps.ToList() ?? [])
                if (h.ConnectedDoor is { IsClosed: true } door && Vector2.Distance(door.Item.WorldPosition, c.WorldPosition) < 160 && Free(door))
                {
                    door.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: true);
                    opened[door] = now;
                }
        }
        foreach (var door in opened.Keys.ToList())
        {
            if (door.Item.Removed) { opened.Remove(door); continue; }
            if (Character.CharacterList.Any(c => !c.IsDead && Vector2.Distance(c.WorldPosition, door.Item.WorldPosition) < 200)) { opened[door] = now; continue; }
            if (now - opened[door] < 3) continue;
            if (door.IsOpen) door.TrySetState(open: false, isNetworkMessage: false, sendNetworkMessage: true);
            opened.Remove(door);
        }
    }

    internal static void Reset()
    {
        searching.Clear();
        opened.Clear();
        dockedSince = null;
        done = false;
        Seized.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if ((doors -= deltaTime) <= 0) { doors = 0.25f; Doors(); }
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
                && c.Submarine is { Info.IsOutpost: true } && Guardsman(c))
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
            var mine = Share(rooms, i, squad.Count);
            if (squad[i].AIController is HumanAIController ai)
                ai.ObjectiveManager.AddObjective(new InspectObjective(squad[i], ai.ObjectiveManager, mine, print, Outpost.Docked, "Досмотр аванпоста"));
        }
        var line = $"Досмотр аванпоста: на борт поднимается военный отряд ({squad.Count} чел.). Ищут только краденое с этого аванпоста.";
        Ustav.Banner(line);
        Captain.Bot()?.Report(line, channel: Channel.Emergency, identifier: "ntcslogistics.inspection".ToIdentifier(), minDurationBetweenSimilar: 60);
        print($"досмотр: {string.Join(", ", squad.Select(c => c.Name))} — {rooms.Count} отсеков", Color.Orange);
    }

    /// <summary>The rooms worth searching: dry ones (no ballast tanks or flooded rooms), left to right.</summary>
    internal static List<Hull> Rooms(Submarine sub) => Hull.HullList
        .Where(h => h.Submarine == sub && !h.IsWetRoom && h.WaterPercentage < 50 && !h.RoomName.Contains("ballast", StringComparison.OrdinalIgnoreCase))
        .OrderBy(h => h.WorldPosition.X).ToList();

    /// <summary>The share of one of <paramref name="of"/> inspectors: a run of neighbouring rooms, not every third one of the whole sub.</summary>
    internal static List<Hull> Share(List<Hull> rooms, int index, int of) =>
        rooms.Skip(index * rooms.Count / of).Take((index + 1) * rooms.Count / of - index * rooms.Count / of).ToList();

    /// <summary>
    /// A guard of the outpost: by his trade, and free to go. Not a shopkeeper, miner or idler who happens to carry a weapon (they came
    /// to search us, and ran to and fro between our sub and the post they are ordered to keep), nor a security instructor behind his desk.
    /// </summary>
    internal static bool Guardsman(Character c) => c.IsSecurity && c.CampaignInteractionType == CampaignMode.InteractionType.None
        && !((c.Info?.HumanPrefabIds.NpcIdentifier.Value ?? "").ToLowerInvariant() is var id && (id.Contains("instructor") || id.Contains("trainee")))
        && (c.AIController as HumanAIController)?.ObjectiveManager.CurrentOrder is null;

    internal static bool Armed(Character c) =>
        c.Inventory?.FindItem(i => i.GetComponent<Barotrauma.Items.Components.RangedWeapon>() is not null || i.HasTag("weapon".ToIdentifier())
            || i.HasTag(Tags.StunnerItem), recursive: true) is not null || c.HasJob("securityofficer");

    /// <summary>
    /// Stolen at this outpost: taken during this stop, the outpost's own property (not bought, not free to take), and from here.
    /// The game's mark alone (StolenDuringRound) is not enough: it puts it on everything a player moves into his pockets, from his
    /// own cabinets too — the guards carried off our ammunition and whatever else someone had picked up.
    /// </summary>
    internal static bool Forbidden(Item i) => i.StolenDuringRound && i.Illegitimate
        && GameMain.GameSession?.LevelData?.Seed is { Length: > 0 } here && i.OriginalLocationSeed == here;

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
        guard.Speak(found.Count > 0
                ? $"{room.DisplayName}: нашёл краденое — {string.Join(", ", found.Select(f => f.Name).Distinct())}. Изымаю."
                : Remark(room),
            identifier: $"ntcslogistics.inspection.{room.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
    }

    private static string? lastRemark;

    /// <summary>What an inspector says of a room with nothing stolen in it: by what stands there, else a general word.</summary>
    private static string Remark(Hull room)
    {
        var things = Item.ItemList.Where(i => !i.Removed && i.CurrentHull == room).ToList();
        var lines = new List<string>(Clean);
        if (room.WaterPercentage > 5) lines = ["{0}: у вас тут вода. Чините, моряки.", "{0}: сапоги промочил. Краденого нет."];
        else if (Character.CharacterList.Any(c => c.IsDead && c.IsHuman && c.CurrentHull == room)) lines = ["{0}: тут покойник. Приберите, люди всё-таки.", "{0}: тело. Соболезную. Краденого нет."];
        else if (things.Any(i => i.GetComponent<Barotrauma.Items.Components.Reactor>() is not null)) lines = ["{0}: реактор. Руками ничего не трогаю. Чисто.", "{0}: гудит ровно. Стержни ваши, претензий нет."];
        else if (things.Any(i => i.GetComponent<Barotrauma.Items.Components.Steering>() is not null)) lines = ["{0}: рубка. Капитан, у вас порядок.", "{0}: приборы на месте, краденого нет."];
        else if (things.Any(i => i.Prefab.Identifier.Value.Contains("medcabinet"))) lines = ["{0}: лекарства ваши, не трогаем.", "{0}: медотсек чистый. Во всех смыслах."];
        else if (things.Any(i => i.HasTag("turretammosource".ToIdentifier()) || i.HasTag("weaponcabinet".ToIdentifier()) || i.Prefab.Identifier.Value.Contains("weaponholder")))
            lines = ["{0}: боеприпасы свои, вопросов нет.", "{0}: арсенал в порядке. Оружие ваше — пусть лежит."];
        else if (things.Any(i => i.GetComponent<Barotrauma.Items.Components.Fabricator>() is not null)) lines = ["{0}: мастерская. Детали не наши, чисто.", "{0}: станки, железо. Ничего краденого."];
        var pick = lines.Where(l => l != lastRemark).OrderBy(_ => Random.Shared.Next()).First();
        lastRemark = pick;
        return string.Format(pick, room.DisplayName);
    }

    private static readonly string[] Clean =
    [
        "{0}: чисто.", "{0}: осмотрел, краденого нет.", "{0}: порядок, иду дальше.", "{0}: ничего нашего.",
        "{0}: пусто. Следующий отсек.", "{0}: всё ваше, претензий нет.",
    ];
}

/// <summary>An outpost guard walks his share of our rooms, searches each, then goes back to where he stood.</summary>
internal sealed class InspectObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics inspect".ToIdentifier();
    // Guests in our sub (outpost guards, a patrol) and our men on their shuttle: the game allows an objective only in the bot's own
    // team's sub unless told otherwise — without this it was dropped the moment they crossed the hatch (0 rooms searched in 0 s).
    protected override bool AllowInAnySub => true;
    public override bool IgnoreUnsafeHulls => true;
    private readonly List<Hull> rooms;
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
        this.rooms = new List<Hull>(rooms);
        total = this.rooms.Count;
        this.seize = seize;
        homeHull = home ?? character.CurrentHull;
        this.log = log;
        this.stillOn = stillOn;
        this.title = title;
        if (character.TeamID != CharacterTeamType.Team1) Inspection.Searching(character, true);
    }

    protected override void OnCompleted()
    {
        Inspection.Searching(character, false);
        base.OnCompleted();
    }

    protected override void OnAbandon()
    {
        Inspection.Searching(character, false);
        base.OnAbandon();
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
        if (!stillOn()) { Finish(); return; }
        // Out of time: whatever is left unsearched, they leave.
        if (elapsed > 420 && !returning)
        {
            foreach (var o in subObjectives.ToList()) o.Abandon = true;
            Leave();
            return;
        }
        if (returning && (leaving += deltaTime) > 100) { Out(); return; }
        if (subObjectives.Any()) return;
        if (pause > 0) { pause -= deltaTime; return; }

        if (returning)
        {
            if (homeHull is null || character.CurrentHull == homeHull) { Finish(); return; }
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(homeHull, character, objectiveManager),
                onCompleted: () => { RemoveSubObjective(ref walk); Finish(); }, onAbandon: () =>
                {
                    RemoveSubObjective(ref walk);
                    // The way out lost for a moment: three tries, then he is put out (an outpost guard left aboard sailed away with us).
                    if (++outTries >= 3) Out(); else pause = 5;
                });
            return;
        }
        if (rooms.Count == 0) { Leave(); return; }
        // The nearest of his rooms next.
        current ??= rooms.OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).First();
        var room = current;
        if (character.CurrentHull == room)
        {
            rooms.Remove(room);
            current = null;
            searched.Add(room.DisplayName.Value);
            if (seize) Inspection.Search(character, room);
            pause = 4;
            return;
        }
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(room, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () =>
            {
                RemoveSubObjective(ref walk);
                // A path the game lost for a moment (a door closing, the inspector pushed aside in a scuffle): once more in 5 s
                // before the room is written off. Vasili Klein and Edgar Whitely wrote off all 8 rooms each «in 0 s» (22:16).
                if (retried.Add(room)) { pause = 5; return; }
                rooms.Remove(room);
                current = null;
                unreachable.Add(room.DisplayName.Value);
            });
    }

    private readonly HashSet<Hull> retried = new();
    private Hull? current;
    private float leaving;
    private int outTries;

    /// <summary>
    /// In the room: the walk ends there, not at its very middle, which may be out of reach. 40 s on the way to one room: given up
    /// (he shuffled at a wall for up to seven minutes).
    /// </summary>
    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (returning || current is null || walk is null) { onWay = 0; return; }
        onWay += deltaTime;
        inside = character.CurrentHull == current ? inside + deltaTime : 0;
        if (inside > 1.2f) { inside = onWay = 0; RemoveSubObjective(ref walk); return; }
        if (onWay < 40) return;
        onWay = 0;
        RemoveSubObjective(ref walk);
        unreachable.Add(current.DisplayName.Value);
        rooms.Remove(current);
        current = null;
    }

    private float onWay, inside;

    private void Leave()
    {
        returning = true;
        if (seize) character.Speak("Осмотр закончил, выхожу.", identifier: "ntcslogistics.inspection.leave".ToIdentifier(), minDurationBetweenSimilar: 5);
    }

    /// <summary>Could not walk out: an outpost guard is set back where he stood; the others' own logic gathers them at the hatch.</summary>
    private void Out()
    {
        if (homeHull is { Removed: false, Submarine.Info.IsOutpost: true } && character.Submarine != homeHull.Submarine && !character.IsIncapacitated)
        {
            character.TeleportTo(homeHull.WorldPosition);
            log($"досмотр: {character.Name} не нашёл выхода с подлодки — возвращён на аванпост", Color.Gray);
        }
        Finish();
    }

    private void Finish()
    {
        if (IsCompleted) return;
        IsCompleted = true;
        if (title.Length == 0) return;   // the arrest party's search: no report of its own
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
        current = null;
    }
}
