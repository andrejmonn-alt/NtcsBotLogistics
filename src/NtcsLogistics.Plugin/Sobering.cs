using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Drunk on duty where the captain can see it: anyone of our crew, player or bot, visibly drunk (drunk 40+, the strength at which the
/// game describes a person as drunk) in the captain's room or in his sight is arrested by a security bot — stun gun or baton, then
/// handcuffs (the game's own arrest) — and put to sleep with propofol that appears in the officer's pocket. The handcuffs come off
/// when he is fully sober. Security officers carry a stun gun with darts and handcuffs from the start of every round.
/// </summary>
internal static class Sobering
{
    internal const float DrunkFrom = 40;
    private const float SoberAt = 0.5f;
    private const float SightRange = 1500;

    private static float timer;
    private static readonly Dictionary<ushort, double> held = new();

    /// <summary>Held by security now (drunk or arrested for an attack).</summary>
    internal static bool IsHeld(Character c) => held.ContainsKey(c.ID);
    private static readonly HashSet<ushort> equipped = new();

    /// <summary>Attackers of our own people or of the outpost's, waiting for an officer (attacker → victim's name).</summary>
    private static readonly Dictionary<ushort, string> assaults = new();
    private static readonly HashSet<ushort> watched = new();

    /// <summary>Arrested for an attack: held at least this long, then freed once sober.</summary>
    private const double MinHoldSeconds = 120;

    internal static void Reset()
    {
        held.Clear();
        equipped.Clear();
        assaults.Clear();
        watched.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is null) return;
        EquipSecurity();
        Watch();
        Release(print);
        Punish(print);
        var captains = Character.CharacterList.Where(c => !c.IsDead && !c.IsIncapacitated && c.IsHuman && c.IsOurCrew() && c.HasJob("captain")).ToList();
        if (captains.Count == 0) return;
        foreach (var drunk in Character.CharacterList.Where(c => !c.IsDead && c.IsHuman && c.IsOurCrew() && Drunk(c) >= DrunkFrom && !held.ContainsKey(c.ID)).ToList())
        {
            if (drunk.IsHandcuffed) continue;
            if (captains.FirstOrDefault(c => c != drunk && Sees(c, drunk)) is not { } captain) continue;
            if (Security.Bots().Any(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.OfType<DrunkArrestObjective>().Any(o => o.Target == drunk)))
                continue;
            var officer = Security.Bots().Where(b => b != drunk && !b.IsIncapacitated && b.HasBothHands)
                .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, drunk.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) continue;
            ai.ObjectiveManager.AddObjective(new DrunkArrestObjective(officer, ai.ObjectiveManager, drunk, print, "пьян на службе", sedate: true));
            if (captain.IsBot)
                captain.Report($"{drunk.Name} пьян на службе. Гвардии — задержать и усыпить до вытрезвления.", channel: Channel.Command,
                    identifier: $"ntcslogistics.drunk.{drunk.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"вытрезвление: {drunk.Name} пьян ({Drunk(drunk):0}) на глазах у капитана {captain.Name} — задерживает {officer.Name}", Color.Orange);
        }
    }

    // NTCS Bot Logistics: an attack on an outpost's people by one of our crew (player or bot) — the nearest security bot arrests the
    // attacker at once (stun, handcuffs; no propofol). Not an officer's own stun shots at whom he is arresting, not a blow back at
    // someone who struck first, not at enemies. Attacks on our own crew go through Security's warnings and the ID card (Strike).
    private static void Watch()
    {
        foreach (var c in Character.CharacterList)
        {
            if (c.IsDead || !c.IsHuman || c.TeamID != CharacterTeamType.FriendlyNPC || !watched.Add(c.ID)) continue;
            var victim = c;
            c.OnAttacked += (attacker, result) =>
            {
                if (!Logistics.RunsAi || attacker is null || attacker == victim || attacker.IsDead || !attacker.IsHuman || !attacker.IsOurCrew()) return;
                if (!Ustav.Hurt(attacker, result) || victim.IsHostile() || victim.IsHandcuffed || held.ContainsKey(attacker.ID)) return;
                if (assaults.ContainsKey(victim.ID)) return;                         // he struck first
                if (attacker.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Any(o =>
                        o is AIObjectiveCombat { Mode: AIObjectiveCombat.CombatMode.Arrest } a && a.Enemy == victim || o is DrunkArrestObjective d && d.Target == victim))
                    return;                                                          // an officer arresting him
                assaults.TryAdd(attacker.ID, victim.Name);
            };
        }
    }

    private static void Punish(Action<string, Color?> print)
    {
        foreach (var (id, victimName) in assaults.ToList())
        {
            if (Entity.FindEntityByID(id) is not Character attacker || attacker.Removed || attacker.IsDead || attacker.IsHandcuffed) { assaults.Remove(id); continue; }
            if (Security.Bots().Any(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.OfType<DrunkArrestObjective>().Any(o => o.Target == attacker)))
            { assaults.Remove(id); continue; }
            var officer = Security.Bots().Where(b => b != attacker && !b.IsIncapacitated && b.HasBothHands)
                .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, attacker.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) continue;
            assaults.Remove(id);
            ai.ObjectiveManager.AddObjective(new DrunkArrestObjective(officer, ai.ObjectiveManager, attacker, print, $"напал на {victimName}", sedate: false));
            print($"СБ: {attacker.Name} напал на {victimName} — задерживает {officer.Name}", Color.Orange);
        }
    }

    /// <summary>The same room, or in sight close by.</summary>
    private static bool Sees(Character captain, Character drunk) =>
        captain.CurrentHull is { } h && h == drunk.CurrentHull
        || Vector2.Distance(captain.WorldPosition, drunk.WorldPosition) < SightRange && captain.CanSeeTarget(drunk);

    internal static void Hold(Character target, bool forAssault) =>
        held[target.ID] = Timing.TotalTime + (forAssault ? MinHoldSeconds : 0);

    /// <summary>
    /// Anyone of ours in handcuffs — arrested by us or by the game's own security — is freed once he is sober and awake (and, after an
    /// attack, not before two minutes).
    /// </summary>
    private static void Release(Action<string, Color?> print)
    {
        foreach (var c in Character.CharacterList.Where(c => !c.IsDead && c.IsHuman && c.IsOurCrew() && c.IsHandcuffed && !held.ContainsKey(c.ID)))
            held[c.ID] = Timing.TotalTime + MinHoldSeconds;
        foreach (var (id, until) in held.ToList())
        {
            if (Entity.FindEntityByID(id) is not Character c || c.Removed || c.IsDead) { held.Remove(id); continue; }
            if (!c.IsHandcuffed && Timing.TotalTime > until) { held.Remove(id); continue; }
            if (Drunk(c) > SoberAt || c.IsUnconscious || Timing.TotalTime < until) continue;
            held.Remove(id);
            foreach (var cuffs in c.Inventory?.FindAllItems(i => i.HasTag(Tags.HandLockerItem), recursive: false).ToList() ?? [])
                Entity.Spawner?.AddEntityToRemoveQueue(cuffs);
            Security.Bots().FirstOrDefault()?.Report($"{c.Name} трезв — наручники сняты, к службе.", identifier: $"ntcslogistics.sober.free.{c.ID}".ToIdentifier(),
                minDurationBetweenSimilar: 60);
            print($"вытрезвление: {c.Name} трезв, освобождён", Color.LightGreen);
        }
    }

    /// <summary>Once per round each security bot gets a stun gun with darts and a pair of handcuffs, if he has none.</summary>
    private static void EquipSecurity()
    {
        foreach (var officer in Security.Bots())
        {
            if (!equipped.Add(officer.ID) || officer.Inventory is not { } inv) continue;
            if (inv.FindItem(i => i.HasTag(Tags.StunnerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("stungun".ToIdentifier(), out var gun))
                Entity.Spawner?.AddItemToSpawnQueue(gun, inv, onSpawned: g =>
                {
                    if (!ItemPrefab.Prefabs.TryGet("stungundart".ToIdentifier(), out var dart)) return;
                    if (g.OwnInventory is { } mag) Entity.Spawner?.AddItemToSpawnQueue(dart, mag);
                    for (var i = 0; i < 3; i++) Entity.Spawner?.AddItemToSpawnQueue(dart, inv);
                });
            if (inv.FindItem(i => i.HasTag(Tags.HandLockerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var cuffs))
                Entity.Spawner?.AddItemToSpawnQueue(cuffs, inv);
        }
    }

    internal static float Drunk(Character c) => c.CharacterHealth?.GetAfflictionStrengthByIdentifier("drunk".ToIdentifier()) ?? 0;
}

/// <summary>Arrest (the game's own: stun weapon, then handcuffs), then propofol that appears in the officer's pocket.</summary>
internal sealed class DrunkArrestObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics drunk arrest".ToIdentifier();
    internal Character Target { get; }
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? approach;
    private Item? propofol;
    private bool spawning, warned;
    private float elapsed;

    private readonly string reason;
    private readonly bool sedate;

    internal DrunkArrestObjective(Character character, AIObjectiveManager manager, Character target, Action<string, Color?> log, string reason, bool sedate)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.log = log;
        this.reason = reason;
        this.sedate = sedate;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 75;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsDead) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 300) { Abandon = true; log($"вытрезвление: {character.Name} не смог задержать {Target.Name} за 5 минут", Color.Orange); return; }
        if (subObjectives.Any()) return;

        if (!Target.IsHandcuffed)
        {
            if (!warned)
            {
                warned = true;
                character.Report($"{Target.Name}: {reason}. Задерживаю.", identifier: $"ntcslogistics.drunk.arrest.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
            if (!objectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Enemy == Target && !c.Abandon && !c.IsCompleted))
                objectiveManager.AddObjective(new AIObjectiveCombat(character, Target, AIObjectiveCombat.CombatMode.Arrest, objectiveManager));
            return;
        }

        if (!sedate) { Done("задержан, в наручниках до разбора"); return; }
        if (propofol is null || propofol.Removed)
        {
            if (spawning) return;
            if (!ItemPrefab.Prefabs.TryGet("propofol".ToIdentifier(), out var prefab)) { Done("пропофола в игре нет — оставлен в наручниках"); return; }
            spawning = true;
            Entity.Spawner?.AddItemToSpawnQueue(prefab, character.Inventory, onSpawned: i => { propofol = i; spawning = false; });
            return;
        }
        if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 120 || !character.CanInteractWith(Target))
        {
            TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => { RemoveSubObjective(ref approach); Abandon = true; });
            return;
        }
        character.SelectCharacter(Target);
        propofol.ApplyTreatment(character, Target, Target.AnimController.GetLimb(LimbType.Torso));
        character.DeselectCharacter();
        Done("в наручниках, усыплён до вытрезвления");
    }

    private void Done(string what)
    {
        Sobering.Hold(Target, forAssault: !sedate);
        character.Report($"{Target.Name} {what}.", identifier: $"ntcslogistics.drunk.done.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        log($"вытрезвление: {Target.Name} {what} ({character.Name})", Color.LightGreen);
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        approach = null;
    }
}
