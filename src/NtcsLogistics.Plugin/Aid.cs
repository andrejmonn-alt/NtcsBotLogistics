using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Help without an order — a bot sees a crewmate (bot or player) in trouble and does what he can:
/// <list type="bullet">
/// <item>Out of air: a crewmate in diving gear whose tank is empty (or nearly), in water or outside — a bot with a spare oxygen tank
/// on him comes and swaps it in: the empty one out of the gear, the full one in.</item>
/// <item>Drowning bare: a crewmate under water without any diving gear — a bot with a spare mask (with air in it) puts it on him.</item>
/// <item>Down and nobody tending him: a crewmate lying unconscious outside the medbay, no medic bot coming — the nearest free bot
/// drags him to the medbay (a medic or the medical engine takes over there).</item>
/// <item>A welder run dry: a crewmate with a welding tool in hand and its fuel tank empty — a bot brings a full tank (his own, or
/// one from a locker aboard) and puts it in the tool.</item>
/// </list>
/// A comrade by character helps first and from further off; a coward hangs back from water. Nobody helps someone he loathes (−60),
/// unless it is life or death. Each helper says what he is doing; the helped one thinks better of him.
/// </summary>
internal static class Aid
{
    private static readonly Random random = new();
    private static readonly Dictionary<(ushort, string), double> handled = new();   // (recipient, kind) → when help was sent
    private static readonly HashSet<ushort> helping = new();
    private static Action<string, Color?> log = (_, _) => { };
    internal static void Log(string line) => log(line, Color.Orange);

    internal static void Reset()
    {
        handled.Clear();
        helping.Clear();
    }

    private static bool Recently(Character c, string kind, double seconds) =>
        handled.TryGetValue((c.ID, kind), out var at) && Timing.TotalTime - at < seconds;

    internal static bool Busy(Character c) => helping.Contains(c.ID);

    private static bool Diving(Item? i) => i is not null && i.HasTag("diving".ToIdentifier());

    private static Item? Gear(Character c)
    {
        var outer = c.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (Diving(outer)) return outer;
        var head = c.Inventory?.GetItemInLimbSlot(InvSlotType.Head);
        return Diving(head) ? head : null;
    }

    private static bool IsTank(Item i) => i.HasTag("oxygensource".ToIdentifier()) || i.Prefab.Identifier.Value.Contains("oxygen", StringComparison.OrdinalIgnoreCase) && i.HasTag("tank".ToIdentifier())
        || i.Prefab.Identifier.Value is "oxygentank" or "oxygenitetank";

    private static Item? TankIn(Item gear) => gear.OwnInventory?.AllItems.FirstOrDefault(IsTank);

    /// <summary>A spare: on him, not inside the gear he wears, full enough.</summary>
    private static Item? Spare(Character c, Func<Item, bool> what, float minCondition)
    {
        if (c.Inventory is null) return null;
        var worn = Gear(c);
        return c.Inventory.AllItems.FirstOrDefault(i => what(i) && i.ConditionPercentage >= minCondition && i.ParentInventory == c.Inventory && i != worn
            && !(worn?.OwnInventory?.Contains(i) ?? false));
    }

