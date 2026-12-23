using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Maintenance and escalation (03 §7–8, §10): replace a dirty bandage, remove the tourniquet after repair, treat an infected
/// wound and warn when the patient needs a surgery that the <c>surgery</c> pack does not yet perform (a group X finding, informative only).
/// </summary>
public sealed class MaintenancePack : IProtocolPack
{
    /// <summary>Minimum threat, just so the finding exists: the weight of group X is 0 and 0 would mean "absent".</summary>
    private const float InformativeThreat = 0.01f;

    private static readonly BodySite[] Extremities = [BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];
    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, .. Extremities];

    public string Id => "maintenance";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new("dirty_bandage", Tier.K, Limbs, [NtIds.BandagedDirty, NtIds.Bleeding], (ctx, site) =>
            ctx.Patient.Get(NtIds.BandagedDirty, site) >= 10 && ctx.Patient.Get(NtIds.Bleeding, site) <= 5 ? 0.2f : 0),
        new("tourniquet_after_repair", Tier.K, Extremities, [NtIds.Tourniqueted, NtIds.ArterialCut], (ctx, site) =>
            ctx.Patient.Get(NtIds.Tourniqueted, site) >= 1 && ctx.Patient.Get(NtIds.ArterialCut, site) <= 0 ? 0.4f : 0),
        new("infected_wound", Tier.K, Limbs, [NtIds.InfectedWound], (ctx, site) => ctx.Patient.Get(NtIds.InfectedWound, site) >= 20 ? 0.2f : 0),
        new("needs_surgery", Tier.X, [BodySite.Body], [NtIds.Gangrene, NtIds.Burn], (ctx, _) => NeedsSurgery(ctx.Patient) ? InformativeThreat : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            // The new bandage removes the dirty one.
            Id = "rebandage", Treats = ["dirty_bandage"], ItemIds = [NtIds.AntiBleeding1, NtIds.AntiBleeding2],
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.8f, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = 6,
            RequiredAfflictionIds = [NtIds.BandagedDirty], UsesProfileHandler = true,
            Evidence = e => e.After.Get(NtIds.BandagedDirty, e.Site) < e.Before.Get(NtIds.BandagedDirty, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
        new()
        {
            // The shears remove the tourniquet and the limb's bandages; if the bleeding returns, limb_bleeding reappears.
            Id = "remove_tourniquet", Treats = ["tourniquet_after_repair"], ItemIds = [NtIds.TraumaShears], ReusableItem = true,
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.9f, FailureHarm = 0.1f, ApplySeconds = 2,
            RequiredAfflictionIds = [NtIds.Tourniqueted, NtIds.PlasterCast, NtIds.Bleeding], UsesProfileHandler = true,
            Blocker = ctx => ctx.Patient.Get(NtIds.PlasterCast, ctx.Site) > 0 ? "the shears would remove the cast" : null,
            Evidence = e => e.Before.Get(NtIds.Tourniqueted, e.Site) >= 1 && e.After.Get(NtIds.Tourniqueted, e.Site) <= 0 ? ExecutionSignal.Triggered
                : e.After.Get(NtIds.Bleeding, e.Site) - e.Before.Get(NtIds.Bleeding, e.Site) >= 10 ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
        new()
        {
            Id = "ointment_infection", Treats = ["infected_wound"], ItemIds = [NtIds.Ointment, NtIds.AntisepticSpray], Supply = SupplyClass.Standard,
            Formula = SkillFormula.Linear, RequiredSkill = 10, Benefit = 0.7f, FailureHarm = 0, ApplySeconds = 2, RedoseSeconds = 10,
            RequiredAfflictionIds = [NtIds.Ointmented],
            RequiredContent = new Dictionary<string, string[]> { [NtIds.AntisepticSpray] = [NtIds.Antiseptic] },
            UsesProfileHandler = true,
            Blocker = ctx => ctx.Item?.ItemId == NtIds.AntisepticSpray && ctx.Item.Tags?.Contains(NtIds.Antiseptic) != true ? "spray without antiseptic" : null,
            Evidence = e => e.After.Get(NtIds.Ointmented, e.Site) > e.Before.Get(NtIds.Ointmented, e.Site) ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];

    /// <summary>
    /// Triggers from 03 §10 that do not yet have a procedure in the <c>surgery</c> pack: gangrene below amputation level and a burn above 50
    /// (the ointment only works up to 50, and NT calls for surgery).
    /// </summary>
    // NTCS Bot Logistics: gangrene only — a third-degree burn now has its own finding and operation (SurgeryPack «third_degree_burn»).
    private static bool NeedsSurgery(PatientSnapshot p) => p.Max(NtIds.Gangrene) >= 15;

    private const float SevereBurn = 50;
}
