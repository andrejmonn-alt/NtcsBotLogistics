namespace NtcsBotAi.Core;

/// <summary>A crew bot as the acting-medic choice sees it.</summary>
public readonly record struct CrewMember(int Id, bool IsMedic, bool Available, float MedicalSkill);

/// <summary>
/// Acting medic (02 §6.5): with no medic available in the crew, the bot with the most medical skill starts acting as a medic.
/// With hysteresis, so the post does not change hands with every skill point.
/// </summary>
public static class ActingMedic
{
    /// <summary>The current acting medic only loses the post to someone with more than this much extra medical skill.</summary>
    public const float SkillMargin = 10;

    public static int? Choose(IReadOnlyList<CrewMember> crew, int? current)
    {
        if (crew.Any(c => c.IsMedic && c.Available)) return null;
        var candidates = crew.Where(c => c.Available).ToList();
        if (candidates.Count == 0) return null;
        var best = candidates.OrderByDescending(c => c.MedicalSkill).ThenBy(c => c.Id).First();
        var kept = candidates.Where(c => c.Id == current).Select(c => (CrewMember?)c).FirstOrDefault();
        return kept is { } k && k.MedicalSkill + SkillMargin >= best.MedicalSkill ? k.Id : best.Id;
    }
}
