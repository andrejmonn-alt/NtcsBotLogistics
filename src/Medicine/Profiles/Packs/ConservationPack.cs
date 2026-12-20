using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Self-limiting findings under NT (ADR-0022, 03 §14): a small burn, a small foreign body, a bleed that is clotting, mild blood loss and an
/// isolated flare of pain heal on their own. Each rule holds the finding back only inside a safe envelope derived from NT's own rates
/// (Neurotrauma.dll, <c>NTAfflictionsToAdd</c>); outside it, or with a reading missing, the usual treatment runs. Every threshold has an entry
/// value and a looser stay value: the gap is the hysteresis.
/// </summary>
public sealed class ConservationPack : IProtocolPack
{
    // Common envelope. Low pressure feeds hypoxemia in NT; a missing immunity reading reads 0, so it never passes.
    private const float PressureEnter = 75, PressureStay = 70;
    private const float HypoxemiaEnter = 1, HypoxemiaStay = 2;
    private const float ImmunityEnter = 90, ImmunityStay = 80;

    // Infection of a limb in NT, per second: burn/100; lacerations, gunshot, explosion and foreign body /200; bites /150. Immunity clears
    // I/1000, so 0.1 at full immunity: the entry keeps the input at half of it, the stay at 80%.
    private const float InfectionEnter = 0.05f, InfectionStay = 0.08f;
    private const float InfectedEnter = 1, InfectedStay = 2;
    private const float DirtyDressing = 10;

    // Burn below 50 heals at (I/3000 + 0.12 with ointment) per second.
    private const float BurnEnter = 5, BurnStay = 8;
    private const float OintmentHealRate = 0.12f;

    // Foreign body below 15 comes out at 0.05 per second.
    private const float ForeignBodyEnter = 10, ForeignBodyStay = 12;
    private const float ForeignBodyRate = 0.05f;
    private const float TweezersSeconds = 3;

    // Bleeding falls by 0.1·c per second (c = 1 with an intact liver and no streptokinase) and adds blood loss bleeding/60 per second, so a
    // bleed b still costs b²/12 of blood loss before it stops.
    private const float BleedingEnter = 4, BleedingStay = 6;
    private const float PredictedLossEnter = 1, PredictedLossStay = 2;
    private const float BleedingBloodLossEnter = 10, BleedingBloodLossStay = 12;
    private const float RiseEnter = 0.05f, RiseStay = 0.5f;
    private const float ClotRate = 0.1f;
    private const float DressingSeconds = 2;

    // Blood loss: NT restores 0.4 every 4 s while nothing is lost.
    private const float BloodLossEnter = 25, BloodLossStay = 30;
    private const float StillBleedingEnter = 1, StillBleedingStay = 2;
    private const float BloodRegenRate = 0.1f;
    private const float TransfusionSeconds = 3;

