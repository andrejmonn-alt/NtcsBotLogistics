namespace NtcsBotAi.Core;

/// <summary>Whom the bot may attend: nobody, only itself, only life threats of others, or everything.</summary>
public enum Mandate { None, SelfOnly, LifeSavingOnly, Full }

/// <summary>Bot situation that decides the mandate.</summary>
public readonly record struct DutyState(bool IsMedic, bool HasRescueOrder, bool HasWaitOrder, bool InCombat, bool InDanger,
    bool Conscious, bool OutsideSub, bool HasDivingProtection);

/// <summary>NtcsBotAi settings that the policy reads; the plugin brings them from the game menu.</summary>
/// <param name="Conserve">Supply conservation (ADR-0022): minor self-limiting findings are observed and scarce supplies kept.</param>
public sealed record NtcsBotAiOptions(bool NonMedicLifeSaving = true, bool SelfCare = true, bool Conserve = true);

/// <summary>Single rule for the mandate (02 §6.3).</summary>
public static class MandatePolicy
{
    public static Mandate For(DutyState duty, NtcsBotAiOptions options)
    {
        var mandate = Raw(duty, options);
        return mandate == Mandate.SelfOnly && !options.SelfCare ? Mandate.None : mandate;
    }

    private static Mandate Raw(DutyState duty, NtcsBotAiOptions options) =>
        !duty.Conscious || duty.InDanger ? Mandate.None :
        duty.OutsideSub && !duty.HasDivingProtection ? Mandate.None :
        duty.HasRescueOrder ? Mandate.Full :
        duty.HasWaitOrder ? Mandate.SelfOnly :
        duty.IsMedic ? Mandate.Full :
        // Help from non-medics only inside the sub (02 §6.4).
        duty.OutsideSub ? Mandate.None :
        duty.InCombat ? Mandate.SelfOnly :
        options.NonMedicLifeSaving ? Mandate.LifeSavingOnly : Mandate.SelfOnly;
}
