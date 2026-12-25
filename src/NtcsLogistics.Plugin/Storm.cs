using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Storming the outpost. A player hands the captain bot a single revolver round while the sub is docked at an outpost: the
/// captain announces the storm, every bot of our crew is armed from the sub's own stores and attacks the outpost's people (the
/// outpost's own NPCs — never our crew or other players) until none is left standing, the sub leaves, or <c>ntcslog storm stop</c>.
/// The captain does not take the sub away while the storm goes on.
/// The outpost's people are switched to the hostile team at the start: as "friendlies" the game's bots aimed at them and never
/// fired. Weapons are handed out by the plugin (guns and their rounds from the sub's racks and lockers): left to find them, the bots
/// searched the outpost they stood on and came back empty-handed.
/// </summary>
internal static class Storm
{
    internal static readonly Identifier Signal = "revolverround".ToIdentifier();
    private const float Interval = 2;

    internal static bool Active { get; private set; }
    private static Submarine? outpost;
    private static readonly HashSet<Character> targets = new();
    private static readonly HashSet<Character> issued = new();
    private static float timer;
    private static float elapsed;
    private static Action<string, Color?> log = (_, _) => { };

    internal static void Reset()
    {
        Active = false;
        outpost = null;
        targets.Clear();
        issued.Clear();
        timer = 0;
        elapsed = 0;
    }

    /// <summary>The outpost the main sub is docked to, if any.</summary>
    private static Submarine? DockedOutpost() =>
        Submarine.MainSub?.DockedTo.FirstOrDefault(s => s.Info is { IsOutpost: true });

    /// <summary>A person of the outpost: its own NPC, alive, still on it (players and our crew are never targets).</summary>
    internal static bool IsTarget(Character c) => Active && targets.Contains(c) && !c.IsDead && !c.Removed;

    private static bool OutpostPerson(Character c, Submarine target) =>
        !c.IsDead && !c.Removed && c.IsHuman && !c.IsOurCrew() && !c.IsPlayer && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine == target;

