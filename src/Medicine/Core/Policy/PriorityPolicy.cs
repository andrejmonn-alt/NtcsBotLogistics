namespace NtcsBotAi.Core;

/// <summary>Everything that decides the priority of a care objective.</summary>
/// <remarks><c>PatientOpen</c>: the patient has an incision open from this surgery session.</remarks>
public readonly record struct PriorityInput(Mandate Mandate, TriageCategory Category, bool IsSelf, bool HasExecutableWork,
    bool IsOrder, float OrderPriority, bool RescuerIsMedic, bool YieldToOrderInstance, bool OutsideUnprotected, bool PatientOpen = false);

/// <summary>Single priority policy, used by the autonomous instance and the order instance (02 §6.4).</summary>
public static class PriorityPolicy
{
    /// <summary>Self-care with a life threat.</summary>
    public const float Self = 90;

    /// <summary>Another patient with a life threat, rescuer is a medic or has an order: above FindSafety (80).</summary>
    public const float OtherLifeMedic = 85;

    /// <summary>Another patient with a life threat, rescuer is a non-medic.</summary>
    public const float OtherLifeNonMedic = 75;

    public const float Urgent = 65;
    public const float Operational = 45;

    /// <summary>
    /// Surgery under way (NTCS Bot Logistics, Семинар: the surgeon leaves nothing half done): above orders, self-care, other patients and
    /// FindSafety; below only real danger (100).
    /// </summary>
    public const float OpenSurgery = 95;

    /// <summary>Maintenance: only with a <see cref="Mandate.Full"/> mandate.</summary>
    public const float Maintenance = 20;

    public static float For(PriorityInput i)
    {
        if (!i.HasExecutableWork || i.YieldToOrderInstance || i.OutsideUnprotected || i.Mandate == Mandate.None) return 0;
        var computed = i.IsSelf ? SelfCare(i.Category) : OtherPatient(i);
        if (i.PatientOpen) computed = Math.Max(computed, OpenSurgery);
        return i.IsOrder ? Math.Max(computed, i.OrderPriority) : computed;
    }

    private static float SelfCare(TriageCategory category) => category switch
    {
        TriageCategory.Immediate => Self,
        TriageCategory.Urgent => Urgent,
        TriageCategory.Delayed => Operational,
        _ => 0,
    };

    private static float OtherPatient(PriorityInput i)
    {
        if (i.Mandate == Mandate.SelfOnly) return 0;
        var medicOrOrder = i.RescuerIsMedic || i.IsOrder;
        return i.Category switch
        {
            TriageCategory.Immediate => medicOrOrder ? OtherLifeMedic : OtherLifeNonMedic,
            _ when i.Mandate == Mandate.LifeSavingOnly => 0,
            TriageCategory.Urgent => Urgent,
            TriageCategory.Delayed => Operational,
            TriageCategory.Minor when i.Mandate == Mandate.Full => Maintenance,
            _ => 0,
        };
    }
}
