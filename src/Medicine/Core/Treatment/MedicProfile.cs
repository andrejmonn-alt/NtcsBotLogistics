namespace NtcsBotAi.Core;

/// <summary>
/// The rescuer, as the selection sees them. <c>SimplePhysics</c> belongs to the rescuer (far from players, no CPR animation).
/// <c>LifeSavingOnly</c>: a non-medic rescuing another; only treats what threatens life (02 §6.5).
/// </summary>
public sealed record MedicProfile(int MedicId, float MedicalSkill, bool IsMedic, bool SimplePhysics, bool? VanillaSkillCheck, bool Restricted = false,
    bool LifeSavingOnly = false);
