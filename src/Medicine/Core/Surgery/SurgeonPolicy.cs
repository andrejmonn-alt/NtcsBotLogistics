namespace NtcsBotAi.Core;

/// <summary>A crew bot as the surgeon policy sees it. Available = alive and conscious.</summary>
public readonly record struct SurgeonCandidate(int Id, bool IsMedicByJob, float MedicalSkill, bool Available);

/// <summary>
/// Who may start a surgery (design §7.2, product rules): nobody, if there is a capable player medic in the crew; the
/// medic by profession; the non-medic (including the acting medic and whoever has an order) only with no medic available and high medical skill,
/// or with more medical skill than the best available medic.
/// </summary>
public static class SurgeonPolicy
{
    /// <summary>Minimum medical skill of a non-medic to operate with no medic available.</summary>
    public const float NonMedicMinSkill = 60;

    public static bool CanOperate(SurgeonCandidate who, IReadOnlyList<SurgeonCandidate> crewBots, bool ablePlayerMedic)
    {
        if (ablePlayerMedic || !who.Available) return false;
        if (who.IsMedicByJob) return true;
        var medics = crewBots.Where(c => c.IsMedicByJob && c.Available).ToList();
        return medics.Count == 0 ? who.MedicalSkill >= NonMedicMinSkill : who.MedicalSkill > medics.Max(m => m.MedicalSkill);
    }
}
