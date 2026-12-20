namespace NtcsBotAi.Core;

/// <summary>
/// What surgery needs to know about the mod (surgery design §7.4): the kit, the anesthetic and the analgesic, when the mod allows
/// operating, when anesthesia already cancels the shock of the steps, and the current traumatic shock.
/// </summary>
public interface ISurgeryProfile
{
    string KitItemId { get; }

    /// <summary>General anesthesia: cancels the shock of the steps once it takes effect.</summary>
    string AnestheticItemId { get; }

    /// <summary>Enough for the mod to allow operating on a conscious patient.</summary>
    string AnalgesicItemId { get; }

    bool CanOperateOn(PatientSnapshot patient);

    bool AnesthesiaSafe(PatientSnapshot patient);

    /// <summary>Anesthetic already acting, still below the safe level: wait instead of applying another.</summary>
    bool AnesthesiaRising(PatientSnapshot patient);

    float Shock(PatientSnapshot patient);
}
