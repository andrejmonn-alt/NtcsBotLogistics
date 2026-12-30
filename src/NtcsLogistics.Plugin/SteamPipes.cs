using System.Collections;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Steam pipes of the Submarine Tilt mod (PYRODESTRUCTION): when the reactor overheats or is damaged, a pipe of the sub bursts and
/// a jet of steam burns everyone near it until the leak is welded — a welding torch aimed at the jet for a few seconds. The navigator
/// of Legat-3 died of such burns. The game's bots know nothing of these pipes: a mechanic (an engineer if no mechanic is free),
/// in a suit if he has one, takes a welding torch to every burst pipe. Read through reflection — without Submarine Tilt nothing
/// happens.
/// </summary>
internal static class SteamPipes
{
    private const float Interval = 2;
    private static float timer;
    private static bool looked;
    private static FieldInfo? networksField, nodesField, stateField, progressField, localPosField, hullField, subField;
    private static MethodInfo? worldPos;
    private static readonly Dictionary<object, double> reported = new();
    /// <summary>Who found no suit for the steam, and when.</summary>
    internal static readonly Dictionary<ushort, double> NoSuit = new();

    internal static void Reset()
    {
        looked = false;
        networksField = nodesField = stateField = progressField = localPosField = hullField = subField = null;
        worldPos = null;
        reported.Clear();
        sentAway.Clear();
        NoSuit.Clear();
    }

    private static bool Find()
    {
        if (looked) return networksField is not null;
        looked = true;
        try
        {
            var system = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name?.StartsWith("SubmarineTilt", StringComparison.OrdinalIgnoreCase) == true)
                .Select(a => a.GetType("SubmarineTilt.SteamPipeSystem")).FirstOrDefault(t => t is not null);
            if (system is null) return false;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            networksField = system.GetField("Networks", any);
            worldPos = system.GetMethod("GetNodeVisualWorldPos", any);
            var asm = system.Assembly;
            var net = asm.GetType("ReactorPipeNetwork") ?? asm.GetTypes().FirstOrDefault(t => t.Name == "ReactorPipeNetwork");
            var node = asm.GetType("SteamPipeNode") ?? asm.GetTypes().FirstOrDefault(t => t.Name == "SteamPipeNode");
            if (net is null || node is null) { networksField = null; return false; }
            nodesField = net.GetField("Nodes", any);
            subField = net.GetField("Sub", any);
            stateField = node.GetField("State", any);
            progressField = node.GetField("RepairProgress", any);
            localPosField = node.GetField("LocalPos", any);
            hullField = node.GetField("Hull", any);
            if (nodesField is null || stateField is null || localPosField is null) networksField = null;
            return networksField is not null;
        }
        catch { networksField = null; return false; }
    }

    /// <summary>A burst pipe: the node object (its identity), where the jet comes out, the room.</summary>
    /// <summary>WorldPos — where the jet is drawn (turned with the tilted sub); Local/Sub — where the game checks the weld.</summary>
    internal sealed record Burst(object Node, Vector2 WorldPos, Hull? Hull, Vector2 Local, Submarine Sub)
    {
        /// <summary>The pipe in the unturned frame the torch's ray is tested in (SubmarineTilt: the ray must pass within 92 px of it).</summary>
        internal Vector2 PhysicsWorld => Sub.WorldPosition + Local;
    }

    internal static List<Burst> Bursts(Submarine sub)
    {
        var list = new List<Burst>();
        if (!Find()) return list;
        try
        {
            if (networksField!.GetValue(null) is not IDictionary networks) return list;
            foreach (var net in networks.Values)
            {
                if (net is null || subField?.GetValue(net) is not Submarine s || s != sub) continue;
                if (nodesField!.GetValue(net) is not IEnumerable nodes) continue;
                foreach (var node in nodes)
                {
                    if (node is null || Convert.ToInt32(stateField!.GetValue(node)) != 2) continue;   // Ruptured
                    var local = (Vector2)localPosField!.GetValue(node)!;
                    var world = worldPos?.Invoke(null, [s, local, false]) is Vector2 w ? w : s.WorldPosition + local;
                    list.Add(new Burst(node, world, hullField?.GetValue(node) as Hull, local, s));
                }
            }
        }
        catch { /* a version of the mod we do not know: leave it */ }
        return list;
    }

    internal static bool Sealed(object node)
    {
        try { return stateField is null || Convert.ToInt32(stateField.GetValue(node)) != 2; }
        catch { return true; }
    }

    internal static float Progress(object node)
    {
        try { return progressField?.GetValue(node) is float f ? f : 0; }
        catch { return 0; }
    }

    private static readonly Dictionary<ushort, double> sentAway = new();

    /// <summary>Whoever is not welding gets out of the jet's room: the steam burned the navigation room's people (01:06–01:07).</summary>
    private static void Clear(List<Burst> bursts, Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsBot || c.IsDead || c.IsIncapacitated || !c.IsOurCrew() || c.Submarine != sub || c.AIController is not HumanAIController ai) continue;
            if (ai.ObjectiveManager.Objectives.Any(o => o is SteamWeldObjective)) continue;
            var burst = bursts.FirstOrDefault(b => b.Hull is not null && c.CurrentHull == b.Hull && Vector2.Distance(c.WorldPosition, b.WorldPos) < 500);
            if (burst?.Hull is not { } hull || sentAway.TryGetValue(c.ID, out var at) && now - at < 15) continue;
            var refuge = hull.GetConnectedHulls(includingThis: false, searchDepth: 2)
                .Where(h => !h.IsWetRoom && h.WaterPercentage < 30 && h.FireSources.Count == 0 && bursts.All(b => b.Hull != h))
                .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, c.WorldPosition)).FirstOrDefault();
            if (refuge is null) continue;
            sentAway[c.ID] = now;
            if (c.SelectedItem is not null) c.SelectedItem = null;
            ai.ObjectiveManager.AddObjective(new LeaveRoomObjective(c, ai.ObjectiveManager, refuge));
        }
    }

    internal static bool Bursting(Hull? hull) => hull?.Submarine is { } s && Bursts(s).Any(b => b.Hull == hull);

    internal static Item? Torch(Character c) => c.Inventory?.FindItem(i => i.Prefab.Identifier.Value.Contains("weldingtool", StringComparison.OrdinalIgnoreCase)
        && i.OwnInventory?.AllItems.Any(f => f.Condition > 0) == true, recursive: true);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        var bursts = Bursts(sub);
        if (bursts.Count == 0) return;
        Clear(bursts, sub, print);
        var busy = Character.CharacterList.Where(c => c.AIController is HumanAIController a)
            .SelectMany(c => ((HumanAIController)c.AIController).ObjectiveManager.Objectives.OfType<SteamWeldObjective>()).Select(o => o.Node).ToHashSet();
        foreach (var burst in bursts.Where(b => !busy.Contains(b.Node)))
        {
            var welder = Mechanic.Bots().Concat(Engineer.Bots())
                .Where(b => b.Submarine == sub && Torch(b) is not null && b.AIController is HumanAIController a
                    && !(NoSuit.TryGetValue(b.ID, out var refused) && Timing.TotalTime - refused is >= 0 and < 40)
                    && !a.ObjectiveManager.Objectives.Any(o => o is SteamWeldObjective or DragObjective) && b.SelectedCharacter is null)
                .OrderBy(b => b.HasJob("mechanic") ? 0 : 1)
                .ThenBy(b => b.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) is not null ? 0 : 1)
                .ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, burst.WorldPos)).FirstOrDefault();
            if (welder?.AIController is not HumanAIController ai) continue;
            ai.ObjectiveManager.AddObjective(new SteamWeldObjective(welder, ai.ObjectiveManager, burst, print));
            busy.Add(burst.Node);
            if (!reported.TryGetValue(burst.Node, out var at) || Timing.TotalTime - at > 60)
            {
                reported[burst.Node] = Timing.TotalTime;
                Ustav.Report(welder, $"Прорыв паровой трубы — {burst.Hull?.DisplayName.Value ?? "отсек"}. Иду заваривать, всем от струи!", Channel.Emergency,
                    identifier: "ntcslogistics.steam".ToIdentifier(), minDurationBetweenSimilar: 15);
                print($"пар: прорыв трубы в «{burst.Hull?.DisplayName.Value ?? "?"}» — заваривает {welder.Name}", Color.Orange);
            }
        }
    }
}

