namespace NtcsBotAi.Core;

/// <summary>General state of the patient. The simple physics belongs to the rescuer (<c>MedicProfile</c>), not the patient.</summary>
/// <param name="Conscious">Base-game consciousness right now.</param>
/// <param name="RecentlyIncapacitated">Incapacitated now or a few seconds ago: tolerates consciousness that flickers (e.g. in fibrillation
/// after CPR), for callers that need the physical window rather than the instant.</param>
/// <param name="InUnsafeHull">The patient's hull is dangerous for someone lying in it (the criterion for securing).</param>
/// <param name="SuitWithoutAir">Diving suit without oxygen.</param>
public readonly record struct Vitals(bool Alive, bool Conscious, float Oxygen, bool OutsideSub, bool InUnsafeHull, bool RecentlyIncapacitated = false,
    bool SuitWithoutAir = false);
