namespace NtcsBotAi.Core;

public enum AnesthesiaAction { Ready, Wait, GiveAnalgesic, GiveAnesthetic, Close, Unavailable }

/// <summary>
/// Preparation of the patient before each step that requires an operable patient (surgery design §7.4): unconscious, with safe
/// anesthesia or, in a short procedure, with analgesia, it operates. The short one goes with an analgesic (the anesthetic is rare); the long one
/// on a conscious patient only with an anesthetic, waiting for it to take effect. With the site already open it never waits for the anesthetic: retracted
/// skin and open bone add shock to a conscious patient; it gives the analgesic, which acts in seconds, or closes.
/// </summary>
public static class AnesthesiaPlan
{
    /// <param name="has">The item is within reach (queried only when the decision depends on it).</param>
    public static AnesthesiaAction Decide(ISurgeryProfile profile, PatientSnapshot patient, bool unconscious, bool shortProcedure, bool siteOpen,
        Func<string, bool> has, bool medicating = false)
    {
        var canOperate = profile.CanOperateOn(patient);
        if (canOperate && (unconscious || shortProcedure || profile.AnesthesiaSafe(patient))) return AnesthesiaAction.Ready;
        // A just-given drug is still arriving (morphine takes 20 s): wait for the effect, with no redose or drug switch.
        if (medicating) return AnesthesiaAction.Wait;
        var analgesicHelps = !canOperate && (unconscious || shortProcedure);
        if (siteOpen)
            return analgesicHelps && has(profile.AnalgesicItemId) ? AnesthesiaAction.GiveAnalgesic : AnesthesiaAction.Close;
        if (profile.AnesthesiaRising(patient)) return AnesthesiaAction.Wait;
        if (analgesicHelps && has(profile.AnalgesicItemId)) return AnesthesiaAction.GiveAnalgesic;
        return has(profile.AnestheticItemId) ? AnesthesiaAction.GiveAnesthetic : AnesthesiaAction.Unavailable;
    }
}
