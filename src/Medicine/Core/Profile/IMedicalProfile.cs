namespace NtcsBotAi.Core;

/// <summary>
/// Contract of a medical profile (E-02): mod metadata, protocol packs, blood type and contamination mapping,
/// and the cardiac arrest condition. The Core knows no mod's IDs.
/// </summary>
public interface IMedicalProfile
{
    string Id { get; }
    string ContentPackageName { get; }
    string WorkshopId { get; }
    IReadOnlyList<string> SupportedVersions { get; }
    IReadOnlyList<IProtocolPack> Packs { get; }

    /// <summary>Id of the cardiac arrest condition (post-arrest continuity).</summary>
    string ArrestConditionId { get; }

    BloodGroup? BloodGroupOfAffliction(string afflictionId);

    BloodGroup? BloodGroupOfItem(string itemId);

    bool IsContaminationTag(string tag);

    /// <summary>
    /// Unconscious by the mod's physiology, even if the base game says otherwise (the vitality of a patient in arrest oscillates
    /// around 0 under NT). With no model, the game's reading applies.
    /// </summary>
    bool Unconscious(PatientSnapshot snapshot) => !snapshot.Vitals.Conscious;

    /// <summary>Patient suspended by the mod (e.g. NT stasis bag): no findings, like the dead, until taken out of it.</summary>
    bool Suspended(PatientSnapshot snapshot) => false;

    /// <summary>Prognosis without treatment (03 §2.6). With no model, nobody is expectant.</summary>
    Prognosis Prognose(PatientSnapshot snapshot) => Prognosis.Stable;

    /// <summary>The mod's surgery facts; <c>null</c> = the profile does not operate.</summary>
    ISurgeryProfile? Surgery => null;
}
