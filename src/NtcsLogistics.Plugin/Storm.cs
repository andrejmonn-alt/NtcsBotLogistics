using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Storming the outpost. A player hands the captain bot a single revolver round while the sub is docked at an outpost: the
/// captain announces the storm, every bot of our crew takes a weapon from the sub and attacks the outpost's people (the outpost's
/// own NPCs — never our crew or other players) until none is left standing, the sub leaves, or <c>ntcslog storm stop</c>.
/// The captain does not take the sub away while the storm goes on.
/// </summary>
internal static class Storm
{
    internal static readonly Identifier Signal = "revolverround".ToIdentifier();
    private const float Interval = 2;

    internal static bool Active { get; private set; }
    private static Submarine? outpost;
    private static float timer;
    private static float elapsed;
    private static Action<string, Color?> log = (_, _) => { };

    internal static void Reset()
    {
        Active = false;
        outpost = null;
        timer = 0;
        elapsed = 0;
    }

    /// <summary>The outpost the main sub is docked to, if any.</summary>
    private static Submarine? DockedOutpost() =>
        Submarine.MainSub?.DockedTo.FirstOrDefault(s => s.Info is { IsOutpost: true });

    /// <summary>A person of the outpost: its own NPC, alive, still on it (players and our crew are never targets).</summary>
    internal static bool IsTarget(Character c) =>
        Active && outpost is not null && !c.IsDead && !c.Removed && c.IsHuman && !c.IsOurCrew() && !c.IsPlayer
        && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine == outpost;

    internal static Character? NearestTarget(Character from) => Character.CharacterList
        .Where(IsTarget)
        .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, from.WorldPosition))
        .FirstOrDefault();

    private static IEnumerable<Character> Fighters() => Character.CharacterList
        .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.Removed && !c.IsIncapacitated && c.IsOurCrew());

    /// <summary>A player put an item into the captain bot's inventory.</summary>
    internal static void OnHandover(Character giver, Character captain, Item item)
    {
        if (item.Prefab.Identifier != Signal) return;
        if (Active)
        {
            captain.Report("Штурм уже идёт.", identifier: "ntcslogistics.storm".ToIdentifier(), minDurationBetweenSimilar: 10);
            return;
        }
        if (DockedOutpost() is not { } target)
        {
            captain.Report("Штурмовать нечего: мы не пристыкованы к аванпосту.", identifier: "ntcslogistics.storm".ToIdentifier(), minDurationBetweenSimilar: 10);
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
        var count = Character.CharacterList.Count(IsTarget);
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

        foreach (var bot in fighters)
        {
            if (bot.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (manager.Objectives.Any(o => o is StormObjective { Abandon: false, IsCompleted: false })) continue;
            manager.Objectives.RemoveAll(o => o is StormObjective);
            manager.AddObjective(new StormObjective(bot, manager));
        }
    }

    internal static IEnumerable<string> Describe()
    {
        if (!Active) { yield return "штурма нет (дай капитану-боту револьверный патрон у аванпоста или: ntcslog storm start)"; yield break; }
        yield return $"штурм идёт {elapsed / 60:0.#} мин, целей осталось: {Character.CharacterList.Count(IsTarget)}";
        foreach (var bot in Fighters())
            yield return $"  {bot.Name}: {(bot.AIController is HumanAIController ai ? ai.ObjectiveManager.CurrentObjective?.DebugTag ?? "—" : "—")}";
    }
}

/// <summary>One bot in the storm: a weapon from the sub first (once), then the nearest person of the outpost, one after another.</summary>
internal sealed class StormObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics storm".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    /// <summary>Above orders, chores and treatment; below the game's own emergencies (fire, flooding, its own combat).</summary>
    private const float StormPriority = 85;

    private AIObjectiveGetItem? getGun;
    private AIObjectiveCombat? combat;
    private Character? target;
    private bool armed;

    internal StormObjective(Character character, AIObjectiveManager manager) : base(character, manager, priorityModifier: 1) { }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted || !Storm.Active ? 0 : StormPriority;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && (IsCompleted || !Storm.Active);

    protected override void Act(float deltaTime)
    {
        if (!Storm.Active) { IsCompleted = true; return; }
        if (!armed)
        {
            if (character.Inventory.FindItem(i => i.HasTag("weapon".ToIdentifier()) || i.HasTag("gun".ToIdentifier()), recursive: true) is not null)
            {
                armed = true;
                return;
            }
            TryAddSubObjective(ref getGun,
                constructor: () => new AIObjectiveGetItem(character, new[] { "gun".ToIdentifier(), "weapon".ToIdentifier() }, objectiveManager, equip: true),
                onCompleted: () => { RemoveSubObjective(ref getGun); armed = true; },
                // No gun left on board: goes in with whatever he has (the game's combat uses fists and tools too).
                onAbandon: () => { RemoveSubObjective(ref getGun); armed = true; });
            return;
        }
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
        getGun = null;
        combat = null;
        target = null;
    }
}
