using NtcsLogistics.Core;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// At an outpost stop: a free security officer takes a stranger's body aboard (an executed convict, a dead pirate, an outposter who
/// attacked us), drags it to our deconstructor, first puts everything the body carries into it — clothes, weapons, tools, cards — and
/// then the body itself (whatever organs and limbs are still on it go in as parts), and starts the machine; the materials go to the
/// crew. Only at the stop, never under way (there security has the guns and the hatches), and never one of our own dead.
/// </summary>
internal static class CorpseStrip
{
    private static readonly HashSet<ushort> done = new();

    internal static void Reset() => done.Clear();

    /// <summary>Bodies that still carry something worth taking apart (what the machine can take apart at all).</summary>
    internal static List<Item> Loot(Character corpse) => corpse.Inventory?.AllItems
        .Where(i => !i.Removed && i.Prefab.AllowDeconstruct && i.Prefab.Identifier.Value != "bodybag").ToList() ?? [];

    internal static void Update(List<Character> bots, Submarine sub, Func<Character, bool> busy, Action<string, Color?> print)
    {
        if (!Outpost.Docked()) { done.Clear(); return; }
        if (Deconstructor(sub) is null) return;
        var taken = bots.SelectMany(b => b.AIController is HumanAIController ai ? ai.ObjectiveManager.Objectives.OfType<StripObjective>().Select(o => o.Corpse) : [])
            .ToHashSet();
        var corpse = Character.CharacterList.FirstOrDefault(c => c.IsDead && c.IsHuman && !c.Removed && !c.IsOurCrew() && c.Submarine == sub
            && c.SelectedBy is null && !taken.Contains(c) && !done.Contains(c.ID));
        if (corpse is null) return;
        var officer = bots.Where(b => b.Submarine == sub && !busy(b) && b.AIController is HumanAIController a
                && a.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle or AIObjectiveGoTo
                && !a.ObjectiveManager.Objectives.Any(o => o is StripObjective or PostObjective))
            .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, corpse.WorldPosition)).FirstOrDefault();
        if (officer?.AIController is not HumanAIController ai) return;
        done.Add(corpse.ID);
        ai.ObjectiveManager.AddObjective(new StripObjective(officer, ai.ObjectiveManager, corpse, print));
        print($"СБ: {officer.Name} несёт тело {corpse.Name} к деконструктору — вещи и тело на разборку", Color.LightBlue);
    }

    internal static Deconstructor? Deconstructor(Submarine sub) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && i.Condition > 0)
        .Select(i => i.GetComponent<Deconstructor>())
        .FirstOrDefault(d => d is { InputContainer: not null } && d.HasPower);
}

