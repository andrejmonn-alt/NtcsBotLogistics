using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Airway and breathing: respiratory arrest, pneumothorax and tamponade (03 §7–8).
/// Readings use the maximum across sites: NT may put these afflictions on the body or the torso.
/// </summary>
public sealed class AirwayPack : IProtocolPack
{
    private const string RespiratoryArrestId = "respiratory_arrest";
    private const float CompressionMin = 10;
    private const float NeedleIndication = 5;
    private const float NeedleActive = 20;
    private const float NeedleSeated = 90;
    private const float OrganDamageRise = 8;
    private const float OverdoseMin = 30;
    private const float OxygenLowDrop = 30;

    public string Id => "airway";

    public const string UnsafeUnconsciousId = "unsafe_unconscious";

    /// <summary>Drowning or out of air, incapacitated: immediate.</summary>
    private const float EndangeredThreat = 0.85f;

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new(RespiratoryArrestId, Tier.A, [BodySite.Body], [NtIds.RespiratoryArrest], (ctx, _) => ctx.Patient.Max(NtIds.RespiratoryArrest) > 0.1f ? 0.95f : 0),
        new("pneumothorax", Tier.R, [BodySite.Body], [NtIds.Pneumothorax], (ctx, _) => Compression(ctx.Patient.Max(NtIds.Pneumothorax))),
        new("tamponade", Tier.C, [BodySite.Body], [NtIds.Tamponade], (ctx, _) => Compression(ctx.Patient.Max(NtIds.Tamponade))),
        // Incapacitated in a dangerous hull or in a suit without air: without this finding they never entered dispatch, and the
        // secure step only runs inside a care session. There is no intervention: the secure step is what resolves it.
        new(UnsafeUnconsciousId, Tier.D, [BodySite.Body], [], (ctx, _) =>
            ctx.Patient.Vitals is { Alive: true, RecentlyIncapacitated: true } v && (v.InUnsafeHull || v.SuitWithoutAir) ? EndangeredThreat : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            // XML only in NT: no mod handler.
            Id = "naloxone", Treats = [RespiratoryArrestId], ItemIds = [NtIds.Naloxone],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 39, Benefit = 0.8f, FailureHarm = 0.6f,
            ApplySeconds = 2, DeliverySeconds = 30, RedoseSeconds = 40, NeedsModProcessing = true,
            RequiredAfflictionIds = [NtIds.OpiateOverdose],
            Blocker = ctx => ctx.Patient.Max(NtIds.OpiateOverdose) <= OverdoseMin ? "no opioid overdose" : null,
            Evidence = e => e.After.Max(NtIds.OpiateOverdose) < e.Before.Max(NtIds.OpiateOverdose) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        Bvm("bvm_oxygen", NtIds.OxygenTank, benefit: 0.6f, "no oxygen tank in the BVM"),
        Bvm("bvm_oxygenite", NtIds.OxygeniteTank, benefit: 0.95f, "no oxygenite tank in the BVM"),
        new()
        {
            Id = "needle", Treats = ["pneumothorax", "tamponade"], ItemIds = [NtIds.Needle],
            Formula = SkillFormula.Linear, RequiredSkill = 20, Benefit = 0.7f, FailureHarm = 0.3f, ApplySeconds = 2,
            RequiredAfflictionIds = [NtIds.NeedleCatheter, NtIds.OrganDamage, NtIds.Pneumothorax, NtIds.Tamponade], UsesProfileHandler = true,
            TargetSite = _ => BodySite.Torso,
            Blocker = ctx => ctx.Patient.Max(NtIds.Pneumothorax) < NeedleIndication && ctx.Patient.Max(NtIds.Tamponade) < NeedleIndication ? "never preventive"
                : ctx.Patient.Max(NtIds.NeedleCatheter) > NeedleActive ? "needle active" : null,
            Evidence = e => e.After.Max(NtIds.NeedleCatheter) >= NeedleSeated ? ExecutionSignal.Triggered
                : e.After.Max(NtIds.OrganDamage) - e.Before.Max(NtIds.OrganDamage) >= OrganDamageRise ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
    ];

    private static float Compression(float strength) => strength >= CompressionMin ? Math.Clamp(strength / 40, 0.3f, 0.9f) : 0;

    // XML only in NT: no mod handler. The tank must be inside the BVM.
    private static InterventionDef Bvm(string id, string tank, float benefit, string missingTank) => new()
    {
        Id = id, Treats = [RespiratoryArrestId], ItemIds = [NtIds.Bvm], ReusableItem = true,
        Formula = SkillFormula.None, RequiredSkill = 0, Benefit = benefit, FailureHarm = 0, ApplySeconds = 1, RedoseSeconds = 2,
        RequiredAfflictionIds = [NtIds.OxygenLow, NtIds.RespiratoryArrest],
        RequiredContent = new Dictionary<string, string[]> { [NtIds.Bvm] = [tank] },
        Blocker = ctx => ctx.Item?.Tags?.Contains(tank) == true ? null : missingTank,
        Evidence = e => e.Before.Max(NtIds.OxygenLow) - e.After.Max(NtIds.OxygenLow) >= OxygenLowDrop
            || e.After.Max(NtIds.RespiratoryArrest) < e.Before.Max(NtIds.RespiratoryArrest) ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };
}
