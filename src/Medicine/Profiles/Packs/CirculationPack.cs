using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Circulation: cardiac arrest, fibrillation, tachycardia, blood loss and low pressure (03 §5, §7–9).
/// Resuscitation chooses by the expected time until circulation returns (ETR).
/// </summary>
public sealed class CirculationPack : IProtocolPack
{
    private const string ArrestId = NtIds.ArrestCondition;
    private const string FibrillationId = "fibrillation";

    /// <summary>Fixed times from 03 §5: apply 1 s; the AED shock takes effect in 3.2 s, the defibrillator's in 2 s; 5 s cooldown.</summary>
    private const float ApplyAndShock = 1 + 3.2f;
    private const float DefibShock = 1 + 2f;
    private const float ShockSpacing = 5;

    /// <summary>Adrenaline converts the arrest into fibrillation 20; CPR ends it in 20 ÷ f; with CPR blocked, 120 s (last resort).</summary>
    private const float FibrillationAfterAdrenaline = 20;
    private const float LastResortSeconds = 120;

    private const double PostArrestWindowSeconds = 60;

    /// <summary>Above this, the previous adrenaline dose is still acting.</summary>
    private const float AdrenalineActing = 30;

    public string Id => "circulation";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        // Focus: in arrest NT zeroes the available oxygen and the target pressure; ventilating, transfusing or giving saline only work once circulation is back.
        new(ArrestId, Tier.C, [BodySite.Body], [NtIds.CardiacArrest], (ctx, _) => ctx.Patient.Body(NtIds.CardiacArrest) > 0.1f ? 1 : 0) { Focus = true },
        new(FibrillationId, Tier.C, [BodySite.Body], [NtIds.Fibrillation], (ctx, _) => ctx.Patient.Body(NtIds.Fibrillation) is var f && f >= 1
            ? ctx.LastArrestAt is { } at && ctx.Patient.Time - at <= PostArrestWindowSeconds ? 0.9f : Math.Clamp(f / 40, 0.3f, 0.8f)
            : 0),
        new("increased_heart_rate", Tier.C, [BodySite.Body], [NtIds.IncreasedHeartRate],
            (ctx, _) => ctx.Patient.Body(NtIds.IncreasedHeartRate) is var v && v >= 50 ? Math.Clamp(v / 100 * 0.6f, 0.3f, 0.6f) : 0),
        new("blood_loss", Tier.C, [BodySite.Body], [NtIds.BloodLoss], (ctx, _) => ctx.Patient.Body(NtIds.BloodLoss) switch
        {
            >= 45 => 0.9f,
            >= 30 => 0.6f,
            >= 15 => 0.3f,
            _ => 0,
        }),
        // A missing reading is 0: the pressure only counts if the reading exists.
        new("low_pressure", Tier.C, [BodySite.Body], [NtIds.BloodPressure, NtIds.BloodLoss], (ctx, _) =>
            // Also with high blood loss: the transfusion (blood_loss, higher band) comes first; with no compatible blood, saline
            // holds the pressure (in NT, pressure < 70 feeds hypoxemia).
            ctx.Patient.SitesWith(NtIds.BloodPressure).Any() && ctx.Patient.Body(NtIds.BloodPressure) < 70 ? 0.5f : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            Id = "adrenaline", Treats = [ArrestId], ItemIds = [NtIds.Adrenaline],
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 1, FailureHarm = 0, ApplySeconds = 1, RedoseSeconds = 60,
            RequiredAfflictionIds = [NtIds.AfAdrenaline], UsesProfileHandler = true,
            // Not over a working autopulse: it takes the arrest off by itself (15 a second) and pushes the pressure up as the adrenaline
            // does; the two together carried andrejmonn over 150, where Neurotrauma deals strokes (28 Dec).
            Blocker = ctx => ctx.Patient.Body(NtIds.AfAdrenaline) > AdrenalineActing ? "adrenaline still acting"
                : ctx.Patient.Body(NtIds.CprBuffAuto) > 0 ? "the autopulse is pumping: adrenaline on top raises the pressure to a stroke" : null,
            Etr = AdrenalineEtr,
            Evidence = e => e.After.Body(NtIds.AfAdrenaline) > e.Before.Body(NtIds.AfAdrenaline) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            Id = "aed", Treats = [ArrestId, FibrillationId, "increased_heart_rate", ChronicPack.TachycardiaId], ItemIds = [NtIds.Aed], ReusableItem = true,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 1, FailureHarm = 0, ApplySeconds = 1,
            // Spent battery: swap for one from the submarine before the shock.
            RequiredContent = new Dictionary<string, string[]> { [NtIds.Aed] = NtIds.Batteries },
            RequiredAfflictionIds = [], UsesProfileHandler = true,
            Etr = AedEtr,
            Evidence = BatteryDropped,
        },
        new()
        {
            Id = "defibrillator", Treats = [ArrestId, FibrillationId, ChronicPack.TachycardiaId], ItemIds = [NtIds.Defibrillator], ReusableItem = true,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 1, FailureHarm = 0, ApplySeconds = 1,
            RequiredContent = new Dictionary<string, string[]> { [NtIds.Defibrillator] = NtIds.Batteries },
            RequiredAfflictionIds = [], UsesProfileHandler = true,
            Etr = DefibrillatorEtr,
            Evidence = BatteryDropped,
        },
        new()
        {
            // NTCS Bot Logistics: Neurotrauma's AutoPulse. Put on the patient (its own handler puts it in his outerwear slot) with a
            // battery in it, it pumps the heart by itself: arrest −15 a second, fibrillation −1, low oxygen −3, pressure +5, no broken
            // ribs — about 8 minutes on a cell. It frees the medic's hands: the reanimator puts it on and turns to the next one. Never
            // in a dangerous hull — the handler would take his diving suit off for it.
            Id = "autopulse", Treats = [ArrestId, FibrillationId], ItemIds = [NtIds.AutoPulse], ReusableItem = true,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 1, FailureHarm = 0, ApplySeconds = 2,
            RequiredContent = new Dictionary<string, string[]> { [NtIds.AutoPulse] = NtIds.Batteries },
            RequiredAfflictionIds = [NtIds.CprBuffAuto], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Body(NtIds.CprBuffAuto) > 0 ? "autopulse already working"
                : ctx.Patient.Vitals.InUnsafeHull || ctx.Patient.Vitals.OutsideSub ? "dangerous hull: the autopulse would take his suit off"
                : null,
            Etr = AutoPulseEtr,
            Evidence = e => e.After.Body(NtIds.CprBuffAuto) > e.Before.Body(NtIds.CprBuffAuto) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // Game mechanic, no item; the evidence comes from the plugin's CPR success hook.
            Id = "cpr", Treats = [ArrestId, FibrillationId], ItemIds = [],
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 1, FailureHarm = 0, ApplySeconds = 0,
            RequiredAfflictionIds = [NtIds.CardiacArrest, NtIds.Fibrillation],
            Blocker = ctx => CprBlocked(ctx.Patient, ctx.Medic),
            Etr = CprEtr,
            Evidence = _ => ExecutionSignal.None,
        },
        new()
        {
            Id = "transfusion", Treats = ["blood_loss"], ItemIds = NtIds.BloodPacks,
            Formula = SkillFormula.None, RequiredSkill = 0, Benefit = 0.7f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 3,
            RequiredAfflictionIds = [NtIds.BloodLoss], UsesProfileHandler = true,
            Blocker = ctx => ctx.Item?.DonorGroup is not { } donor ? null
                : ctx.Patient.BloodGroup is { } recipient ? (Blood.CanReceive(recipient, donor) ? null : "incompatible blood")
                : donor == BloodGroup.ONeg ? null : "patient type unknown: O− only",
            Evidence = e => e.ItemConsumed || e.Before.Body(NtIds.BloodLoss) - e.After.Body(NtIds.BloodLoss) >= 15 ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        Fluid("saline", NtIds.AntiBloodLoss1, requiredSkill: 10, NtIds.Acidosis, NtIds.AfSaline, "high acidosis"),
        Fluid("ringer", NtIds.RingersSolution, requiredSkill: 20, NtIds.Alkalosis, NtIds.AfRingers, "high alkalosis"),
    ];

