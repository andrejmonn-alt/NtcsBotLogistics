namespace NtcsBotAi.Core;

/// <summary>
/// NTCS Bot Logistics: a patient once pulled out of an overdose is afraid of opiates. While he is awake none are chosen for him; before an
/// operation the anesthetic takes their place when there is any. The game side sets <see cref="Refuses"/> (by the patient's id).
/// </summary>
public static class OpiateFear
{
    public static Func<int, bool> Refuses = _ => false;

    /// <summary>Put to sleep on purpose (an arrest, a sentence carried out): not to be woken by the medics.</summary>
    public static Func<int, bool> KeptAsleep = _ => false;

    public static bool IsOpiate(string itemId) => itemId is "opium" or "antidama1" or "antidama2";
}
