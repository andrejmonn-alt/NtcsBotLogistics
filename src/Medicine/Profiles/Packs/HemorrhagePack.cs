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
    /// <summary>Open wounds (all kinds together on one site) still worth a stitch.</summary>
    private const float OpenWoundFinding = 3;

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
        // NTCS Bot Logistics (Семинар медслужбы: «раны латать до 100%»): an open wound stays a finding until it is sewn shut, not only
        // while it bleeds — before, the suture stopped after the first stitch, once the bleeding fell under 2, and the wound stayed open.
        new("open_wound", Tier.O, Limbs, OpenWounds,
            (ctx, site) => OpenWounds.Sum(w => ctx.Patient.Get(w, site)) is var open && open >= OpenWoundFinding ? Math.Clamp(open / 200, 0.05f, 0.35f) : 0),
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
            Id = "suture", Treats = ["limb_bleeding", "open_wound"], ItemIds = [NtIds.Suture],
            Formula = SkillFormula.Linear, RequiredSkill = 30, Benefit = 0.7f, FailureHarm = 0.2f, ApplySeconds = 3, RedoseSeconds = RedoseSeconds,
            RequiredAfflictionIds = [NtIds.SuturedWound, NtIds.InternalDamage, .. OpenWounds], UsesProfileHandler = true,
            Blocker = ctx => OpenWounds.All(w => ctx.Patient.Get(w, ctx.Site) <= OpenWoundMin) ? "no open wound" : null,
            // Every stitch closes part of the wound: a second and third stitch on a site already sewn count as done too (before, only
            // the first one did, so the rest looked like failures and the medic gave up on the wound).
            Evidence = e => (e.After.Get(NtIds.SuturedWound, e.Site) > 0 && e.Before.Get(NtIds.SuturedWound, e.Site) <= 0)
                    || OpenWounds.Sum(w => e.Before.Get(w, e.Site) - e.After.Get(w, e.Site)) >= 1 ? ExecutionSignal.Triggered
                : Rise(e, NtIds.InternalDamage) >= DamageRise ? ExecutionSignal.Failed
                : ExecutionSignal.None,
        },
        new()
        {
            // XML only in NT: no mod handler; the failure is infarction (high damage).
            // NTCS Bot Logistics: also the fastest treatment of a third-degree burn (NT: «Антибиотический клей — самое быстрое лечение»;
            // its XML takes 15 burn an application at any degree, where the ointment works only up to 50).
            Id = "antibiotic_glue", Treats = ["limb_bleeding", "third_degree_burn"], ItemIds = [NtIds.AntiBleeding3],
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
