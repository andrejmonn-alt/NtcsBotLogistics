namespace NtcsLogistics.Core;

/// <summary>A charge for medicines spent on a patient.</summary>
public sealed record Fine(string Payer, string Patient, int Amount, FineReason Reason);

public enum FineReason
{
    /// <summary>The patient was drunk during the trip: pays half of what was spent on him.</summary>
    Drunk,
    /// <summary>A crewmate hurt the patient: the attacker pays all of it, even if the patient died.</summary>
    Assault,
}

/// <summary>Who pays for which treatment, counted at the outpost.</summary>
public static class Fines
{
    public const double DrunkShare = 0.5;

    /// <param name="treatmentCost">Price of the medicines spent on each patient this trip.</param>
    /// <param name="drunk">Patients who were drunk during the trip.</param>
    /// <param name="attackerOf">For each patient, the crewmate who hurt him last (if any).</param>
    public static IReadOnlyList<Fine> Compute(IReadOnlyDictionary<string, int> treatmentCost, IReadOnlySet<string> drunk,
        IReadOnlyDictionary<string, string> attackerOf)
    {
        var fines = new List<Fine>();
        foreach (var (patient, cost) in treatmentCost.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            if (cost <= 0) continue;
            // Both rules apply on their own: a drunk who got beaten pays his half, and the one who beat him pays it all.
            if (attackerOf.TryGetValue(patient, out var attacker) && attacker != patient)
                fines.Add(new Fine(attacker, patient, cost, FineReason.Assault));
            if (drunk.Contains(patient))
                fines.Add(new Fine(patient, patient, (int)Math.Ceiling(cost * DrunkShare), FineReason.Drunk));
        }
        return fines;
    }

    /// <summary>What can actually be taken: the fine, or everything the payer has if that is less.</summary>
    public static int Collectable(int fine, int balance) => Math.Max(0, Math.Min(fine, balance));
}

/// <summary>
/// A crewmate died on board: the player medics pay a fine into the medical fund, by what killed him (Neurotrauma and vanilla causes).
/// What the medic could have caught costs more; what he could do nothing about costs less.
/// </summary>
public static class DeathFines
{
    public sealed record Category(string Name, int Fine);

    public static readonly Category OrganFailure = new("отказ органа", 150);
    public static readonly Category BloodLoss = new("кровопотеря и шок", 100);
    public static readonly Category Poisoning = new("отравление, передозировка", 100);
    public static readonly Category Trauma = new("травма, ожог, взрыв", 75);
    public static readonly Category Environment = new("давление, удушье, утопление", 50);
    public static readonly Category Disconnected = new("вышел из игры", 0);
    public static readonly Category Other = new("прочее", 100);

    private static readonly Dictionary<string, Category> ByAffliction = new(StringComparer.OrdinalIgnoreCase)
    {
        ["heartdamage"] = OrganFailure, ["lungdamage"] = OrganFailure, ["liverdamage"] = OrganFailure, ["kidneydamage"] = OrganFailure,
        ["organdamage"] = OrganFailure, ["cardiacarrest"] = OrganFailure, ["respiratoryarrest"] = OrganFailure, ["heartattack"] = OrganFailure,
        ["fibrillation"] = OrganFailure, ["sepsis"] = OrganFailure, ["neurotrauma"] = OrganFailure, ["hypoxemia"] = OrganFailure,
        ["pneumothorax"] = OrganFailure,
        ["bloodloss"] = BloodLoss, ["internalbleeding"] = BloodLoss, ["traumaticshock"] = BloodLoss, ["arterialcutbleeding"] = BloodLoss,
        ["bleeding"] = BloodLoss,
        ["cyanidepoisoning"] = Poisoning, ["morbusinepoisoning"] = Poisoning, ["sufforinpoisoning"] = Poisoning, ["opiateoverdose"] = Poisoning,
        ["radiationsickness"] = Poisoning, ["deliriuminepoisoning"] = Poisoning, ["paralysis"] = Poisoning,
        ["blunttrauma"] = Trauma, ["lacerations"] = Trauma, ["gunshotwound"] = Trauma, ["bitewounds"] = Trauma, ["explosiondamage"] = Trauma,
        ["burn"] = Trauma, ["internaldamage"] = Trauma, ["fracturedskull"] = Trauma, ["spinalcordinjury"] = Trauma,
        ["barotrauma"] = Environment, ["oxygenlow"] = Environment,
    };

    /// <param name="causeType">The game's cause of death type (Pressure, Suffocation, Drowning, Affliction, Disconnected…).</param>
    /// <param name="afflictionId">The affliction that killed, when there was one.</param>
    public static Category Classify(string causeType, string? afflictionId) => causeType switch
    {
        "Pressure" or "Suffocation" or "Drowning" => Environment,
        "Disconnected" => Disconnected,
        _ => afflictionId is not null && ByAffliction.TryGetValue(afflictionId, out var category) ? category : Other,
    };

    /// <summary>Shares the stop's death fines among the player medics, equally; each pays what he has, no debt.</summary>
    public static int Each(int total, int medics) => medics <= 0 ? 0 : (int)Math.Ceiling(total / (double)medics);
}

/// <summary>A crewmate pulled back from collapse (cardiac or respiratory arrest) and alive: a small bonus from the fund to the players who treated him.</summary>
public static class Premiums
{
    public const int PerSave = 50;

    /// <summary>Seconds a patient must stay alive and out of arrest for it to count as a save.</summary>
    public const float StableSeconds = 30;

    public static int Each(int savers) => savers <= 0 ? 0 : PerSave / savers;
}

/// <summary>Order of business at an outpost, seconds after docking.</summary>
public static class OutpostSchedule
{
    public enum Step { Fines, Sell, PayDonors, Buy, DrawBlood }

    /// <summary>Last, but not to be skipped: one O− blood pack from a universal donor.</summary>
    public static readonly IReadOnlyList<(Step Step, float At)> Default =
    [
        (Step.Fines, 15), (Step.Sell, 45), (Step.PayDonors, 75), (Step.Buy, 105), (Step.DrawBlood, 135),
    ];

    /// <summary>The steps that became due between <paramref name="before"/> and <paramref name="now"/> (seconds since docking).</summary>
    public static IEnumerable<Step> Due(float before, float now, float speed = 1) =>
        Default.Where(s => s.At / speed > before && s.At / speed <= now).Select(s => s.Step);
}