    private static InterventionDef Fluid(string id, string item, float requiredSkill, string imbalance, string marker, string blocked) => new()
    {
        Id = id, Treats = ["low_pressure"], ItemIds = [item],
        Formula = SkillFormula.Linear, RequiredSkill = requiredSkill, Benefit = 0.4f, FailureHarm = 0,
        ApplySeconds = 2, DeliverySeconds = 10, RedoseSeconds = 15, NeedsModProcessing = true,
        RequiredAfflictionIds = [imbalance, marker], UsesProfileHandler = true,
        Blocker = ctx => ctx.Patient.Body(imbalance) > 20 ? blocked : null,
        Evidence = e => e.After.Body(marker) > e.Before.Body(marker) ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };

    private static ExecutionSignal BatteryDropped(EvidenceInput e) => e.BatteryDrop > 0 ? ExecutionSignal.Triggered : ExecutionSignal.None;

    private static bool IsArrest(EtrContext ctx) => ctx.Finding.ConditionId == ArrestId;

    /// <summary>Chance of an AED shock reversing the arrest: clamp(skill/200; 0.2; 0.4).</summary>
    private static float AedArrestChance(MedicProfile medic) => Math.Clamp(medic.MedicalSkill / 200, 0.2f, 0.4f);

    private static float? AedEtr(EtrContext ctx)
    {
        var t = ctx.Item?.SecondsToHand ?? 0;
        if (ctx.Item?.Charges == 0) return null;
        if (!IsArrest(ctx)) return t + ApplyAndShock; // in fibrillation the shock is deterministic
        var p = AedArrestChance(ctx.Medic);
        // In arrest, with few charges and an adrenaline that can be used now, the adrenaline → AED path is better.
        if (ctx.Item?.Charges is { } charges && 1 - MathF.Pow(1 - p, charges) < 0.5f && AdrenalineUsable(ctx)) return null;
        return t + ApplyAndShock + (1 / p - 1) * ShockSpacing;
    }