    // Pain: NT sets severepain on a flare and it decays at once; repeated flares or a stun mean an ongoing cause. Players feel it on screen:
    // their window is longer.
    private const double PainWindow = 10, PlayerPainWindow = 30;
    private const float StunLimit = 2;

    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];

    private static readonly string[] EnvelopeIds = [NtIds.BloodPressure, NtIds.Hypoxemia, NtIds.Immunity, NtIds.Sepsis, NtIds.AfImmunosuppressant];

    private static readonly string[] InfectionIds =
        [NtIds.Burn, NtIds.Lacerations, NtIds.GunshotWound, NtIds.ExplosionDamage, NtIds.ForeignBody, NtIds.BiteWounds, NtIds.InfectedWound, NtIds.BandagedDirty];

    public string Id => "conservation";

    public IReadOnlyList<ConditionDef> Conditions => [];

    public IReadOnlyList<InterventionDef> Interventions => [];

    public IReadOnlyList<ObservationRule> Observations { get; } =
    [
        new()
        {
            ConditionId = "burn", PlayerNotice = "burn",
            RequiredAfflictionIds = [.. EnvelopeIds, .. InfectionIds],
            Check = (ctx, site) => Burn(ctx.Patient, site),
            Recovery = (ctx, site) => BurnRecovery(ctx.Patient, site),
        },
        new()
        {
            ConditionId = "foreign_body", PlayerNotice = "foreign_body",
            RequiredAfflictionIds = [.. EnvelopeIds, .. InfectionIds],
            Check = (ctx, site) => ForeignBody(ctx.Patient, site),
            Recovery = (ctx, site) => (ctx.Patient.Get(NtIds.ForeignBody, site) / ForeignBodyRate, TweezersSeconds),
        },
        new()
        {
            ConditionId = "limb_bleeding", PlayerNotice = "bleeding",
            RequiredAfflictionIds = [.. EnvelopeIds, NtIds.Bleeding, NtIds.BloodLoss, NtIds.LiverDamage, NtIds.AfStreptokinase, NtIds.InternalBleeding, NtIds.ArterialCut],
            Check = (ctx, _) => Bleeding(ctx),
            Recovery = (ctx, site) => (ctx.Patient.Get(NtIds.Bleeding, site) / ClotRate, DressingSeconds),
        },
        new()
        {
            ConditionId = "blood_loss", PlayerNotice = "blood_loss",
            RequiredAfflictionIds = [.. EnvelopeIds, NtIds.BloodLoss, NtIds.Bleeding, NtIds.InternalBleeding, NtIds.ArterialCut, NtIds.AfAdrenaline, NtIds.AfSaline, NtIds.AfRingers],
            Check = (ctx, _) => BloodLoss(ctx.Patient),
            Recovery = (ctx, _) => (ctx.Patient.Body(NtIds.BloodLoss) / BloodRegenRate, TransfusionSeconds),
        },
        new()
        {
            ConditionId = "severe_pain",
            RequiredAfflictionIds = [.. EnvelopeIds, NtIds.SeverePain, NtIds.Stun],
            TrackedEpisodes = [NtIds.SeverePain],
            Check = (ctx, _) => Pain(ctx),
        },
    ];

    private static ObservationVerdict Burn(PatientSnapshot p, BodySite site)
    {
        var burn = p.Get(NtIds.Burn, site);
        var input = InfectionInput(p, site);
        return ObservationVerdict.From($"burn {burn:0.#}, infection input {input:0.00}/s, heals on its own",
            Envelope(p, stay: false) ?? Infection(p, site, input, stay: false) ?? (burn > BurnEnter ? $"burn {burn:0.#}" : null),
            Envelope(p, stay: true) ?? Infection(p, site, input, stay: true) ?? (burn >= BurnStay ? $"burn {burn:0.#}" : null));
    }

    private static ObservationVerdict ForeignBody(PatientSnapshot p, BodySite site)
    {
        var body = p.Get(NtIds.ForeignBody, site);
        var input = InfectionInput(p, site);
        return ObservationVerdict.From($"foreign body {body:0.#}, comes out on its own",
            Envelope(p, stay: false) ?? Infection(p, site, input, stay: false) ?? (body > ForeignBodyEnter ? $"foreign body {body:0.#}" : null),
            Envelope(p, stay: true) ?? Infection(p, site, input, stay: true) ?? (body >= ForeignBodyStay ? $"foreign body {body:0.#}" : null));
    }

    /// <summary>All the bleeds together: either the whole patient is clotting or none of them is observed.</summary>
    private static ObservationVerdict Bleeding(ObservationContext ctx)
    {
        var p = ctx.Patient;
        var total = Limbs.Sum(s => p.Get(NtIds.Bleeding, s));
        var predicted = Limbs.Sum(s => p.Get(NtIds.Bleeding, s) is var b ? b * b : 0) / 12f;
        float? before = ctx.Previous is { } previous ? Limbs.Sum(s => previous.Get(NtIds.Bleeding, s)) : null;
        var lost = p.Body(NtIds.BloodLoss);
        string? Common(bool stay) => Envelope(p, stay)
            ?? (p.Max(NtIds.LiverDamage) > 0 ? "liver damage slows clotting"
                : p.Max(NtIds.AfStreptokinase) > 0 ? "streptokinase stops clotting"
                : p.Max(NtIds.InternalBleeding) > 0 ? "internal bleeding"
                : p.Max(NtIds.ArterialCut) > 0 ? "arterial cut"
                : null);
        return ObservationVerdict.From($"bleeding {total:0.#} and clotting, about {predicted:0.#} more blood loss",
            Common(stay: false)
                ?? (before is not { } b0 ? "no trend yet" : total > b0 + RiseEnter ? $"bleeding rising ({total:0.#})" : null)
                ?? (total > BleedingEnter ? $"bleeding {total:0.#}" : predicted > PredictedLossEnter ? $"would lose {predicted:0.#} more blood"
                    : lost > BleedingBloodLossEnter ? $"blood loss {lost:0}" : null),
            Common(stay: true)
                ?? (before is { } b1 && total > b1 + RiseStay ? $"bleeding rising ({total:0.#})" : null)
                ?? (total >= BleedingStay ? $"bleeding {total:0.#}" : predicted >= PredictedLossStay ? $"would lose {predicted:0.#} more blood"
                    : lost >= BleedingBloodLossStay ? $"blood loss {lost:0}" : null));
    }

    private static ObservationVerdict BloodLoss(PatientSnapshot p)
    {
        var lost = p.Body(NtIds.BloodLoss);
        var bleeding = Limbs.Sum(s => p.Get(NtIds.Bleeding, s));
        string? Common(bool stay) => Envelope(p, stay)
            ?? (p.Max(NtIds.InternalBleeding) > 0 ? "internal bleeding"
                : p.Max(NtIds.ArterialCut) > 0 ? "arterial cut"
                // Pressure held by a drug or fluid says nothing about the blood itself.
                : p.Max(NtIds.AfAdrenaline) > 0 || p.Max(NtIds.AfSaline) > 0 || p.Max(NtIds.AfRingers) > 0 ? "pressure held by drugs or fluids"
                : null);
        return ObservationVerdict.From($"blood loss {lost:0} with no bleeding, regenerates on its own",
            Common(stay: false) ?? (bleeding >= StillBleedingEnter ? $"still bleeding ({bleeding:0.#})" : lost > BloodLossEnter ? $"blood loss {lost:0}" : null),
            Common(stay: true) ?? (bleeding >= StillBleedingStay ? $"still bleeding ({bleeding:0.#})" : lost >= BloodLossStay ? $"blood loss {lost:0}" : null));
    }

    private static ObservationVerdict Pain(ObservationContext ctx)
    {
        var p = ctx.Patient;
        var window = ctx.IsPlayer ? PlayerPainWindow : PainWindow;
        var flares = ctx.Episodes(NtIds.SeverePain, window);
        var stun = p.Max(NtIds.Stun);
        string? Fail(bool stay) => Envelope(p, stay) ?? (flares > 1 ? $"{flares} flares of pain in {window:0} s" : stun >= StunLimit ? "stunned by pain" : null);
        return ObservationVerdict.From("an isolated flare of pain", Fail(stay: false), Fail(stay: true));
    }

    /// <summary>First failed check of the common envelope, or <c>null</c>.</summary>
    private static string? Envelope(PatientSnapshot p, bool stay)
    {
        if (!p.Vitals.Conscious || p.Vitals.RecentlyIncapacitated) return "patient incapacitated";
        if (!p.SitesWith(NtIds.BloodPressure).Any()) return "blood pressure unknown";
        var pressure = p.Body(NtIds.BloodPressure);
        if (pressure < (stay ? PressureStay : PressureEnter)) return $"blood pressure {pressure:0}";
        var hypoxemia = p.Max(NtIds.Hypoxemia);
        if (hypoxemia > (stay ? HypoxemiaStay : HypoxemiaEnter)) return $"hypoxemia {hypoxemia:0.#}";
        var immunity = p.Max(NtIds.Immunity);
        if (immunity < (stay ? ImmunityStay : ImmunityEnter)) return $"immunity {immunity:0}";
        if (p.Max(NtIds.Sepsis) > 0) return "sepsis";
        return p.Max(NtIds.AfImmunosuppressant) > 0 ? "immunosuppressant" : null;
    }

    private static string? Infection(PatientSnapshot p, BodySite site, float input, bool stay)
    {
        if (p.Get(NtIds.BandagedDirty, site) > DirtyDressing) return "dirty dressing";
        var infected = p.Get(NtIds.InfectedWound, site);
        if (stay ? infected >= InfectedStay : infected > InfectedEnter) return $"infection {infected:0.#}";
        return (stay ? input >= InfectionStay : input > InfectionEnter) ? $"infection input {input:0.00}/s" : null;
    }

    /// <summary>Infection the limb's wounds feed per second (NT, without the dirty-dressing extra, which disqualifies on its own).</summary>
    internal static float InfectionInput(PatientSnapshot p, BodySite site) =>
        p.Get(NtIds.Burn, site) / 100
        + (p.Get(NtIds.Lacerations, site) + p.Get(NtIds.GunshotWound, site) + p.Get(NtIds.ExplosionDamage, site) + p.Get(NtIds.ForeignBody, site)) / 200
        + p.Get(NtIds.BiteWounds, site) / 150;

    /// <summary>Seconds a burn takes to heal untreated (I/3000 per second) and with ointment (+0.12 per second).</summary>
    private static (float, float) BurnRecovery(PatientSnapshot p, BodySite site)
    {
        var burn = p.Get(NtIds.Burn, site);
        var immunity = Math.Max(p.Max(NtIds.Immunity), 1);
        return (burn * 3000 / immunity, burn / (immunity / 3000 + OintmentHealRate));
    }
}
