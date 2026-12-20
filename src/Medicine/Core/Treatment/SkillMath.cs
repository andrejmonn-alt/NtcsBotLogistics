namespace NtcsBotAi.Core;

/// <summary>How medical skill becomes a chance of success (03 §2).</summary>
public enum SkillFormula { Linear, VanillaXml, None }

public static class SkillMath
{
    /// <summary>clamp(skill/req; 0; 1); requirement ≤ 0 → 1.</summary>
    public static float Linear(float skill, float req) => req <= 0 ? 1 : Math.Clamp(skill / req, 0, 1);

    /// <summary>Base-game formula for XML-only items: min(1; clamp((skill − req + 100)/100; 0; 1) / 0.5).</summary>
    public static float VanillaXml(float skill, float req) => Math.Min(1, Math.Clamp((skill - req + 100) / 100, 0, 1) / 0.5f);

    /// <summary>
    /// Chance of success. For <see cref="SkillFormula.Linear"/>, the mod's base-game check setting decides:
    /// on → base-game formula; off → linear; unknown → the minimum of the two.
    /// </summary>
    public static float Success(SkillFormula formula, float skill, float req, bool? vanillaSkillCheck) => formula switch
    {
        SkillFormula.Linear => vanillaSkillCheck switch
        {
            true => VanillaXml(skill, req),
            false => Linear(skill, req),
            null => Math.Min(Linear(skill, req), VanillaXml(skill, req)),
        },
        SkillFormula.VanillaXml => VanillaXml(skill, req),
        _ => 1,
    };
}
