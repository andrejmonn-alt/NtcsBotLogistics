namespace NtcsBotAi.Core;

/// <summary>
/// A patient who needs care, as dispatch sees it. <c>OwnerApplying</c>: the owner is securing, applying or
/// checking. <c>OwnerWorking</c>: the owner is past the approach (fetching the item, positioning, applying). <c>Expectant</c> and
/// <c>SecondsToDeath</c> come from the prognosis (03 §2.6). <c>HandsOff</c>: untouchable for the other bots (Wait order,
/// player care). <c>OwnerOperating</c>: the owner has the patient open in surgery. <c>IsPlayer</c>: a real player, ahead of a bot on a tie.
/// <c>OptionalOnly</c>: only an optional treatment remains (ADR-0022): served last, by a medic left free, when nobody on the team is waiting.
/// </summary>
public sealed record PatientSlot(int PatientId, float MaxThreat, TriageCategory Category, float X, float Y, int? Owner, bool OwnerApplying,
    bool OwnerWorking = false, bool Expectant = false, float SecondsToDeath = float.PositiveInfinity, bool HandsOff = false, bool OwnerOperating = false,
    int Team = 0, bool IsPlayer = false, bool OptionalOnly = false);

/// <summary>A bot that can provide care, as dispatch sees it.</summary>
public sealed record HelperSlot(int MedicId, float X, float Y, float MedicalSkill, Mandate Mandate, bool Available, int Team = 0);

/// <summary>
/// Greedy dispatch (02 §6.5): patients by descending threat; each gets the eligible helper with the lowest cost,
/// with the current owner staying on and self-care as a last resort.
/// </summary>
public static class Dispatcher
{
    /// <summary>Vertical distance costs 3× (stairs).</summary>
    public const float VerticalPenalty = 3f;

    /// <summary>Another helper only takes the patient from the owner if it costs less than this fraction of the owner's cost.</summary>
    public const float StealFactor = 0.5f;

    /// <summary>Extra cost of the patient treating themselves.</summary>
    public const float SelfPenaltyUnits = 1000f;

    /// <summary>Cost per medical skill point below 50.</summary>
    public const float SkillPenaltyPerPoint = 20f;

    private const float SkillPenaltyThreshold = 50f;

    /// <summary>Extra cost of a pair whose ownership expired recently (a penalty, not an exclusion).</summary>
    public const float ExpiredPenaltyUnits = 5000f;


