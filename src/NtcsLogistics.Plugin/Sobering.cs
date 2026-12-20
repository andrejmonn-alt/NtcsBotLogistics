using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Drunk on duty in front of the captain: anyone of our crew (player or bot) who is visibly drunk (drunk 40+, the strength at which the
/// game describes a person as drunk) in the same room as a captain gets propofol from a bot medic and is carried to the medbay to sleep
/// it off. Not with low blood pressure (the Seminar forbids propofol then); a medic in the middle of an operation is never taken off it.
/// </summary>
internal static class Sobering
{
    internal const float DrunkFrom = 40;
    private const double Cooldown = 600;

    private static float timer;
    private static readonly Dictionary<ushort, double> handled = new();

    internal static void Reset() => handled.Clear();

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is null) return;
        var now = Timing.TotalTime;
        var captains = Character.CharacterList.Where(c => !c.IsDead && !c.IsIncapacitated && c.IsHuman && c.IsOurCrew() && c.HasJob("captain")).ToList();
        if (captains.Count == 0) return;

        foreach (var drunk in Character.CharacterList.Where(c => !c.IsDead && c.IsHuman && c.IsOurCrew() && Drunk(c) >= DrunkFrom).ToList())
        {
            if (handled.TryGetValue(drunk.ID, out var at) && now - at < Cooldown) continue;
            if (captains.FirstOrDefault(c => c != drunk && c.CurrentHull is { } h && h == drunk.CurrentHull) is not { } captain) continue;
            if (Logistics.FindMedbay(captain) is not { } medbay || drunk.CurrentHull == medbay) continue;
            var medic = Character.CharacterList
                .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob("medicaldoctor") && c != drunk
                    && c.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<SoberObjective>().Any()
                    && NtcsBotAi.Runtime.Round?.Operating(c.ID) != true)
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, drunk.WorldPosition)).FirstOrDefault();
            if (medic?.AIController is not HumanAIController medicAi) continue;
            handled[drunk.ID] = now;
            medicAi.ObjectiveManager.AddObjective(new SoberObjective(medic, medicAi.ObjectiveManager, drunk, medbay, print));
            if (captain.IsBot)
                captain.Report($"{drunk.Name} пьян на службе. Медику — усыпить и в медотсек до вытрезвления.", channel: Channel.Command,
                    identifier: $"ntcslogistics.drunk.{drunk.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"вытрезвление: {drunk.Name} пьян ({Drunk(drunk):0}) при капитане {captain.Name} — {medic.Name} везёт в медотсек", Color.Orange);
        }
    }

    internal static float Drunk(Character c) => c.CharacterHealth?.GetAfflictionStrengthByIdentifier("drunk".ToIdentifier()) ?? 0;

    internal static float BloodPressure(Character c) =>
        c.CharacterHealth?.GetAffliction("bloodpressure".ToIdentifier()) is { } bp ? bp.Strength : 100;
}

/// <summary>Propofol to the drunk, wait for him to go under, carry him to the medbay.</summary>
internal sealed class SoberObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics sober".ToIdentifier();
    private const string Propofol = "propofol";
    private readonly Character target;
    private readonly Hull medbay;
    private readonly Action<string, Color?> log;
    private AIObjectiveGetItem? getPropofol;
    private AIObjectiveGoTo? approach, carry;
    private bool injected, carrying;
    private float elapsed;

    internal SoberObjective(Character character, AIObjectiveManager manager, Character target, Hull medbay, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        this.target = target;
        this.medbay = medbay;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 70;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target.Removed || target.IsDead || target.CurrentHull == medbay && !carrying) IsCompleted = true;
        if (!injected && !target.IsIncapacitated && Sobering.Drunk(target) < Sobering.DrunkFrom) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 240) { Give("не вышло за 4 минуты"); return; }
        if (subObjectives.Any()) return;

        if (carrying)
        {
            if (target.CurrentHull == medbay || character.CurrentHull == medbay)
            {
                character.DeselectCharacter();
                character.Report($"{target.Name} в медотсеке, проспится.", identifier: $"ntcslogistics.sober.done.{target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
                log($"вытрезвление: {target.Name} доставлен в медотсек", Color.LightGreen);
                IsCompleted = true;
                return;
            }
            if (character.SelectedCharacter != target) character.SelectCharacter(target);
            TryAddSubObjective(ref carry, constructor: () => new AIObjectiveGoTo(medbay, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref carry), onAbandon: () => { RemoveSubObjective(ref carry); Give("нет пути в медотсек"); });
            return;
        }

        // Already out cold (drank himself under, or the propofol took): carry him.
        if (target.IsIncapacitated)
        {
            if (!Near()) { Approach(); return; }
            character.SelectCharacter(target);
            carrying = true;
            return;
        }
        if (injected) { if (!Near()) Approach(); return; } // propofol takes ~50 s to put him under: stay by him

        if (Sobering.BloodPressure(target) < 70) { Give("низкое давление, пропофол нельзя"); return; }
        var propofol = character.Inventory.FindItemByIdentifier(Propofol.ToIdentifier(), recursive: true);
        if (propofol is null)
        {
            TryAddSubObjective(ref getPropofol, constructor: () => new AIObjectiveGetItem(character, Propofol.ToIdentifier(), objectiveManager, equip: false),
                onCompleted: () => RemoveSubObjective(ref getPropofol), onAbandon: () => { RemoveSubObjective(ref getPropofol); Give("нет пропофола"); });
            return;
        }
        if (!Near()) { Approach(); return; }
        character.SelectCharacter(target);
        propofol.ApplyTreatment(character, target, target.AnimController.GetLimb(LimbType.Torso));
        character.DeselectCharacter();
        injected = true;
        character.Report($"{target.Name}, пьяным на службе нельзя. Пропофол — и в медотсек.", identifier: $"ntcslogistics.sober.{target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    private bool Near() => Vector2.Distance(character.WorldPosition, target.WorldPosition) < 120 && character.CanInteractWith(target);

    private void Approach() =>
        TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 80 },
            onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => { RemoveSubObjective(ref approach); Give("не добраться"); });

    private void Give(string why)
    {
        if (character.SelectedCharacter == target) character.DeselectCharacter();
        character.Report($"Вытрезвить {target.Name} не могу: {why}.", identifier: $"ntcslogistics.sober.fail.{target.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        log($"вытрезвление: {character.Name} — {target.Name}: {why}", Color.Orange);
        Abandon = true;
    }

    public override void Reset()
    {
        base.Reset();
        getPropofol = null;
        approach = null;
        carry = null;
    }
}