    internal static Character? NearestTarget(Character from) => Character.CharacterList
        .Where(IsTarget)
        .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, from.WorldPosition))
        .FirstOrDefault();

    // Medics stay aboard and treat: round 5 sent all of them into the storm (02:01:28) — "busy with StormObjective" — and three of
    // the wounded died on the table a minute after it ended, the chief medic one of them. A fighter badly hurt drops out too, so
    // the medics can reach him (the veto "patient in combat" held them off for minutes).
    private static IEnumerable<Character> Fighters() => Character.CharacterList
        .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.Removed && !c.IsIncapacitated && c.IsOurCrew()
            && !NtcsBotAi.DutyReader.IsMedic(c) && !Hurt(c));

    internal static bool Hurt(Character c) => c.HealthPercentage < 60 || c.Bleeding > 15;

    /// <summary>A player put an item into the captain bot's inventory.</summary>
    internal static void OnHandover(Character giver, Character captain, Item item)
    {
        if (item.Prefab.Identifier != Signal) return;
        if (Active)
        {
            captain.Report("Штурм уже идёт.", identifier: "ntcslogistics.storm".ToIdentifier(), minDurationBetweenSimilar: 10);
            return;
        }
        // Away from an outpost, at one held by enemies, or with a sweep on: security's job (Sweep).
        if (Sweep.Active || DockedOutpost() is not { } target || Sweep.Held(target))
        {
            Sweep.OnHandover(giver, captain);
            return;
        }
        Start(target, $"{giver.Name} передал капитану патрон");
    }

    /// <summary>For the console: starts the storm of the outpost the sub is docked to.</summary>
    internal static string StartFromConsole()
    {
        if (Active) return "штурм уже идёт";
        if (DockedOutpost() is not { } target) return "мы не пристыкованы к аванпосту";
        Start(target, "команда из консоли");
        return "штурм начат";
    }

    private static void Start(Submarine target, string why)
    {
        Active = true;
        outpost = target;
        elapsed = 0;
        timer = 0;
        targets.Clear();
        issued.Clear();
        foreach (var c in Character.CharacterList.Where(c => OutpostPerson(c, target)).ToList())
        {
            targets.Add(c);
            c.SetOriginalTeamAndChangeTeam(CharacterTeamType.Team2, processImmediately: true);
        }
        var count = targets.Count;
        var captain = Captain.Bot();
        var name = target.Info?.DisplayName.Value is { Length: > 0 } n ? n : "аванпост";
        (captain ?? Fighters().FirstOrDefault())?.Report($"Всем постам! Штурм: {name}. Разобрать оружие, на аванпост, живых не оставлять. Целей: {count}.",
            identifier: "ntcslogistics.stormstart".ToIdentifier(), minDurationBetweenSimilar: 5);
        log($"штурм аванпоста {name} начат ({why}), целей: {count}, бойцов: {Fighters().Count()}", Color.OrangeRed);
    }

    internal static string Stop(string why)
    {
        if (!Active) return "штурма нет";
        Active = false;
        foreach (var bot in Fighters())
            if (bot.AIController is HumanAIController ai) ai.ObjectiveManager.Objectives.RemoveAll(o => o is StormObjective);
        (Captain.Bot() ?? Fighters().FirstOrDefault())?.Report($"Отбой штурма: {why}. Всем на борт.", identifier: "ntcslogistics.stormend".ToIdentifier(), minDurationBetweenSimilar: 5);
        log($"штурм окончен — {why} ({elapsed / 60:0.#} мин)", Color.OrangeRed);
        outpost = null;
        return $"штурм окончен — {why}";
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        log = print;
        if (!Active) return;
        elapsed += deltaTime;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;

        if (outpost is null || outpost.Removed || DockedOutpost() != outpost) { Stop("лодка отошла от аванпоста"); return; }
        if (!Character.CharacterList.Any(IsTarget)) { Stop("аванпост зачищен"); return; }
        var fighters = Fighters().ToList();
        if (fighters.Count == 0) { Stop("бойцов не осталось"); return; }

        // Medics and the badly hurt off the storm (they may have been in it before).
        foreach (var bot in Character.CharacterList.Where(c => c.IsBot && c.IsOurCrew() && !fighters.Contains(c)))
            if (bot.AIController is HumanAIController quit && quit.ObjectiveManager.Objectives.RemoveAll(o => o is StormObjective) > 0)
                log($"штурм: {bot.Name} выходит из боя — {(Hurt(bot) ? "ранен, к медикам" : "медик, остаётся лечить")}", null);
        foreach (var bot in fighters)
        {
            if (issued.Add(bot)) Arm(bot);
            if (bot.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (manager.Objectives.Any(o => o is StormObjective { Abandon: false, IsCompleted: false })) continue;
            manager.Objectives.RemoveAll(o => o is StormObjective);
            manager.AddObjective(new StormObjective(bot, manager));
        }
    }

    /// <summary>
    /// A gun from the sub's stores into the bot's hands (one not carried by anyone; ranged first, the best by price), with rounds
    /// for it from the stores (two loads). Nothing on board: he fights with what he has.
    /// </summary>
    internal static void Arm(Character bot)
    {
        if (Submarine.MainSub is not { } sub || bot.Inventory is not { } inv) return;
        bool Stored(Item i) => !i.Removed && i.GetRootInventoryOwner() is not Character && (i.Submarine ?? i.GetRootInventoryOwner()?.Submarine) is { } s
            && (s == sub || sub.DockedTo.Contains(s) && s.Info.Type == SubmarineType.Player);
        bool Medical(Item i) => i.Prefab.Category.HasFlag(MapEntityCategory.Medical) || i.HasTag("medical".ToIdentifier());
        var has = inv.FindItem(i => i.GetComponent<Barotrauma.Items.Components.RangedWeapon>() is not null && !Medical(i) && !Blasts.Forbidden(i), recursive: true);
        var gun = has ?? Item.ItemList.Where(i => Stored(i) && !Medical(i) && !Blasts.Forbidden(i) && i.HasTag("weapon".ToIdentifier())
                && i.GetComponent<Barotrauma.Items.Components.Holdable>() is not null && i.GetComponent<Barotrauma.Items.Components.Turret>() is null)
            .OrderBy(i => i.GetComponent<Barotrauma.Items.Components.RangedWeapon>() is not null ? 0 : 1)
            .ThenByDescending(i => i.Prefab.DefaultPrice?.Price ?? 0).FirstOrDefault();
        if (gun is null) { log($"штурм: {bot.Name} — оружия на лодке не осталось, идёт с тем, что есть", null); return; }
        if (has is null && !inv.TryPutItem(gun, bot, new List<InvSlotType> { InvSlotType.RightHand, InvSlotType.LeftHand, InvSlotType.Any }))
        {
            log($"штурм: {bot.Name} — не смог взять «{gun.Name}»", null);
            return;
        }
        var rounds = 0;
        if (gun.GetComponent<Barotrauma.Items.Components.ItemContainer>() is { } magazine)
        {
            var want = Math.Max(1, magazine.Capacity * magazine.MaxStackSize) * 2;
            foreach (var ammo in Item.ItemList.Where(i => Stored(i) && magazine.CanBeContained(i) && !Blasts.BlastAmmo(i.Prefab)
                         && i.GetComponent<Barotrauma.Items.Components.LightComponent>() is null).Take(want).ToList())
                if (inv.TryPutItem(ammo, bot, CharacterInventory.AnySlot)) rounds++;
        }
        log($"штурм: {bot.Name} получил «{gun.Name}»{(rounds > 0 ? $" и патронов: {rounds}" : "")}", null);
    }

    internal static IEnumerable<string> Describe()
    {
        if (!Active) { yield return "штурма нет (дай капитану-боту револьверный патрон у аванпоста или: ntcslog storm start)"; yield break; }
        yield return $"штурм идёт {elapsed / 60:0.#} мин, целей осталось: {Character.CharacterList.Count(IsTarget)}";
        foreach (var bot in Fighters())
            yield return $"  {bot.Name}: {(bot.AIController is HumanAIController ai ? ai.ObjectiveManager.CurrentObjective?.DebugTag ?? "—" : "—")}";
    }
}