    private static IEnumerable<Character> Helpers(Character who, float range) =>
        Life.Bots().Where(b => b != who && Life.Able(b) && !Busy(b) && b.Submarine == who.Submarine && b.AIController is HumanAIController
            && !Morale.Talking.Contains(b.ID) && (b.AIController as HumanAIController)?.ObjectiveManager.CurrentObjective is not AIObjectiveCombat
            && Vector2.Distance(b.WorldPosition, who.WorldPosition) < range * Nature.Helpfulness(b)
            && (Esteem.Of(b.Name, who.Name) > -60 || who.IsIncapacitated))
            .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, who.WorldPosition) / Nature.Helpfulness(b) / (Bonds.Friends(b, who) ? 2 : 1));

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        log = print;
        helping.RemoveWhere(id => Entity.FindEntityByID(id) is not Character { IsDead: false } h
            || h.AIController is not HumanAIController ai || !ai.ObjectiveManager.Objectives.Any(o => o is AidObjective or DragObjective));
        foreach (var c in Life.Crew().ToList())
        {
            if (c.IsDead || c.Submarine is null && c.CurrentHull is null && Vector2.Distance(c.WorldPosition, sub.WorldPosition) > 6000) continue;
            Air(c);
            Mask(c);
            Down(c, sub);
            Welder(c, sub);
        }
    }

    private static void Air(Character c)
    {
        if (Recently(c, "air", 40) || Gear(c) is not { } gear) return;
        var tank = TankIn(gear);
        if (tank is not null && tank.ConditionPercentage > 8) return;
        var inDanger = c.AnimController.HeadInWater || c.CurrentHull is null || c.CurrentHull.OxygenPercentage < 30;
        if (!inDanger) return;
        foreach (var h in Helpers(c, 2500))
        {
            if (Nature.Has(h, "coward") && c.CurrentHull is { WaterPercentage: > 60 } && random.NextDouble() < 0.5) continue;
            if (Spare(h, IsTank, 50) is not { } spare) continue;
            Send(h, c, "air", spare, done: () => Swap(h, c, spare), say: TalkLife.AidAir, thanks: TalkLife.AidAirThanks);
            return;
        }
    }

    private static void Mask(Character c)
    {
        if (Recently(c, "mask", 45) || Gear(c) is not null || !c.AnimController.HeadInWater || c.CurrentHull is { WaterPercentage: < 80 }) return;
        foreach (var h in Helpers(c, 2000))
        {
            var mask = Spare(h, i => i.HasTag("diving".ToIdentifier()) && i.AllowedSlots.Contains(InvSlotType.Head)
                && i.OwnInventory?.AllItems.Any(t => IsTank(t) && t.ConditionPercentage > 20) == true, 0);
            if (mask is null) continue;
            Send(h, c, "mask", mask, done: () =>
            {
                if (c.Inventory?.TryPutItem(mask, h, new List<InvSlotType> { InvSlotType.Head }) == true) return true;
                return c.Inventory?.TryPutItem(mask, h, CharacterInventory.AnySlot) == true;
            }, say: TalkLife.AidMask, thanks: TalkLife.AidAirThanks);
            return;
        }
    }

    private static void Down(Character c, Submarine sub)
    {
        if (!c.IsIncapacitated || Recently(c, "drag", 120) || c.Submarine != sub || c.CurrentHull is null) return;
        // The room of the trade he needs (reanimation, trauma), where the sub has one; else the medbay.
        var medbay = NtcsBotAi.MedicTeam.RoomForDown(c);
        if (medbay is null || c.CurrentHull == medbay) return;
        // Lying on a bed or a table, or already a medic's patient (even one who went for a drug): not for a passer-by to drag off —
        // Mckinley Carey was pulled off the reanimation table by three crewmates in turn (22:36–22:45, Legat-3).
        if (Beds.InBed(c) || Donors.Given.Contains(c) || NtcsBotAi.Runtime.Round?.Assignments.ContainsKey(c.ID) == true) return;
        // Already in any room of the medical department (the reanimation, the surgery, the trauma room): he is where the medics are.
        // Sherry Pearson and Johny Stalvey were dragged out of the reanimation towards the trauma room 14 times in 20 minutes (01:08–01:28),
        // the captain among the draggers — between two medics' sessions nobody "owned" them.
        if (NtcsBotAi.MedicTeam.IsMedicalRoom(c.CurrentHull)) return;
        // A medic already on his way or beside him: no need to drag.
        if (Life.Bots().Any(m => m.HasJob("medicaldoctor") && Life.Able(m) && (Vector2.Distance(m.WorldPosition, c.WorldPosition) < 400 || m.SelectedCharacter == c))) return;
        // Not while the room is a fight: let security do its work first.
        if (Character.CharacterList.Any(m => !m.IsDead && m.IsHostile() && Vector2.Distance(m.WorldPosition, c.WorldPosition) < 800)) return;
        foreach (var h in Helpers(c, 3000))
        {
            if (h.HasJob("medicaldoctor")) continue;   // the medic treats where he lies; the engine decides
            // Nor the man at the helm: at 20:49 the navigator left it to drag the wounded, and nobody steered 110 m from the mission's point.
            if (h.CurrentOrders?.Any(o => o.Identifier == "steer") == true) continue;
            if (h.AIController is not HumanAIController ai) continue;
            handled[(c.ID, "drag")] = Timing.TotalTime;
            helping.Add(h.ID);
            ai.ObjectiveManager.AddObjective(new DragObjective(h, ai.ObjectiveManager, c, medbay, ok =>
            {
                helping.Remove(h.ID);
                if (!ok) return;
                h.Speak(string.Format(Talk.Pick(random, TalkLife.AidDragged), Ranks.Surname(c)), identifier: $"ntcslogistics.aiddrag.{h.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                Esteem.Deed(h, 3, "rescue", $"дотащил {c.Name} до медотсека", h.WorldPosition, cap: 9, about: c.Name);
            }));
            h.Speak(string.Format(Mat.Pick(random, TalkLife.AidDrag, TalkLife.AidDragMat, 0.35), Ranks.Surname(c)), identifier: $"ntcslogistics.aiddragstart.{h.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"помощь: {h.Name} тащит {c.Name} в медотсек", Color.LightGreen);
            return;
        }
    }

    private static Item? WeldingTool(Character c) =>
        c.HeldItems.FirstOrDefault(i => i.Prefab.Identifier.Value.Contains("weldingtool", StringComparison.OrdinalIgnoreCase));

    private static bool IsFuel(Item i) => i.HasTag("weldingfuel".ToIdentifier()) || i.Prefab.Identifier.Value is "weldingfueltank" or "incendiumfueltank";

    private static void Welder(Character c, Submarine sub)
    {
        if (Recently(c, "fuel", 90) || WeldingTool(c) is not { } tool) return;
        var fuel = tool.OwnInventory?.AllItems.FirstOrDefault(IsFuel);
        if (fuel is not null && fuel.ConditionPercentage > 3) return;
        foreach (var h in Helpers(c, 2500))
        {
            var spare = Spare(h, IsFuel, 30)
                ?? Item.ItemList.Where(i => IsFuel(i) && i.ConditionPercentage > 50 && i.Submarine == sub && !i.Removed
                        && i.ParentInventory is ItemInventory { Owner: Item cabinet } && cabinet.GetComponent<ItemContainer>() is not null
                        && !cabinet.HasTag("weldingtool".ToIdentifier()) && i.GetRootInventoryOwner() is not Character)
                    .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, h.WorldPosition)).FirstOrDefault();
            if (spare is null) continue;
            Send(h, c, "fuel", spare, done: () =>
            {
                var empty = tool.OwnInventory?.AllItems.FirstOrDefault(IsFuel);
                if (empty is not null && h.Inventory?.TryPutItem(empty, h, CharacterInventory.AnySlot) != true) empty.Drop(h);
                if (tool.OwnInventory?.TryPutItem(spare, h) == true) return true;
                return c.Inventory?.TryPutItem(spare, h, CharacterInventory.AnySlot) == true;
            }, say: TalkLife.AidFuel, thanks: TalkLife.AidFuelThanks);
            return;
        }
    }

    /// <summary>The empty tank out of the gear (into the helper's pockets), the spare in.</summary>
    private static bool Swap(Character h, Character c, Item spare)
    {
        if (Gear(c) is not { } gear || gear.OwnInventory is not { } inv) return c.Inventory?.TryPutItem(spare, h, CharacterInventory.AnySlot) == true;
        var empty = TankIn(gear);
        if (empty is not null && h.Inventory?.TryPutItem(empty, h, CharacterInventory.AnySlot) != true) empty.Drop(h);
        return inv.TryPutItem(spare, h) || c.Inventory?.TryPutItem(spare, h, CharacterInventory.AnySlot) == true;
    }

    private static void Send(Character h, Character c, string kind, Item item, Func<bool> done, IReadOnlyList<string> say, IReadOnlyList<string> thanks)
    {
        if (h.AIController is not HumanAIController ai) return;
        handled[(c.ID, kind)] = Timing.TotalTime;
        helping.Add(h.ID);
        h.Speak(string.Format(Talk.Pick(random, say), Ranks.Surname(c)), identifier: $"ntcslogistics.aid.{kind}.{h.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
        ai.ObjectiveManager.AddObjective(new AidObjective(h, ai.ObjectiveManager, c, item, done, ok =>
        {
            helping.Remove(h.ID);
            if (!ok) return;
            log($"помощь: {h.Name} → {c.Name} ({kind}: {item.Name})", Color.LightGreen);
            if (c.IsBot && Life.Able(c)) c.Speak(string.Format(Talk.Pick(random, thanks), Ranks.Surname(h)), delay: 2, identifier: $"ntcslogistics.aidthanks.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            Esteem.Adjust(c.Name, h.Name, kind == "fuel" ? 2 : 6);
            Esteem.Deed(h, kind == "fuel" ? 0.5f : 2, kind == "fuel" ? "repair" : "save", $"выручил {c.Name}", h.WorldPosition, cap: 6, about: c.Name);
        }, kind == "fuel" ? 40 : AIObjectiveManager.LowestOrderPriority + 5));
        log($"помощь: {h.Name} идёт к {c.Name} — {kind}", null);
    }
}

/// <summary>Takes an item (from his pocket, or from a locker on the way) to a crewmate and hands it over.</summary>
internal sealed class AidObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics aid".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Character target;
    private readonly Item item;
    private readonly Func<bool> give;
    private readonly Action<bool> finished;
    private readonly float priority;
    private AIObjectiveGoTo? walk;
    private float elapsed;
    private bool reported;

    internal AidObjective(Character character, AIObjectiveManager manager, Character target, Item item, Func<bool> give, Action<bool> finished, float priority)
        : base(character, manager, priorityModifier: 1)
    {
        this.priority = priority;
        this.target = target;
        this.item = item;
        this.give = give;
        this.finished = finished;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : priority;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target.IsDead || target.Removed || item.Removed || elapsed > 90) End(false);
        return IsCompleted;
    }

    private void End(bool ok)
    {
        if (reported) return;
        reported = true;
        if (ok) IsCompleted = true; else Abandon = true;
        finished(ok);
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        // First the item: in a locker — fetch it.
        if (item.GetRootInventoryOwner() != character)
        {
            if (Vector2.Distance(character.WorldPosition, item.WorldPosition) < 120 && character.CanInteractWith(item.GetRootInventoryOwner() as Item ?? item))
            {
                if (character.Inventory?.TryPutItem(item, character, CharacterInventory.AnySlot) != true) { End(false); return; }
                RemoveSubObjective(ref walk);
                return;
            }
            if (subObjectives.Any()) return;
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(item.GetRootInventoryOwner() as Item ?? item, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => End(false));
            return;
        }
        if (Vector2.Distance(character.WorldPosition, target.WorldPosition) < 130)
        {
            RemoveSubObjective(ref walk);
            End(give());
            return;
        }
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 90 },
            onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => End(false));
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}

