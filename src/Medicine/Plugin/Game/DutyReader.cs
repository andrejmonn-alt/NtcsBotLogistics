using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Reads from the game the bot's situation that decides the mandate (02 §6.3).</summary>
internal static class DutyReader
{
    private static readonly Identifier RescueOrder = "rescue".ToIdentifier();
    private static readonly Identifier WaitOrder = "wait".ToIdentifier();
    private static readonly Identifier MedicalSkill = "medical".ToIdentifier();

    internal static bool IsMedicByJob(Character character) =>
        character.Info?.Job?.Prefab.Identifier.Value.Contains("medicaldoctor", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Medic by job, or acting medic chosen by the coordinator.</summary>
    internal static bool IsMedic(Character character) => IsMedicByJob(character) || Runtime.Round?.IsActingMedic(character.ID) == true;

    internal static DutyState Read(Character character, AIObjectiveManager manager) => new(
        IsMedic(character),
        HasRescueOrder: manager.CurrentOrders.Any(o => o.Identifier == RescueOrder),
        HasWaitOrder: manager.CurrentOrders.Any(o => o.Identifier == WaitOrder),
        InCombat: manager.HasActiveObjective<AIObjectiveCombat>(),
        InDanger: manager.GetObjective<AIObjectiveFindSafety>()?.Priority >= 100,
        // With the mod's physiology: a patient in arrest does not treat themselves just because they "woke up" for an instant.
        Conscious: !(Runtime.Round?.RecentlyIncapacitated(character, RoundCoordinator.Now) ?? character.IsUnconscious),
        OutsideSub: character.CurrentHull is null,
        HasDivingProtection: HasDivingProtection(character));

    /// <summary>Bot with the Wait order: untouchable for the other bots (surgery design §7.3).</summary>
    internal static bool HasWaitOrder(Character character) =>
        character.AIController is HumanAIController ai && ai.ObjectiveManager.CurrentOrders.Any(o => o.Identifier == WaitOrder);

    internal static Mandate Mandate(Character character, AIObjectiveManager manager) => MandatePolicy.For(Read(character, manager), Runtime.Options);

    internal static float MedicalSkillOf(Character character) => character.GetSkillLevel(MedicalSkill);

    /// <summary>The rescuer as selection sees them. A non-medic rescuing someone else only treats life threats.</summary>
    internal static MedicProfile MedicProfileOf(Character character, Character patient, AIObjectiveManager manager) => new(
        // SimplePhysics false: CPR turns on the rescuer's full physics (FullPhysics), so it is no longer a blocker.
        character.ID, character.GetSkillLevel(MedicalSkill), IsMedic(character), SimplePhysics: false,
        Runtime.Probe?.VanillaSkillCheck, Restricted: Runtime.Probe?.ProcessingKnown != true,
        // A patient with the Wait order is only treated in an emergency (ADR-0020): only what threatens life.
        LifeSavingOnly: patient != character && (Mandate(character, manager) == NtcsBotAi.Core.Mandate.LifeSavingOnly || HasWaitOrder(patient)));

    /// <summary>Diving suit with oxygen and no shortness of breath.</summary>
    internal static bool HasDivingProtection(Character character) => HumanAIController.HasDivingSuit(character) && !character.IsLowInOxygen;
}
