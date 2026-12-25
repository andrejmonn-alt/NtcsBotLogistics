using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// One loader is filled: the nearest good round for it into his hands, to the loader, the spent box out, the good one in — until every
/// slot is good. Instead of the game's order «Загрузить: боеприпасы для турелей»: with it an officer stood under the order for 3 min 48 s
/// while the capacitors, a fire and his suit kept pulling him away, and not one box was carried (25 Dec, 17:47–17:51: the coilgun
/// and the pulse laser silent beside twenty full boxes); and nobody could tell from the log at which step it failed.
/// </summary>
internal sealed class ReloadObjective : AIObjective
{
    private const float Reach = 160;
    private const float StepTimeout = 60;

    public override Identifier Identifier { get; set; } = "ntcs logistics reload".ToIdentifier();

    internal ItemContainer Loader { get; }
    internal Item? Round { get; private set; }
    /// <summary>Rounds put in.</summary>
    internal int Loaded { get; private set; }
    /// <summary>Why it was given up (for the log).</summary>
    internal string? Problem { get; private set; }

    /// <summary>When something last came of it: taken on, a box in his hands, a box in the loader.</summary>
    internal double Since { get; private set; } = Timing.TotalTime;

    private readonly HashSet<Item> unreachable = new();
    private AIObjectiveGoTo? walk;
    private float step;

    internal ReloadObjective(Character character, AIObjectiveManager manager, ItemContainer loader) : base(character, manager, priorityModifier: 1)
        => Loader = loader;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Above the guns and the screens (orders 60–70, the hydrophone 72); below an arrest (85), a rescue, a fire, a flooded room.
        Priority = Abandon || IsCompleted ? 0 : 78;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Loader.Item.Removed || Outpost.Docked()) Give("заряжать уже не нужно");
        return !Abandon && IsCompleted;
    }

    internal void Give(string why)
    {
        if (Abandon || IsCompleted) return;
        Problem = why;
        Abandon = true;
    }

    protected override void Act(float deltaTime)
    {
        step += deltaTime;
        var carrying = Round is { Removed: false } r && r.ParentInventory == character.Inventory;
        if (step > StepTimeout)
        {
            step = 0;
            Stop();
            if (carrying || Round is null) { Give(carrying ? "не дошёл до зарядника за минуту" : "минуту искал боеприпас"); return; }
            unreachable.Add(Round);
            Round = null;
            return;
        }
        if (!Ammo.Wants(Loader)) { IsCompleted = true; return; }

        if (!carrying)
        {
            if (Round is null || Round.Removed || Round.GetRootInventoryOwner() is Character || Ammo.InLoader(Round))
            {
                Stop();
                Round = Ammo.RoundsFor(Loader, character.Submarine).Where(i => !unreachable.Contains(i) && !Ammo.Claimed(i, this))
                    .OrderBy(i => Loader.Inventory.AllItems.Any(o => o.Prefab == i.Prefab) ? 0 : 1)
                    .ThenBy(i => Way(character.WorldPosition, i.WorldPosition) + Way(i.WorldPosition, Loader.Item.WorldPosition))
                    .FirstOrDefault();
                step = 0;
                if (Round is null)
                {
                    if (Loaded > 0) IsCompleted = true;
                    else Give(unreachable.Count > 0 ? $"до боеприпасов не дойти ({unreachable.Count})" : "нечем заряжать");
                }
                return;
            }
            var holder = Round.RootContainer ?? Round;
            if (!At(holder)) { GoTo(holder, () => { if (Round is { } lost) unreachable.Add(lost); Round = null; }); return; }
            Stop();
            // A box takes both hands: what he holds goes into his pockets, or on the floor when they are full.
            if (character.AIController is HumanAIController ai && ai.TakeItem(Round, character.Inventory, equip: true, storeUnequipped: true)) { step = 0; Since = Timing.TotalTime; }
            else { unreachable.Add(Round); Round = null; }
            return;
        }

        if (!At(Loader.Item)) { GoTo(Loader.Item, () => Give("к заряднику не пройти")); return; }
        Stop();
        var spent = Loader.Inventory.AllItems.Where(Ammo.Spent).ToList();
        if (!Loader.Inventory.CanBePut(Round!) && spent.Count > 0) spent[0].Drop(character);
        if (!Loader.Inventory.TryPutItem(Round!, character)) { Give("боеприпас не лёг в зарядник"); return; }
        Loaded++;
        Since = Timing.TotalTime;
        Round = null;
        step = 0;
    }

    /// <summary>The distance to walk, roughly: a deck up or down costs more than the same along the corridor.</summary>
    private static float Way(Vector2 a, Vector2 b) => MathF.Abs(a.X - b.X) + 4 * MathF.Abs(a.Y - b.Y);

    private bool At(Item target)
    {
        var d = target.WorldPosition - character.WorldPosition;
        return MathF.Abs(d.X) < Reach && MathF.Abs(d.Y) < Reach + 60 && (target.CurrentHull is null || character.CurrentHull == target.CurrentHull)
            || character.CanInteractWith(target, checkLinked: false);
    }

    private void GoTo(Item target, Action lost) =>
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 100 },
            onCompleted: () => RemoveSubObjective(ref walk),
            onAbandon: () => { RemoveSubObjective(ref walk); lost(); });

    private void Stop()
    {
        if (walk is not null) RemoveSubObjective(ref walk);
    }

    /// <summary>He is torn away or gives it up with a box in his hands: it goes on the floor, where the next man finds it.</summary>
    internal void Release()
    {
        if (Round is { Removed: false } r && r.ParentInventory == character.Inventory) r.Drop(character);
        Round = null;
    }

    public override void OnDeselected()
    {
        base.OnDeselected();
        Release();
    }

    protected override void OnAbandon()
    {
        base.OnAbandon();
        Release();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
        step = 0;
    }
}