/// <summary>One bot in the storm (armed by <see cref="Storm"/>): the nearest person of the outpost, one after another.</summary>
internal sealed class StormObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics storm".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    /// <summary>Above orders, chores and treatment; below the game's own emergencies (fire, flooding, its own combat).</summary>
    private const float StormPriority = 85;

    private AIObjectiveCombat? combat;
    private Character? target;

    internal StormObjective(Character character, AIObjectiveManager manager) : base(character, manager, priorityModifier: 1) { }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted || !Storm.Active || Storm.Hurt(character) ? 0 : StormPriority;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && (IsCompleted || !Storm.Active);

    protected override void Act(float deltaTime)
    {
        if (!Storm.Active) { IsCompleted = true; return; }
        if (target is null || !Storm.IsTarget(target))
        {
            if (combat is not null) RemoveSubObjective(ref combat);
            target = Storm.NearestTarget(character);
            if (target is null) { IsCompleted = true; return; }
        }
        var enemy = target;
        TryAddSubObjective(ref combat,
            constructor: () => new AIObjectiveCombat(character, enemy, AIObjectiveCombat.CombatMode.Offensive, objectiveManager),
            onCompleted: () => { RemoveSubObjective(ref combat); target = null; },
            onAbandon: () => { RemoveSubObjective(ref combat); target = null; });
    }

    public override void Reset()
    {
        base.Reset();
        combat = null;
        target = null;
    }
}