/// <summary>Goes to a burst steam pipe and holds a welding torch on the jet until Submarine Tilt reports it sealed.</summary>
internal sealed class SteamWeldObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics steam weld".ToIdentifier();
    public override bool ForceRun => true;
    // Without this the game takes the suit off him in a dry room between two steps: he put it on, lost it, «found no suit» and gave up,
    // four mechanics in turn, 31 times in ten minutes (26 Dec, 16:36–16:46), with 40 suits aboard.
    public override bool KeepDivingGearOn => true;
    internal object Node => burst.Node;
    private readonly SteamPipes.Burst burst;
    private readonly Action<string, Color?> print;
    private AIObjectiveGoTo? walk;
    private float elapsed, welding;

    internal SteamWeldObjective(Character character, AIObjectiveManager manager, SteamPipes.Burst burst, Action<string, Color?> print)
        : base(character, manager, priorityModifier: 1)
    {
        this.burst = burst;
        this.print = print;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Like a breach: above orders and the routine, below a fire on him and flight.
        Priority = Abandon || IsCompleted ? 0 : 75;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (SteamPipes.Sealed(burst.Node))
        {
            if (!IsCompleted) print($"пар: {character.Name} заварил трубу в «{burst.Hull?.DisplayName.Value ?? "?"}» за {welding:0} с сварки", Color.LightGreen);
            IsCompleted = true;
        }
        else if (elapsed > 150) Quit($"не заварил за 150 с (сварка {welding:0} с, прогресс {SteamPipes.Progress(burst.Node):0.##}{(welding < 1 ? $"; {Doing}" : "")})");
        return IsCompleted;
    }

    /// <summary>What kept him from it, for the log.</summary>
    private string Doing
    {
        get
        {
            var to = burst.PhysicsWorld - character.WorldPosition;
            return $"{(suitUp is not null ? "искал скафандр" : walk is not null ? "шёл к отсеку" : "подходил к струе")}, он в «{character.CurrentHull?.DisplayName.Value ?? "воде"}», до струи {to.X / 100:0.0} м вбок и {to.Y / 100:0.0} м вверх{(character.IsClimbing ? ", на трапе" : "")}";
        }
    }

    private void Quit(string why)
    {
        if (Abandon) return;
        Abandon = true;
        print($"пар: {character.Name} бросил трубу в «{burst.Hull?.DisplayName.Value ?? "?"}» — {why}", Color.Orange);
    }

    private AIObjectiveFindDivingGear? suitUp;
    private bool suitTried;
    private float logTimer;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        if (SteamPipes.Torch(character) is not { } torch) { Quit("нет сварочного аппарата с топливом"); return; }
        // Into the steam only in a suit (the jet burns through a uniform: Winston Banks, 01:07): one is fetched first if there is one.
        if (!suitTried && character.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) is null)
        {
            suitTried = true;
            TryAddSubObjective(ref suitUp, constructor: () => new AIObjectiveFindDivingGear(character, needsDivingSuit: true, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref suitUp), onAbandon: () => RemoveSubObjective(ref suitUp));
            return;
        }
        // No suit found: not into the jet without one — three went one after another and were carried out burnt (25 Dec, 19:40).
        if (character.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) is null)
        {
            SteamPipes.NoSuit[character.ID] = Timing.TotalTime;
            Quit("скафандра не нашёл, в пар без него не пойду");
            return;
        }
        // Distances and aim in the unturned frame the weld is checked in: aimed at the drawn jet, the torch missed it whenever the
        // sub was tilted — 150 s of welding at progress 0 (round 7, 12:49–12:52), and 2 s when she lay level.
        var toJet = burst.PhysicsWorld - character.WorldPosition;
        // On foot only the horizontal distance can be closed: a pipe under the ceiling stayed 2 m above him, the old check
        // (160 px straight-line) never passed, and he stood under it for 150 s without lighting the torch (round 5, 02:12–02:15).
        var far = character.InWater || character.CurrentHull != burst.Hull ? toJet.Length() > 160 : Math.Abs(toJet.X) > 70;
        if (far)
        {
            if (burst.Hull is { } hull && character.CurrentHull != hull)
            {
                TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager) { CloseEnough = 100 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Quit("не дошёл до отсека"); });
                return;
            }
            var dir = toJet;
            if (!character.InWater) dir.Y = 0;
            if (dir.LengthSquared() > 1) character.AIController.SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(dir));
            return;
        }
        character.AIController.SteeringManager.Reset();
        if (!character.HeldItems.Contains(torch))
        {
            // Hands free first (the wrench he was repairing with stayed in them, and he "welded" with it: 01:06).
            foreach (var held in character.HeldItems.Where(i => i != torch).ToList())
                character.Inventory.TryPutItem(held, character, CharacterInventory.AnySlot);
            if (!character.Inventory.TryPutItem(torch, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand })
                && !character.Inventory.TryPutItem(torch, character, new List<InvSlotType> { InvSlotType.RightHand }))
            {
                if ((logTimer -= deltaTime) <= 0) { logTimer = 10; print($"пар: {character.Name} не может взять сварку в руки", Color.Orange); }
            }
            return;
        }
        // Aim at the jet and hold the trigger, as the game's own bots weld a breach.
        character.CursorPosition = burst.PhysicsWorld;
        if (character.Submarine is { } s) character.CursorPosition -= s.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        welding += deltaTime;
        if ((logTimer -= deltaTime) <= 0)
        {
            logTimer = 10;
            print($"пар: {character.Name} варит трубу — {welding:0} с, прогресс {SteamPipes.Progress(burst.Node):0.##}", null);
        }
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}

/// <summary>Out of a room (a steam jet in it): to the given one, above the routine and the guns, below flight from fire.</summary>
internal sealed class LeaveRoomObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics leave room".ToIdentifier();
    public override bool ForceRun => true;
    private readonly Hull refuge;
    private AIObjectiveGoTo? walk;
    private float elapsed;

    internal LeaveRoomObjective(Character character, AIObjectiveManager manager, Hull refuge) : base(character, manager, priorityModifier: 1) => this.refuge = refuge;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 82;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (character.CurrentHull == refuge || elapsed > 30) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(refuge, character, objectiveManager) { CloseEnough = 100 },
            onCompleted: () => { RemoveSubObjective(ref walk); IsCompleted = true; }, onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
