namespace NtcsLogistics.Core;

/// <summary>An organ of the patient: its name, how damaged (0–100), and whether a donor's one is aboard for him.</summary>
public readonly record struct OrganState(string Name, float Damage, bool DonorAboard);

/// <summary>
/// The hopeless: a dead organ (heart, lungs, liver or kidneys — Neurotrauma holds it at 100 for good from 99) and no transplant for it,
/// together with a brain damaged above 170 of 200. Either alone is not hopeless and is treated to the end.
/// </summary>
public static class Hopeless
{
    /// <summary>From here Neurotrauma fixes an organ at 100: it never heals again.</summary>
    public const float DeadOrgan = 99;

    /// <summary>He dies at 200.</summary>
    public const float LostBrain = 170;

    public static string? Why(float brain, IEnumerable<OrganState> organs)
    {
        if (brain <= LostBrain) return null;
        var dead = organs.Where(o => o.Damage >= DeadOrgan && !o.DonorAboard).Select(o => o.Name).ToList();
        return dead.Count == 0 ? null : $"погибло: {string.Join(", ", dead)}; мозг {brain:0} из 200";
    }

    /// <summary>Conditions of the transplants one kind of organ gives (as Neurotrauma's scalpel does); none from a ruined one.</summary>
    public static IReadOnlyList<float> Yield(string damageAffliction, float damage) => damageAffliction != "kidneydamage"
        ? damage < 90 ? [100 - damage] : []
        : damage < 50 ? [100 - damage * 2, 100] : damage < 95 ? [100 - (damage - 50) * 2] : [];
}
