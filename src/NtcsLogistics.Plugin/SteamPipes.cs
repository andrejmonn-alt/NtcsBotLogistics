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

    internal static void Reset()
    {
        looked = false;
        networksField = nodesField = stateField = progressField = localPosField = hullField = subField = null;
        worldPos = null;
        reported.Clear();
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
    internal sealed record Burst(object Node, Vector2 WorldPos, Hull? Hull);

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
                    list.Add(new Burst(node, world, hullField?.GetValue(node) as Hull));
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
        var busy = Character.CharacterList.Where(c => c.AIController is HumanAIController a)
            .SelectMany(c => ((HumanAIController)c.AIController).ObjectiveManager.Objectives.OfType<SteamWeldObjective>()).Select(o => o.Node).ToHashSet();
        foreach (var burst in bursts.Where(b => !busy.Contains(b.Node)))
        {
            var welder = Mechanic.Bots().Concat(Engineer.Bots())
                .Where(b => b.Submarine == sub && Torch(b) is not null && b.AIController is HumanAIController a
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
            if (!IsCompleted) print($"пар: {character.Name} заварил трубу в «{burst.Hull?.DisplayName.Value ?? "?"}»", Color.LightGreen);
            IsCompleted = true;
        }
        else if (elapsed > 120) Abandon = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (SteamPipes.Torch(character) is not { } torch) { Abandon = true; return; }
        var toJet = burst.WorldPos - character.WorldPosition;
        if (toJet.Length() > 160)
        {
            if (subObjectives.Any()) return;
            if (burst.Hull is { } hull && character.CurrentHull != hull)
            {
                TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager) { CloseEnough = 100 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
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
            character.Inventory.TryPutItem(torch, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand });
            return;
        }
        // Aim at the jet and hold the trigger, as the game's own bots weld a breach.
        character.CursorPosition = burst.WorldPos;
        if (character.Submarine is { } s) character.CursorPosition -= s.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        welding += deltaTime;
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
