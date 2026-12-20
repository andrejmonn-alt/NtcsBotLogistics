namespace NtcsBotAi.Core;

/// <summary>
/// "Nothing actionable" seen by one rescuer holds for anyone who knows no more than they do (02 §6.5): the missing item is the submarine's,
/// not the one who looked. Without this, the medics took turns: each went to the patient, found nothing and left.
/// Time in game seconds, always passed as a parameter.
/// </summary>
public sealed class NothingActionableBoard
{
    /// <summary>How long the patient stays out of dispatch for anyone who knows no more.</summary>
    public const double TtlSeconds = 30;

    /// <summary>Anyone with more than this much medical skill above whoever looked still tries (may pass the risk check).</summary>
    public const float SkillMargin = 10;

    private readonly Dictionary<int, (double Until, float Skill, string[] Missing)> marks = new();

    /// <param name="missingItems">Items that whoever looked was missing: anyone carrying one of them still tries (an item held by another living
    /// person is invisible to whoever marked).</param>
    public void Mark(int patientId, float skill, double now, IReadOnlyCollection<string>? missingItems = null)
    {
        var valid = marks.TryGetValue(patientId, out var m) && now < m.Until;
        marks[patientId] = (now + TtlSeconds, valid ? Math.Max(m.Skill, skill) : skill, [.. (valid ? m.Missing : []).Union(missingItems ?? [])]);
    }

    public bool Excludes(int patientId, float skill, double now, Func<string, bool>? carries = null) =>
        marks.TryGetValue(patientId, out var m) && now < m.Until && skill <= m.Skill + SkillMargin && (carries is null || !m.Missing.Any(carries));

    /// <summary>The patient changed (got worse, passed out, changed hull): worth looking again.</summary>
    public void Forget(int patientId) => marks.Remove(patientId);
}
