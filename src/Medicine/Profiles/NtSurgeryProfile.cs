using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>Surgery facts in NT CS 2.1.0h1.</summary>
public sealed class NtSurgeryProfile : ISurgeryProfile
{
    /// <summary><c>HF.CanPerformSurgeryOn</c>: analgesia ≥ 1 or unconsciousness ≥ 0.1.</summary>
    private const float AnalgesiaToOperate = 1;
    private const float UnconsciousnessToOperate = 0.1f;

    /// <summary>From this level anesthesia gives <c>safesurgery</c> (cancels the shock of the steps); below it, analgesia only.</summary>
    private const float SafeAnesthesia = 15;

    public string KitItemId => NtIds.SurgeryKit;
    public string AnestheticItemId => NtIds.Propofol;
    public string AnalgesicItemId => NtIds.Morphine;

    public bool CanOperateOn(PatientSnapshot patient) =>
        patient.Max(NtIds.Analgesia) >= AnalgesiaToOperate || patient.Max(NtIds.Unconsciousness) >= UnconsciousnessToOperate;

    public bool AnesthesiaSafe(PatientSnapshot patient) => patient.Max(NtIds.Anesthesia) >= SafeAnesthesia;

    public bool AnesthesiaRising(PatientSnapshot patient) => patient.Max(NtIds.Anesthesia) is > 0 and < SafeAnesthesia;

    public float Shock(PatientSnapshot patient) => patient.Max(NtIds.TraumaticShock);
}
