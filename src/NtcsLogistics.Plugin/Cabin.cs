using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The captain's free time: under way, with nothing to do (not at the helm, no alert, nothing of his own to see to), he goes to his
/// cabin, shuts the door behind him and lies down on the bunk (no bunk or it is taken — a chair). At a stop as well. Any real work, an alert or the helm takes him out at once;
/// the game's bots open the door when they need to pass.
/// </summary>
internal static class Cabin
{
    private const float Interval = 5;
    private static float timer;

    internal static Hull? Room(Submarine sub) => SubCache.GetHulls(sub).FirstOrDefault(h => (h.RoomName ?? "").Contains("капитан", StringComparison.OrdinalIgnoreCase)
        || (h.RoomName ?? "").Contains("captain", StringComparison.OrdinalIgnoreCase));

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub || Level.Loaded is null) return;
        if (SubCache.CaptainBot() is not { } captain || captain.Submarine != sub || !Life.Able(captain) || captain.AIController is not HumanAIController ai) return;
        if (Readiness.Current > Readiness.Grade.Боевая || Navigator.Bot() == captain) return;
        if (ai.ObjectiveManager.Objectives.Any(o => o is CabinObjective) || ai.ObjectiveManager.CurrentObjective is not (null or AIObjectiveIdle)) return;
        if (captain.CurrentOrders?.Any(o => o.Identifier != "dismissed") == true) return;
        if (Room(sub) is not { } cabin || cabin.WaterPercentage > 10 || cabin.FireSources.Count > 0) return;
        ai.ObjectiveManager.AddObjective(new CabinObjective(captain, ai.ObjectiveManager, cabin));
        print($"капитан {captain.Name}: свободное время — к себе в «{cabin.DisplayName.Value}»", null);
    }
}

internal sealed class CabinObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics cabin".ToIdentifier();
    private readonly Hull cabin;
    private AIObjectiveGoTo? walk;
    private bool doorShut;
    private float retry;

    internal CabinObjective(Character character, AIObjectiveManager manager, Hull cabin) : base(character, manager, priorityModifier: 1) => this.cabin = cabin;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Just above idling (and music): any duty comes first.
        Priority = Abandon || IsCompleted ? 0 : 22;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Readiness.Current > Readiness.Grade.Боевая || Navigator.Bot() == character || cabin.WaterPercentage > 10 || cabin.FireSources.Count > 0)
            IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (character.CurrentHull != cabin)
        {
            doorShut = false;
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(cabin, character, objectiveManager) { CloseEnough = 60 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        // Inside, away from the doorway: the door shut behind him, once (whoever needs in opens it).
        if (!doorShut && Math.Abs(character.WorldPosition.X - cabin.WorldRect.Center.X) < cabin.WorldRect.Width * 0.35f)
        {
            doorShut = true;
            foreach (var door in Item.ItemList.Where(i => !i.Removed && i.Submarine == cabin.Submarine).Select(i => i.GetComponent<Door>())
                         .Where(d => d is { IsOpen: true } && d.LinkedGap?.linkedTo.Contains(cabin) == true))
            {
                if (Character.CharacterList.Any(c => !c.IsDead && Vector2.Distance(c.WorldPosition, door!.Item.WorldPosition) < 80)) continue;
                door!.TrySetState(false, isNetworkMessage: false, sendNetworkMessage: true);
            }
        }
        character.AIController.SteeringManager.Reset();
        if (Seats.Sitting(character)) return;
        retry -= deltaTime;
        if (retry > 0) return;
        retry = 4;
        if ((Seats.Couch(cabin, character) ?? Seats.Free(cabin, character)) is not { } seat) return;
        if (Vector2.Distance(character.WorldPosition, seat.WorldPosition) > 80)
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(seat, character, objectiveManager) { CloseEnough = 50 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => RemoveSubObjective(ref walk));
            return;
        }
        seat.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    public override void OnDeselected()
    {
        Seats.Release(character);
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