/// <summary>Drags the body to the deconstructor, moves what it carries into it, starts it (<see cref="CorpseStrip"/>).</summary>
internal sealed class StripObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics strip".ToIdentifier();
    internal Character Corpse { get; }
    private readonly Action<string, Color?> print;
    private AIObjectiveGoTo? walk;
    private float elapsed, waitTimer;
    private int moved;
    private float bodyWait;

    internal StripObjective(Character character, AIObjectiveManager manager, Character corpse, Action<string, Color?> print)
        : base(character, manager, priorityModifier: 1)
    {
        Corpse = corpse;
        this.print = print;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 45;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (!Outpost.Docked() || Corpse.Removed || elapsed > 150) Finish(false);
        return IsCompleted;
    }

    private void Finish(bool ok)
    {
        if (IsCompleted || Abandon) return;
        if (character.SelectedCharacter == Corpse) character.DeselectCharacter();
        if (ok)
        {
            IsCompleted = true;
            print($"СБ: {character.Name} разобрал вещи {Corpse.Name} в деконструкторе — {moved} предм.", Color.LightBlue);
        }
        else Abandon = true;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        var sub = character.Submarine;
        if (sub is null || CorpseStrip.Deconstructor(sub) is not { } machine) { Finish(false); return; }

        // 1. The body to the machine.
        if (Vector2.Distance(Corpse.WorldPosition, machine.Item.WorldPosition) > 160)
        {
            if (character.SelectedCharacter != Corpse)
            {
                if (Vector2.Distance(character.WorldPosition, Corpse.WorldPosition) < 120 && character.CanInteractWith(Corpse))
                {
                    if (Beds.InBed(Corpse)) Beds.Release(Corpse);
                    character.SelectCharacter(Corpse);
                    return;
                }
                TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(Corpse, character, objectiveManager) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => Finish(false));
                return;
            }
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(machine.Item, character, objectiveManager) { CloseEnough = 90 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => Finish(false));
            return;
        }
        if (character.SelectedCharacter == Corpse) character.DeselectCharacter();
        if (!character.CanInteractWith(machine.Item))
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(machine.Item, character, objectiveManager) { CloseEnough = 60 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => Finish(false));
            return;
        }

        // 2. What the body carries into the machine, a piece every half second; full — start it and wait till it has room.
        waitTimer -= deltaTime;
        if (waitTimer > 0) return;
        waitTimer = 0.5f;
        var loot = CorpseStrip.Loot(Corpse);
        if (loot.Count == 0)
        {
            // 3. The body itself: what is left of it goes in as parts, the body is gone.
            // A full machine is let run first (20 s at most); what still does not fit goes on the floor by it.
            if (machine.InputContainer.Inventory.AllItems.Count() >= machine.InputContainer.Capacity && (bodyWait += 0.5f) < 20)
            {
                if (!machine.IsActive) machine.SetActive(active: true, user: character, createNetworkEvent: true);
                return;
            }
            Body(machine);
            if (!machine.IsActive) machine.SetActive(active: true, user: character, createNetworkEvent: true);
            Finish(true);
            return;
        }
        var next = loot.FirstOrDefault(i => machine.InputContainer.Inventory.CanBePut(i));
        if (next is not null && machine.InputContainer.Inventory.TryPutItem(next, character))
        {
            moved++;
            return;
        }
        if (!machine.IsActive) machine.SetActive(active: true, user: character, createNetworkEvent: true);
        // Full and running: wait. Something the machine will not take at all goes on the floor with the body's leftovers.
        if (next is null && !machine.InputContainer.Inventory.AllItems.Any()) { Body(machine); Finish(true); }
    }

    /// <summary>The organs and limbs still on the body (as the medic takes them, Neurotrauma's afflictions) into the machine; the rest next to it.</summary>
    private void Body(Deconstructor machine)
    {
        var parts = 0;
        foreach (var part in Harvest.Parts)
        {
            if (!ItemPrefab.Prefabs.TryGet(part.ItemId.ToIdentifier(), out var prefab)) continue;
            float damage;
            if (part.RemovedAffliction is { } removed)
            {
                if (Blood.Strength(Corpse, removed) > 0) continue;
                damage = part.DamageAffliction is { } d ? Blood.Strength(Corpse, d) : 0;
                Blood.AddAffliction(Corpse, removed, 100, character);
            }
            else if (part.Limb is { } limbName && Enum.TryParse<LimbType>(limbName, out var limbType)
                     && Corpse.AnimController.GetLimb(limbType) is { } limb
                     && Corpse.CharacterHealth.GetAffliction("amputation_nt".ToIdentifier(), limb) is null)
                damage = 0;
            else continue;
            for (var k = 0; k < part.Count; k++)
            {
                parts++;
                var condition = Math.Clamp(100 - damage, 1, 100);
                if (machine.InputContainer.Inventory.CanProbablyBePut(prefab)) Entity.Spawner?.AddItemToSpawnQueue(prefab, machine.InputContainer.Inventory, condition);
                else Entity.Spawner?.AddItemToSpawnQueue(prefab, machine.Item.WorldPosition, condition);
            }
        }
        // Whatever the machine would not take (and did not fit) stays on the floor by it, not inside the vanishing body.
        foreach (var item in Corpse.Inventory?.AllItems.ToList() ?? []) item.Drop(character);
        Entity.Spawner?.AddEntityToRemoveQueue(Corpse);
        character.Report($"Тело {Corpse.Name} — в деконструктор.", identifier: "ntcslogistics.stripbody".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"СБ: {character.Name} отправил тело {Corpse.Name} в деконструктор ({parts} частей)", Color.LightBlue);
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