    /// <summary>Patient → medic. <paramref name="penalty"/>(medic, patient) adds cost (e.g. expired pair).</summary>
    /// <param name="unservedTeams">Filled with the teams that still have a patient needing real care with no helper: there, no optional care.</param>
    public static IReadOnlyDictionary<int, int> Assign(IReadOnlyList<PatientSlot> patients, IReadOnlyList<HelperSlot> helpers,
        Func<int, int, bool> excluded, Func<int, int, float>? penalty = null, ISet<int>? unservedTeams = null)
    {
        var assignments = new Dictionary<int, int>();
        var busyWithOthers = new HashSet<int>();
        // Anyone with an immediate threat to their own life looks after themselves before rescuing another (and does not count as a free medic).
        var inOwnDanger = patients.Where(p => p.Category == TriageCategory.Immediate).Select(p => p.PatientId).ToHashSet();
        // Same team only: the bot's objective only enumerates its own team, and a cross-team assignment never becomes care.
        bool Usable(HelperSlot h, PatientSlot patient) => h.Available && h.Team == patient.Team && !excluded(h.MedicId, patient.PatientId)
            && (h.MedicId == patient.PatientId || !patient.HandsOff && !busyWithOthers.Contains(h.MedicId) && !inOwnDanger.Contains(h.MedicId));
        void Take(PatientSlot patient, int helperId)
        {
            assignments[patient.PatientId] = helperId;
            if (helperId != patient.PatientId) busyWithOthers.Add(helperId);
        }

        // First, an owner in the middle of applying stays until the evidence is checked, even if the mandate no longer covers the patient
        // (e.g. after the tourniquet the patient drops to Minor) and even if another patient is more severe: interrupting a
        // dressing halfway would lose both the dressing and the evidence.
        // An operating owner also stays: the open patient does not change hands because of distance or mandate (design §7.3).
        foreach (var patient in patients.Where(p => p.OwnerApplying || p.OwnerOperating))
            if (helpers.FirstOrDefault(h => h.MedicId == patient.Owner) is { } applying && Usable(applying, patient))
                Take(patient, applying.MedicId);

        // NTCS Bot Logistics: a medic keeps the patient he is walking to while nobody more urgent is left without a medic. The greedy
        // order below changes from second to second as threats and times to death move, and the same patient passed from hand to
        // hand every 1–5 s (153 «reassigned» in one round, Eastman went Dollinger → Radebaugh → Dollinger → Radebaugh in 15 s).
        var mostUrgentUnowned = patients.Where(p => !assignments.ContainsKey(p.PatientId) && !p.OptionalOnly && !p.HandsOff
                && (p.Owner is null || p.Owner == p.PatientId))
            .Select(TriageRank).DefaultIfEmpty(int.MaxValue).Min();
        foreach (var patient in patients.Where(p => !assignments.ContainsKey(p.PatientId) && !p.OptionalOnly && p.Owner is { } o && o != p.PatientId
                         && (TriageRank(p) <= mostUrgentUnowned || Kept(p)))
                     .OrderBy(TriageRank).ThenByDescending(p => p.MaxThreat))
            if (helpers.FirstOrDefault(h => h.MedicId == patient.Owner) is { Mandate: Mandate.Full } owner && Usable(owner, patient))
                Take(patient, owner.MedicId);

        // A real player wins only a clinical tie (same group, threat and time to death), never a more urgent bot.
        foreach (var patient in patients.Where(p => !assignments.ContainsKey(p.PatientId) && !p.OptionalOnly)
                     .OrderBy(TriageRank).ThenByDescending(p => p.MaxThreat).ThenBy(p => p.SecondsToDeath).ThenBy(p => p.IsPlayer ? 0 : 1)
                     .ThenBy(p => p.PatientId))
        {
            var eligible = helpers
                .Where(h => Usable(h, patient))
                .Select(h => (Helper: h, Cost: Cost(h, patient, penalty)))
                .ToList();
            var medicFree = eligible.Any(e => e.Helper.Mandate == Mandate.Full);
            // NTCS Bot Logistics: a non-medic already working on the patient (fetching, applying) keeps him when a medic frees up — the
            // medic used to take over mid-dose and start again from nothing (the navigator's last minutes went that way).
            eligible = eligible.Where(e => Allowed(e.Helper, patient, medicFree) || patient.OwnerWorking && e.Helper.MedicId == patient.Owner)
                .OrderBy(e => e.Cost).ThenBy(e => e.Helper.MedicId).ToList();
            if (eligible.Count == 0) continue;

            var chosen = eligible[0];
            // The owner stays if already working on the patient (fetching an item, applying) or if the other does not cost less than half:
            // switching by the distance of someone who left to fetch an item made the patient pass from hand to hand. A medic owner never
            // yields to a non-medic.
            if (patient.Owner is { } owner && eligible.FirstOrDefault(e => e.Helper.MedicId == owner) is { Helper: not null } current
                && (patient.OwnerWorking || chosen.Cost >= StealFactor * current.Cost
                    || current.Helper.Mandate == Mandate.Full && chosen.Helper.Mandate != Mandate.Full))
                chosen = current;

            Take(patient, chosen.Helper.MedicId);
        }

        // Optional care (ADR-0022) only where nobody is left waiting for real care, and only by a medic (or acting medic) still free.
        var unserved = patients.Where(p => !p.OptionalOnly && !p.HandsOff && !assignments.ContainsKey(p.PatientId)).Select(p => p.Team).ToHashSet();
        unservedTeams?.UnionWith(unserved);
        foreach (var patient in patients.Where(p => p.OptionalOnly && !assignments.ContainsKey(p.PatientId) && !unserved.Contains(p.Team))
                     .OrderBy(p => p.IsPlayer ? 0 : 1).ThenByDescending(p => p.MaxThreat).ThenBy(p => p.PatientId))
        {
            var eligible = helpers.Where(h => h.Mandate == Mandate.Full && Usable(h, patient))
                .Select(h => (Helper: h, Cost: Cost(h, patient, penalty))).OrderBy(e => e.Cost).ThenBy(e => e.Helper.MedicId).ToList();
            if (eligible.Count == 0) continue;
            var chosen = eligible[0];
            if (patient.Owner is { } owner && eligible.FirstOrDefault(e => e.Helper.MedicId == owner) is { Helper: not null } current
                && (patient.OwnerWorking || chosen.Cost >= StealFactor * current.Cost))
                chosen = current;
            Take(patient, chosen.Helper.MedicId);
        }
        return assignments;
    }

    /// <summary>
    /// NTCS Bot Logistics: with ten wounded and three medics somebody «more urgent» is always without a medic, and the forecast (recoverable
    /// or not) changes every second: a burnt man changed medics ten times and waited 3 min 40 s for the first dose. So a man in danger of
    /// his life keeps the medic who is coming to him, and an urgent one the medic who is already beside him or fetching his medicine.
    /// </summary>
    private static bool Kept(PatientSlot p) => p.Category == TriageCategory.Immediate || p.OwnerWorking && p.Category == TriageCategory.Urgent;

    /// <summary>
    /// Care order (02 §6.5): recoverable immediate, urgent, expectant immediate (dies before there is time to
    /// reverse it), delayed, minor. The expectant patient is not abandoned: they come after those with a better chance given care now.
    /// </summary>
    private static int TriageRank(PatientSlot p) => p.Category switch
    {
        TriageCategory.Immediate => p.Expectant ? 2 : 0,
        TriageCategory.Urgent => 1,
        TriageCategory.Delayed => 3,
        _ => 4,
    };

    private static float Cost(HelperSlot helper, PatientSlot patient, Func<int, int, float>? penalty) =>
        Math.Abs(helper.X - patient.X) + VerticalPenalty * Math.Abs(helper.Y - patient.Y)
        + SkillPenaltyPerPoint * Math.Max(0, SkillPenaltyThreshold - helper.MedicalSkill)
        + (helper.MedicId == patient.PatientId ? SelfPenaltyUnits : 0)
        + (penalty?.Invoke(helper.MedicId, patient.PatientId) ?? 0);

    /// <summary>Non-medic on another patient: only life threats, and only when no medic (or acting medic) is free for them.</summary>
    private static bool Allowed(HelperSlot helper, PatientSlot patient, bool medicFree) => helper.Mandate switch
    {
        Mandate.Full => true,
        Mandate.LifeSavingOnly => helper.MedicId == patient.PatientId || patient.Category == TriageCategory.Immediate && !medicFree,
        Mandate.SelfOnly => helper.MedicId == patient.PatientId,
        _ => false,
    };
}
