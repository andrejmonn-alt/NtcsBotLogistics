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

/// <summary>A crewmate died on board: the player medics pay a fixed fine into the medical fund, whatever the cause.</summary>
public static class DeathFines
{
    public const int Default = 100;
    /// <summary>Death from pressure (barotrauma, implosion): the medic could do little about it.</summary>
    public const int Pressure = 50;

    public static int For(bool pressure) => pressure ? Pressure : Default;

    /// <summary>
    /// Shares the stop's death fines among the player medics, equally; each pays what he has, no debt. Returns what each owes.
    /// </summary>
    public static int Each(int total, int medics) => medics <= 0 ? 0 : (int)Math.Ceiling(total / (double)medics);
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
