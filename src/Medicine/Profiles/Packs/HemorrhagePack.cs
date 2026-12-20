using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>Hemorrhage: arterial cut and limb bleeding (03 §7–8).</summary>
public sealed class HemorrhagePack : IProtocolPack
{
    private const float ArterialThreat = 0.95f;
    private const float BleedingMin = 2;
    private const float BleedingThreatDivisor = 60;
    private const float BandagedRise = 10;
    private const float DamageRise = 5;
    private const float OpenWoundMin = 0.1f;
    private const float RedoseSeconds = 6;

    private static readonly BodySite[] Extremities = [BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];
    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, .. Extremities];
    private static readonly string[] OpenWounds = [NtIds.GunshotWound, NtIds.Lacerations, NtIds.BiteWounds, NtIds.ExplosionDamage];

    public string Id => "hemorrhage";

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        new("arterial_bleed", Tier.M, Extremities, [NtIds.ArterialCut, NtIds.Tourniqueted],
            (ctx, site) => ctx.Patient.Get(NtIds.ArterialCut, site) > 0 && ctx.Patient.Get(NtIds.Tourniqueted, site) < 1 ? ArterialThreat : 0),
        new("limb_bleeding", Tier.M, Limbs, [NtIds.Bleeding],
            (ctx, site) => ctx.Patient.Get(NtIds.Bleeding, site) is var b && b >= BleedingMin ? Math.Clamp(b / BleedingThreatDivisor, 0.1f, 0.8f) : 0),
    ];

    public IReadOnlyList<InterventionDef> Interventions { get; } =
    [
        new()
        {
            Id = "tourniquet", Treats = ["arterial_bleed"], ItemIds = [NtIds.Tourniquet],
            Formula = SkillFormula.Linear, RequiredSkill = 30, Benefit = 0.95f, FailureHarm = 0.1f, ApplySeconds = 2,
            RequiredAfflictionIds = [NtIds.Tourniqueted, NtIds.BluntTrauma], UsesProfileHandler = true,
            Blocker = ctx => !ctx.Site.IsExtremity() ? "never outside an extremity"
                : ctx.Patient.Get(NtIds.Tourniqueted, ctx.Site) >= 1 ? "already applied" : null,
            Evidence = e => e.After.Get(NtIds.Tourniqueted, e.Site) >= 1 ? ExecutionSignal.Triggered
                : !e.ItemConsumed && Rise(e, NtIds.BluntTrauma) >= DamageRise ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
        Bandage("plastiseal", NtIds.AntiBleeding2, requiredSkill: 22, benefit: 0.6f),
        Bandage("bandage", NtIds.AntiBleeding1, requiredSkill: 10, benefit: 0.45f),
        new()
        {
            Id = "suture", Treats = ["limb_bleeding"], ItemIds = [NtIds.Suture],
            Formula = SkillFormula.Linear, RequiredSkill = 30, Benefit = 0.7f, FailureHarm = 0.2f, ApplySeconds = 3, RedoseSeconds = RedoseSeconds,
            RequiredAfflictionIds = [NtIds.SuturedWound, NtIds.InternalDamage, .. OpenWounds], UsesProfileHandler = true,
            Blocker = ctx => OpenWounds.All(w => ctx.Patient.Get(w, ctx.Site) <= OpenWoundMin) ? "no open wound" : null,
            Evidence = e => e.After.Get(NtIds.SuturedWound, e.Site) > 0 && e.Before.Get(NtIds.SuturedWound, e.Site) <= 0 ? ExecutionSignal.Triggered
                : Rise(e, NtIds.InternalDamage) >= DamageRise ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
        new()
        {
            // XML only in NT: no mod handler; the failure is infarction (high damage).
            Id = "antibiotic_glue", Treats = ["limb_bleeding"], ItemIds = [NtIds.AntiBleeding3],
            Formula = SkillFormula.VanillaXml, RequiredSkill = 55, Benefit = 0.75f, FailureHarm = 0.9f, ApplySeconds = 2, RedoseSeconds = RedoseSeconds,
            RequiredAfflictionIds = [],
            Evidence = e => e.ItemConsumed ? ExecutionSignal.Triggered : ExecutionSignal.None,
        },
    ];

    private static InterventionDef Bandage(string id, string item, float requiredSkill, float benefit) => new()
    {
        Id = id, Treats = ["limb_bleeding"], ItemIds = [item],
        Formula = SkillFormula.Linear, RequiredSkill = requiredSkill, Benefit = benefit, FailureHarm = 0.05f, ApplySeconds = 2, RedoseSeconds = RedoseSeconds,
        RequiredAfflictionIds = [NtIds.Bandaged], UsesProfileHandler = true,
        Evidence = e => Rise(e, NtIds.Bandaged) >= BandagedRise ? ExecutionSignal.Triggered : ExecutionSignal.None,
    };

    private static float Rise(EvidenceInput e, string afflictionId) => e.After.Get(afflictionId, e.Site) - e.Before.Get(afflictionId, e.Site);
}
