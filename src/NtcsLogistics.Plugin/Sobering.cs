using Barotrauma;
using Barotrauma.Items.Components;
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
    internal static bool IsHeld(Character c) => held.ContainsKey(c.ID) || Brig.IsHeld(c);
    private static readonly HashSet<ushort> equipped = new();

    /// <summary>Attackers of our own people or of the outpost's, waiting for an officer (attacker → victim's name).</summary>
    private static readonly Dictionary<ushort, string> assaults = new();
    /// <summary>Our crew watched for attacks, with the handler put on each (kept so it can be taken off: round start and unload).</summary>
    private static readonly Dictionary<Character, Character.OnAttackedHandler> watched = new();

    /// <summary>Arrested for an attack: held at least this long, then freed once sober.</summary>
    private const double MinHoldSeconds = 120;

    internal static void Reset()
    {
        held.Clear();
        equipped.Clear();
        assaults.Clear();
        Unwatch();
    }

    /// <summary>
    /// Takes the attack handlers off the characters (also removed ones: a handler left on a character the game still holds keeps the
    /// mod's code in memory and the plugin cannot unload).
    /// </summary>
    internal static void Unwatch()
    {
        foreach (var (c, handler) in watched)
        {
            try { c.OnAttacked -= handler; }
            catch { /* closing */ }
        }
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
                .OrderBy(SecurityTeam.GuardRank).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, drunk.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) continue;
            ai.ObjectiveManager.AddObjective(new DrunkArrestObjective(officer, ai.ObjectiveManager, drunk, print, "пьян на службе", sedate: true, counts: false));
            Esteem.Deed(drunk, -4, "drunk", "напился на вахте", everyone: true, cap: 8);
            if (captain.IsBot)
                captain.Report($"{drunk.Name} пьян на службе. Гвардии — задержать и усыпить до вытрезвления.", channel: Channel.Command,
                    identifier: $"ntcslogistics.drunk.{drunk.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"вытрезвление: {drunk.Name} пьян ({Drunk(drunk):0}) на глазах у капитана {captain.Name} — задерживает {officer.Name}", Color.Orange);
        }
    }

    // NTCS Bot Logistics: one of the outpost's people (or of a Coalition patrol) hurts one of our crew — the nearest security bot
    // arrests HIM (the game's arrest: stun, then handcuffs; freed after two minutes). Hitting the outpost's people ourselves is not
    // our security's business: the outpost has its own guards. Attacks within our crew go through Security (warnings, the ID card).
    private static void Watch()
    {
        foreach (var c in Character.CharacterList)
        {
            if (c.IsDead || !c.IsHuman || !c.IsOurCrew() || watched.ContainsKey(c)) continue;
            var victim = c;
            Character.OnAttackedHandler handler = (attacker, result) =>
            {
                if (!Logistics.RunsAi || attacker is null || attacker == victim || attacker.IsDead || !attacker.IsHuman || victim.IsDead) return;
                if (attacker.TeamID != CharacterTeamType.FriendlyNPC || attacker.IsHandcuffed || held.ContainsKey(attacker.ID)) return;
                // An arrest under warrant (outpost guards, an inspection, the patrol): not our security's business.
                if (Wanted.LawfulArrest(attacker)) return;
                if (!Ustav.Hurt(attacker, result)) return;
                assaults.TryAdd(attacker.ID, victim.Name);
            };
            watched[c] = handler;
            c.OnAttacked += handler;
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
                .OrderBy(SecurityTeam.GuardRank).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, attacker.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) continue;
            assaults.Remove(id);
            ai.ObjectiveManager.AddObjective(new DrunkArrestObjective(officer, ai.ObjectiveManager, attacker, print, $"напал на нашего — {victimName}", sedate: false));
            if (attacker.IsOurCrew()) Esteem.Deed(officer, 2, "order", "навёл порядок на борту", cap: 6);
            print($"СБ: чужой {attacker.Name} напал на {victimName} — задерживает {officer.Name}", Color.Orange);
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
        // The guardhouse keeps its own (Brig): not freed here.
        foreach (var (id, _) in held.ToList()) if (Entity.FindEntityByID(id) is Character h && Brig.IsHeld(h)) held.Remove(id);
        foreach (var c in Character.CharacterList.Where(c => !c.IsDead && c.IsHuman && c.IsOurCrew() && c.IsHandcuffed && !held.ContainsKey(c.ID)
                     && !Brig.IsHeld(c) && !Security.IsSentenced(c) && !BeingArrested(c)))
            held[c.ID] = Timing.TotalTime + MinHoldSeconds;
        foreach (var (id, until) in held.ToList())
        {
            if (Entity.FindEntityByID(id) is not Character c || c.Removed || c.IsDead) { held.Remove(id); continue; }
            if (!c.IsHandcuffed && Timing.TotalTime > until) { held.Remove(id); continue; }
            if (Drunk(c) > SoberAt || c.IsUnconscious || Timing.TotalTime < until) continue;
            held.Remove(id);
            foreach (var cuffs in c.Inventory?.FindAllItems(i => i.HasTag(Tags.HandLockerItem), recursive: false).ToList() ?? [])
                Entity.Spawner?.AddEntityToRemoveQueue(cuffs);
            Security.Bots().FirstOrDefault()?.Report(c.IsOurCrew() ? $"{c.Name} трезв — наручники сняты, к службе." : $"{c.Name} отпущен — наручники сняты.",
                identifier: $"ntcslogistics.sober.free.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"вытрезвление: {c.Name} трезв, освобождён", Color.LightGreen);
        }
    }

    /// <summary>An officer of ours is on his way with him (arrest, carrying to the guardhouse).</summary>
    internal static bool BeingArrested(Character c) => Security.Bots().Any(b => b.AIController is HumanAIController a
        && a.ObjectiveManager.Objectives.OfType<DrunkArrestObjective>().Any(o => o.Target == c && !o.Abandon && !o.IsCompleted));

    /// <summary>Once per round each security bot gets a stun gun with darts and a pair of handcuffs, if he has none.</summary>
    private static void EquipSecurity()
    {
        foreach (var officer in Security.Bots())
        {
            if (!equipped.Add(officer.ID) || officer.Inventory is not { } inv) continue;
            if (inv.FindItem(i => i.Prefab.Identifier == "stungun", recursive: true) is null && ItemPrefab.Prefabs.TryGet("stungun".ToIdentifier(), out var gun))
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
    private AIObjectiveGoTo? approach, carry;
    private bool warned, delivered, asleep;
    private float elapsed;

    private readonly string reason;
    private readonly bool sedate;

    /// <summary>Goes on his record (an attack, a killing); drunkenness alone does not — he is only held till sober.</summary>
    private readonly bool counts;

    internal DrunkArrestObjective(Character character, AIObjectiveManager manager, Character target, Action<string, Color?> log, string reason, bool sedate,
        bool counts = true)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.log = log;
        this.reason = reason;
        this.sedate = sedate;
        this.counts = counts;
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
        if (elapsed > 300) { Abandon = true; log($"гауптвахта: {character.Name} не смог задержать {Target.Name} за 5 минут", Color.Orange); return; }
        if (subObjectives.Any()) return;

        // NTCS Bot Logistics: no fight. The game's arrest (combat in «arrest» mode) took whatever weapon scored best — with the batons
        // put away that was the diving knife, and the officers knifed the drunks (15:05, Jeremiah Huber, Ethel Pearson). Now the officer
        // walks up to him, puts him to sleep for three minutes (a stun kept up — no propofol, which can kill), handcuffs him and carries
        // him to the guardhouse while he sleeps.
        if (!asleep)
        {
            if (!warned)
            {
                warned = true;
                character.Report($"{Target.Name}: {reason}. Задерживаю.", identifier: $"ntcslogistics.drunk.arrest.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
            if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 110 || !character.CanInteractWith(Target))
            {
                TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager, repeat: true) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => RemoveSubObjective(ref approach));
                return;
            }
            Sleep.Put(Target, Sleep.ArrestSeconds);
            Cuff();
            asleep = true;
            character.Report(Prisoners.Is(Target) ? $"{Target.Name}, пойдёшь со мной. Без фокусов." : $"{Target.Name}, спать. Три минуты подумаешь.", identifier: $"ntcslogistics.brig.sleep.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"гауптвахта: {character.Name} усыпил {Target.Name} на 3 мин и надел наручники ({reason})", Color.Orange);
            return;
        }

        // Our own: carried, asleep, to the guardhouse (the Legat's morgue) and left there behind the hatch.
        // A prisoner we are carrying (Prisoners) likewise; one badly hurt stays where he is, for the medics.
        if (!delivered && (Target.IsOurCrew() || Prisoners.Is(Target) && !BadlyHurt(Target)) && Brig.Room() is { } room
            && (Target.IsOurCrew() || room.WaterPercentage < 30 && room.FireSources.Count == 0))
        {
            if (Target.CurrentHull == room)
            {
                if (character.SelectedCharacter == Target) character.DeselectCharacter();
                delivered = true;
                log($"гауптвахта: {character.Name} доставил {Target.Name} в «{room.DisplayName}»", Color.Orange);
            }
            else
            {
                Brig.Expect(room);
                Sleep.Put(Target, 20);   // asleep at least until he is brought in
                if (character.SelectedCharacter != Target)
                {
                    if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 120 || !character.CanInteractWith(Target))
                    {
                        TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { CloseEnough = 80 },
                            onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => { RemoveSubObjective(ref approach); delivered = true; });
                        return;
                    }
                    character.SelectCharacter(Target);
                    character.Report($"{Target.Name} — на гауптвахту.", identifier: $"ntcslogistics.brig.carry.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
                }
                TryAddSubObjective(ref carry, constructor: () => new AIObjectiveGoTo(Brig.Spot(room), character, objectiveManager) { CloseEnough = 100 },
                    onCompleted: () => RemoveSubObjective(ref carry),
                    onAbandon: () =>
                    {
                        RemoveSubObjective(ref carry);
                        delivered = true;
                        log($"гауптвахта: {character.Name} не смог донести {Target.Name} до «{room.DisplayName}» — остаётся в наручниках на месте", Color.Orange);
                    });
                return;
            }
        }
        Done(sedate ? "в наручниках, спит до вытрезвления" : "задержан, в наручниках");
    }

    private static bool BadlyHurt(Character c) => NtcsBotAi.Runtime.Round?.AssessmentOf(c.ID)?.Category is NtcsBotAi.Core.TriageCategory.Immediate;

    /// <summary>Handcuffs on him: the officer's own pair, or a new one; what he held drops.</summary>
    private void Cuff()
    {
        // A prisoner is searched: the baton and the shotgun he picked up go to the officer, or on the floor.
        if (Prisoners.Is(Target) && Target.Inventory is { } pockets)
            foreach (var arm in pockets.FindAllItems(i => !i.HasTag(Tags.HandLockerItem) && (i.GetComponent<RangedWeapon>() is not null || i.Components.Any(k => k.GetType().Name == "MeleeWeapon")), recursive: true).ToList())
                if (character.Inventory?.TryPutItem(arm, character, CharacterInventory.AnySlot) != true) arm.Drop(Target);
        if (Target.IsHandcuffed || Target.Inventory is not { } inv) return;
        foreach (var held in Target.HeldItems.ToList()) held.Drop(Target);
        var cuffs = character.Inventory?.FindItem(i => i.HasTag(Tags.HandLockerItem), recursive: true);
        var hands = new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand };
        if (cuffs is not null && inv.TryPutItem(cuffs, character, hands)) return;
        if (ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var prefab))
            Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: c => { if (!Target.Removed) inv.TryPutItem(c, null, hands); });
    }

    private void Done(string what)
    {
        // An outsider (outpost people, a patrol) arrested by our officers: always (drunk or sober) to the brig and the medic takes his
        // organs, as with our own convicts (his share of the body's price goes to the bank). Should the medic give up, the sentence
        // is handed to him again (Security.RetrySentences).
        if (Prisoners.Is(Target))
        {
            if (character.SelectedCharacter == Target) character.DeselectCharacter();
            log($"пленные: {Target.Name} — {(Target.CurrentHull == Brig.Room() ? "сдан на гауптвахту" : "в наручниках, оставлен на месте")} ({character.Name})", Color.LightGreen);
            IsCompleted = true;
            return;
        }
        if (!Target.IsOurCrew())
        {
            Security.Convict(Target);
            character.Report($"{Target.Name} задержан за нападение на экипаж. Передаю Медблоку — на органы.", identifier: $"ntcslogistics.drunk.done.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            Security.SentenceNow(Target, "чужой, напавший на экипаж, задержан — приговор: на органы");
            IsCompleted = true;
            return;
        }
        if (character.SelectedCharacter == Target) character.DeselectCharacter();
        character.Report($"{Target.Name} {what}.", identifier: $"ntcslogistics.drunk.done.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        log($"вытрезвление: {Target.Name} {what} ({character.Name})", Color.LightGreen);
        // Every arrest of ours goes on the record: the first two — the guardhouse, the third — the medical inventory. One already
        // sentenced (still fighting) just waits there, asleep, for the medic.
        if (Security.IsSentenced(Target)) Sleep.Put(Target, Sleep.ArrestSeconds);
        else if (!counts)
        {
            Brig.Hold(Target);
            log($"гауптвахта: {Target.Name} — до вытрезвления ({reason}), в счёт арестов не идёт ({Brig.Count(Target)}/{Brig.Limit})", Color.Orange);
        }
        else if (Brig.Record(Target, character, reason, log) < Brig.Limit) Brig.Hold(Target);
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        approach = null;
        carry = null;
    }
}
