using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The lifeline: a bot of ours outside, close to the hull, who is out of air or unconscious and whom nobody brings in, is hauled into an
/// airlock. The game's paths from open water back to a hatch fail too often: on 26 Dec a miner hung at the hull for six minutes and
/// choked, and the officer who went for him died there.
/// </summary>
internal static class Lifeline
{
    private const float Interval = 2, Reach = 6000;
    /// <summary>Seconds in trouble before the line is pulled: rescuers get their chance first.</summary>
    private const float Conscious = 30, Unconscious = 60;
    private static readonly Identifier OxygenSource = "oxygensource".ToIdentifier(), Suit = "deepdiving".ToIdentifier();
    private static readonly Dictionary<ushort, float> trouble = new();
    private static float timer;

    internal static bool HasAir(Character c, float percent) => HumanAIController.HasDivingSuit(c, conditionPercentage: percent);

    /// <summary>The worn suit's container, when the tank in it is below 60%; null when it will do (or no suit is worn).</summary>
    internal static ItemContainer? LowTank(Character c) =>
        HasAir(c, 60) ? null : c.Inventory?.FindEquippedItemByTag(Suit)?.GetComponent<ItemContainer>();

    internal static AIObjectiveContainItem FreshTank(Character c, ItemContainer suit, AIObjectiveManager manager)
    {
        var slot = suit.FindSuitableSubContainerIndex(OxygenSource);
        var objective = new AIObjectiveContainItem(c, OxygenSource, suit, manager)
        {
            AllowToFindDivingGear = false,
            ConditionLevel = 60,
            RemoveExistingWhenNecessary = true,
            TargetSlot = slot,
        };
        objective.RemoveExistingPredicate = i => objective.IsInTargetSlot(i);
        return objective;
    }

    /// <summary>The nearest room of the sub with a way out into the sea he may use (not a hatch marked «ignore», like the guardhouse's).</summary>
    internal static Hull? Airlock(Character c, Submarine sub) => WayPoint.WayPointList
        .Where(w => w.Submarine == sub && w.ConnectedGap is { IsRoomToRoom: false }
            && (w.ConnectedDoor is not { } door || !door.IsStuck && !door.Item.IgnoreByAI(c) && door.HasAccess(c)))
        .SelectMany(w => w.linkedTo.OfType<WayPoint>().Append(w).Where(i => i.CurrentHull is not null).Select(i => (Door: w, Room: i.CurrentHull!)))
        .Where(x => x.Room.Submarine == sub)
        .OrderBy(x => Vector2.DistanceSquared(x.Door.WorldPosition, c.WorldPosition))
        .Select(x => x.Room).FirstOrDefault();

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        var seen = new HashSet<ushort>();
        foreach (var c in Character.CharacterList.ToList())
        {
            if (!c.IsBot || !c.IsHuman || c.IsDead || c.Removed || !c.IsOurCrew() || c.Submarine is not null || c.CurrentHull is not null) continue;
            if (Mechanic.DistanceToHull(sub, c.WorldPosition) > Reach) continue;
            if (!c.IsIncapacitated && HasAir(c, 8)) continue;
            // Somebody has him by the arm.
            if (c.SelectedBy is { IsDead: false, IsIncapacitated: false }) continue;
            seen.Add(c.ID);
            var time = trouble[c.ID] = trouble.GetValueOrDefault(c.ID) + Interval;
            if (time < (c.IsIncapacitated ? Unconscious : Conscious)) continue;
            if (Airlock(c, sub) is not { } room) continue;
            trouble.Remove(c.ID);
            c.TeleportTo(room.WorldPosition);
            var caller = Life.Bots().Where(b => b != c && Life.Able(b) && b.Submarine == sub).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, room.WorldPosition)).FirstOrDefault();
            caller?.Report($"Вытянули {c.Name} на страховочном тросе — {room.DisplayName.Value}! {(c.IsIncapacitated ? "Врача!" : "Воздух кончался.")}",
                identifier: $"ntcslogistics.lifeline.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            print($"трос: {c.Name} {(c.IsIncapacitated ? "без сознания" : "без воздуха")} за бортом {time:0} с — вытянут в «{room.DisplayName.Value}»", Color.Orange);
        }
        foreach (var id in trouble.Keys.Where(id => !seen.Contains(id)).ToList()) trouble.Remove(id);
    }
}