    private static float? AdrenalineEtr(EtrContext ctx)
    {
        var t = ctx.Item?.SecondsToHand ?? 0;
        var aed = ctx.AllItems.Where(i => i.ItemId == NtIds.Aed && i.Ready && i.Charges != 0).Select(i => (float?)i.SecondsToHand).Min();
        if (aed is { } aedToHand) return t + 1 + aedToHand + ApplyAndShock;
        return CprBlocked(ctx.Patient, ctx.Medic) is not null ? t + 1 + LastResortSeconds : t + 1 + FibrillationAfterAdrenaline / CprEffectiveness(ctx.Medic);
    }

    private static float? DefibrillatorEtr(EtrContext ctx)
    {
        if (ctx.Item?.Charges == 0) return null;
        var skill = ctx.Medic.MedicalSkill / 100;
        var p = IsArrest(ctx) ? MathF.Pow(skill, 4) : skill * skill;
        if (p <= 0) return null;
        return (ctx.Item?.SecondsToHand ?? 0) + DefibShock + (1 / Math.Min(p, 1) - 1) * ShockSpacing;
    }

    /// <summary>
    /// Reason not to do CPR, or <c>null</c>. In arrest, never consciousness: NT removes it within seconds, and dropping the patient in that
    /// interval left the medic standing idle beside them. Outside arrest, only a conscious patient beyond the tolerance (consciousness flickers in
    /// fibrillation, and the game's CPR only works on someone who is incapacitated).
    /// </summary>
    private static string? CprBlocked(PatientSnapshot patient, MedicProfile medic) =>
        medic.SimplePhysics ? "rescuer in simple physics (no CPR animation)"
        : patient.Body(NtIds.CprBuffAuto) > 0 ? "the autopulse is pumping"
        : patient.Body(NtIds.CardiacArrest) <= 0.1f && patient.Vitals.Conscious && !patient.Vitals.RecentlyIncapacitated ? "patient conscious"
        : null;

    /// <summary>Adrenaline among the items, with no other dose still acting and outside the redose window.</summary>
    private static bool AdrenalineUsable(EtrContext ctx) =>
        ctx.AllItems.Any(i => i.ItemId == NtIds.Adrenaline) && ctx.Patient.Body(NtIds.AfAdrenaline) <= AdrenalineActing
        && ctx.Patient.Body(NtIds.CprBuffAuto) <= 0
        && ctx.LockedOut?.Invoke("adrenaline") != true;

    /// <summary>To hand, two seconds to put on, then the arrest at 15 a second (and what fibrillation follows at 1 a second, cut short by a shock).</summary>
    private static float? AutoPulseEtr(EtrContext ctx) =>
        (ctx.Item?.SecondsToHand ?? 0) + 2 + (IsArrest(ctx) ? ctx.Patient.Body(NtIds.CardiacArrest) / 15 + 10 : ctx.Patient.Body(NtIds.Fibrillation));

    private static float? CprEtr(EtrContext ctx)
    {
        var f = CprEffectiveness(ctx.Medic);
        return IsArrest(ctx)
            ? (ctx.Patient.Body(NtIds.CardiacArrest) - 5) / (2 * f) + FibrillationAfterAdrenaline / f
            : ctx.Patient.Body(NtIds.Fibrillation) / f;
    }

    /// <summary>
    /// Fraction of the time with the CPR buff active: 1 − (1 − P_pump)⁴, with P_pump = clamp((0.007 × skill)²; 0.05; 0.5)
    /// (one pump per second; the buff lasts 4 s).
    /// </summary>
    private static float CprEffectiveness(MedicProfile medic)
    {
        var pump = Math.Clamp(MathF.Pow(0.007f * medic.MedicalSkill, 2), 0.05f, 0.5f);
        return 1 - MathF.Pow(1 - pump, 4);
    }
}
