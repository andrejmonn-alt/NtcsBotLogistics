using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Shore leave for our crew bots. At each outpost stop every bot of ours, once he is free (no work on), may with a 35% chance take
/// a drink: one bottle — beer or rum — and drink it to the bottom. If none is to be found on him or in our sub, one cigar instead,
/// smoked to the end. Only what is ours (his pockets, our sub's lockers): nothing is taken from the outpost (that would be theft).
/// One a stop at most. One beer leaves him merry (drunk ≈ 24), well short of the 40 at which the captain has him arrested.
/// </summary>
internal static class Leisure
{
    private const double Chance = 0.35;
    internal static readonly string[] Drinks = ["beerbottle1", "beerbottle2", "rum"];
    internal static readonly string[] Smokes = ["cigarette", "cigar"];

    private static readonly HashSet<ushort> decided = new();
    internal static readonly HashSet<Item> Taken = new();
    private static readonly Random random = new();
    private static float timer = 15;

    internal static void Reset()
    {
        decided.Clear();
        Taken.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 10;
        if (!Logistics.RunsAi) return;
        if (!Outpost.Docked() || Submarine.MainSub is not { } sub)
        {
            // Back at sea: the next stop is a new chance for everyone.
            decided.Clear();
            Taken.RemoveWhere(i => i.Removed);
            return;
        }
        foreach (var bot in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed
                     && c.IsOurCrew() && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle }
                     && !decided.Contains(c.ID)).ToList())
        {
            decided.Add(bot.ID);
            if (random.NextDouble() >= Chance) continue;
            var drink = Find(bot, sub, Drinks);
            var item = drink ?? Find(bot, sub, Smokes);
            if (item is null)
            {
                print($"досуг: {bot.Name} хотел выпить или закурить — на борту ни бутылки, ни сигары", Color.Gray);
                continue;
            }
            if (bot.AIController is not HumanAIController ai) continue;
            Taken.Add(item);
            ai.ObjectiveManager.AddObjective(new LeisureObjective(bot, ai.ObjectiveManager, item, drink is not null));
            print($"досуг: {bot.Name} — {(drink is not null ? "выпивает" : "курит")} «{item.Name}»", null);
        }
    }

    /// <summary>His own first, then anything of the kind lying in our sub that nobody carries.</summary>
    private static Item? Find(Character bot, Submarine sub, string[] kinds)
    {
        bool Kind(Item i) => !i.Removed && !Taken.Contains(i) && kinds.Contains(i.Prefab.Identifier.Value) && i.Condition > 1;
        if (bot.Inventory?.FindItem(Kind, recursive: true) is { } own) return own;
        return Item.ItemList.Where(i => Kind(i) && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character)
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition)).FirstOrDefault();
    }
}

/// <summary>Fetches the bottle (or cigar), takes it in hand and drinks (smokes) it to the end: the item's own use, held down.</summary>
internal sealed class LeisureObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics leisure".ToIdentifier();

    private static readonly string[] DrinkLines =
        ["Ну, за стоянку.", "За флот! По одной.", "Пропущу бутылочку, пока стоим.", "За тех, кто в море."];
    private static readonly string[] SmokeLines =
        ["Перекур.", "Пять минут — покурить.", "Пока стоим — подымлю.", "Огонька не найдётся? А, сам."];

    private readonly Item item;
    private readonly bool drink;
    private AIObjectiveGoTo? walk;
    private float using_, elapsed;
    private bool said;

    internal LeisureObjective(Character character, AIObjectiveManager manager, Item item, bool drink) : base(character, manager, priorityModifier: 1)
    {
        this.item = item;
        this.drink = drink;
    }

    /// <summary>Just above idling, like the music: any real work comes first.</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 21;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        // Drunk or smoked away: the game removes the empty bottle and the stub itself.
        if (item.Removed || using_ > 0 && item.Condition <= 0) { Done(); return; }
        if (elapsed > 120 || item.GetRootInventoryOwner() is Character other && other != character) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        if (!character.HeldItems.Contains(item))
        {
            if (item.GetRootInventoryOwner() != character && Vector2.Distance(character.WorldPosition, item.WorldPosition) > 100)
            {
                TryAddSubObjective(ref walk,
                    constructor: () => new AIObjectiveGoTo(item, character, objectiveManager) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref walk),
                    onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
                return;
            }
            if (!character.Inventory.TryPutItem(item, character, new List<InvSlotType> { InvSlotType.RightHand })
                && !character.Inventory.TryPutItem(item, character, new List<InvSlotType> { InvSlotType.LeftHand }))
                Abandon = true;
            return;
        }
        if (!said)
        {
            said = true;
            var lines = drink ? DrinkLines : SmokeLines;
            character.Speak(lines[new Random().Next(lines.Length)], identifier: $"ntcslogistics.leisure.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
        }
        // Held down like the right mouse button: the bottle empties (≈4 s), the cigar burns down (≈25 s).
        character.SetInput(InputType.Aim, false, true);
        using_ += deltaTime;
        if (using_ > 60) Done();
    }

    private void Done()
    {
        if (!item.Removed && character.HeldItems.Contains(item)) item.Drop(character);
        IsCompleted = true;
    }

    protected override void OnAbandon()
    {
        Leisure.Taken.Remove(item);
        base.OnAbandon();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
