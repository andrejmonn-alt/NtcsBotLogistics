namespace NtcsLogistics.Core;

/// <summary>What decides whether a patient can still be saved (Neurotrauma's strengths; organs 0–100, brain 0–200).</summary>
public readonly record struct VitalOrgans(float Heart, float Lungs, float Brain, float Hypoxemia, bool Arrest, bool HeartForHim, bool LungsForHim);

/// <summary>
/// The hopeless: those who are certain to die whatever is done. A dead heart or dead lungs with no transplant aboard — Neurotrauma holds
/// an organ at 99 or more there for good, and the arrest comes back within seconds of every shock; or a brain so far gone, with the heart
/// stopped, that he dies before a heart can be started. Not a bad organ, not a deep coma: those are treated to the end.
/// </summary>
public static class Hopeless
{
    /// <summary>From here Neurotrauma fixes an organ at 100: it never heals again.</summary>
    public const float DeadOrgan = 99;

    /// <summary>He dies at 200; without blood flow it rises by 1 a second, and starting a heart takes 40 s on average.</summary>
    public const float LostBrain = 185;

    public static string? Why(VitalOrgans p) =>
        p.Brain >= LostBrain && p.Arrest && p.Hypoxemia >= 80 ? "мозг погиб, сердце стоит"
        : p.Heart >= DeadOrgan && !p.HeartForHim ? "сердце погибло, донорского нет"
        : p.Lungs >= DeadOrgan && !p.LungsForHim ? "лёгкие погибли, донорских нет"
        : null;

    /// <summary>Conditions of the transplants one kind of organ gives (as Neurotrauma's scalpel does); none from a ruined one.</summary>
    public static IReadOnlyList<float> Yield(string damageAffliction, float damage) => damageAffliction != "kidneydamage"
        ? damage < 90 ? [100 - damage] : []
        : damage < 50 ? [100 - damage * 2, 100] : damage < 95 ? [100 - (damage - 50) * 2] : [];
}