/// <summary>
/// Drags an unconscious crewmate to the medbay. Gives up — he is left for the medic, who treats where he lies — when the way
/// leads through water (an unconscious man without a suit drowns on the way: Eastman, Lyons and Duplantier died in the ballast
/// under the bomb bay, 22:48–22:52) or when the body has not come closer for 10 s (a body caught at a hatch on a ladder jammed
/// the shaft for five men, 22:45).
/// </summary>
internal sealed class DragObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics drag".ToIdentifier();
    private readonly Character target;
    private readonly Hull medbay;
    private readonly Action<bool> finished;
    private AIObjectiveGoTo? approach, carry;
    private float elapsed;
    private bool reported;
    private float progressTimer, bestDistance = float.MaxValue;

    internal DragObjective(Character character, AIObjectiveManager manager, Character target, Hull medbay, Action<bool> finished)
        : base(character, manager, priorityModifier: 1)
    {
        this.target = target;
        this.medbay = medbay;
        this.finished = finished;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : AIObjectiveManager.LowestOrderPriority + 3;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        // Came to, or died, or a medic took over, or too long.
        if (target.IsDead || target.Removed || !target.IsIncapacitated || elapsed > 120
            || target.SelectedBy is { } other && other != character
            || NtcsBotAi.Runtime.Round?.Assignments.ContainsKey(target.ID) == true && character.SelectedCharacter != target) End(target.CurrentHull == medbay);
        return IsCompleted;
    }

    private void End(bool ok, string? why = null)
    {
        if (reported) return;
        reported = true;
        if (character.SelectedCharacter == target) character.DeselectCharacter();
        if (ok) IsCompleted = true; else Abandon = true;
        if (why is not null) Aid.Log($"помощь: {character.Name} оставил {target.Name} — {why}; ждём медика");
        finished(ok);
    }

    /// <summary>Unprotected and the path ahead goes through a wet room (ballast, bilge, airlock) or a room half full of water.</summary>
    private bool PathThroughWater()
    {
        if (target.IsProtectedFromPressure && target.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear) is not null) return false;
        if ((character.AIController as HumanAIController)?.PathSteering?.CurrentPath is not { } path || path.Unreachable) return false;
        return path.Nodes.Skip(path.CurrentIndex).Any(n => n.CurrentHull is { } h && h != medbay && (h.IsWetRoom || h.WaterPercentage > 45));
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (target.CurrentHull == medbay) { End(true); return; }
        if (character.SelectedCharacter != target)
        {
            if (Vector2.Distance(character.WorldPosition, target.WorldPosition) < 120 && character.CanInteractWith(target))
            {
                RemoveSubObjective(ref approach);
                character.SelectCharacter(target);
                return;
            }
            if (subObjectives.Any()) return;
            TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => End(false));
            return;
        }
        if (PathThroughWater()) { End(false, "путь к медотсеку через воду, без скафандра он захлебнётся"); return; }
        // Progress: the body must come closer to the medbay; 10 s without 1.5 m of it and he leaves it (on a ladder — 6 s).
        var distance = Vector2.Distance(target.WorldPosition, medbay.WorldPosition);
        if (distance < bestDistance - 150) { bestDistance = distance; progressTimer = 0; }
        else if ((progressTimer += deltaTime) > (character.IsClimbing ? 6 : 10)) { End(false, character.IsClimbing ? "застрял с ним на трапе" : "не продвигается"); return; }
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref carry, constructor: () => new AIObjectiveGoTo(medbay, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref carry), onAbandon: () => End(false));
    }

    public override void Reset()
    {
        base.Reset();
        approach = carry = null;
    }
}
