using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>Neurotrauma CS 2.1.0h1 profile: protocol packs, blood types and contamination.</summary>
public sealed class NeurotraumaProfile : IMedicalProfile
{
    private static readonly Dictionary<string, BloodGroup> GroupByName = new()
    {
        ["o_negative"] = BloodGroup.ONeg, ["o_positive"] = BloodGroup.OPos,
        ["a_negative"] = BloodGroup.ANeg, ["a_positive"] = BloodGroup.APos,
        ["b_negative"] = BloodGroup.BNeg, ["b_positive"] = BloodGroup.BPos,
        ["ab_negative"] = BloodGroup.ABNeg, ["ab_positive"] = BloodGroup.ABPos,
    };

    public string Id => "neurotrauma";
    public string ContentPackageName => "Neurotrauma CS";
    public string WorkshopId => "3744761298";
    public IReadOnlyList<string> SupportedVersions { get; } = ["2.1.0h1"];
    public IReadOnlyList<IProtocolPack> Packs { get; } = [new HemorrhagePack(), new CirculationPack(), new AirwayPack(), new OperationalPack(), new MaintenancePack(), new ToxicologyPack(), new SurgeryPack(), new ConservationPack(), new RkkfPack(), new ThermalPack(), new HematologyPack(), new ChronicPack()];
    public string ArrestConditionId => NtIds.ArrestCondition;

    public ISurgeryProfile Surgery { get; } = new NtSurgeryProfile();

    /// <summary>The blood type is a hidden affliction named after the group (e.g. <c>o_negative</c>).</summary>
    public BloodGroup? BloodGroupOfAffliction(string afflictionId) => GroupByName.TryGetValue(afflictionId, out var group) ? group : null;

    /// <summary><c>antibloodloss2</c> is O−; the other packs follow <c>bloodpack{group}_{rh}</c>.</summary>
    public BloodGroup? BloodGroupOfItem(string itemId) =>
        itemId == NtIds.AntiBloodLoss2 ? BloodGroup.ONeg
        : itemId.StartsWith(NtIds.BloodPackPrefix, StringComparison.Ordinal) ? BloodGroupOfAffliction(itemId[NtIds.BloodPackPrefix.Length..])
        : HematologyPack.GroupName(itemId) is { } group ? BloodGroupOfAffliction(group)
        : null;

    /// <summary>Neurological damage at which NT kills.</summary>
    private const float BrainDeath = 200;

    /// <summary>Below this the neurological damage barely rises: no death clock.</summary>
    private const float MinNeuroRate = 0.05f;

    /// <summary>Hypoxemia from which reversing the cause counts as volume work (blood, saline).</summary>
    private const float HypoxemiaForVolume = 50;

    /// <summary>Reversing a cardiac arrest: CPR, adrenaline and defibrillator with 20 to 40% per shock (5 s between shocks).</summary>
    private const float ArrestReversalSeconds = 40;

    /// <summary>Reversing a respiratory arrest: ventilate with the BVM.</summary>
    private const float ApneaReversalSeconds = 10;

    /// <summary>Reversing hypoxemia caused by low volume or pressure: blood or saline.</summary>
    private const float VolumeReversalSeconds = 20;

    /// <summary>
    /// Prognosis without treatment (03 §2.6). NT kills through neurological damage (200), which rises hypoxemia/100 + shock/100 per
    /// second; with the heart or breathing stopped, hypoxemia goes to 100. The time to reverse
    /// is that of the slowest cause present.
    /// </summary>
    public Prognosis Prognose(PatientSnapshot snapshot)
    {
        var arrest = snapshot.Max(NtIds.CardiacArrest) > 0.1f;
        var apnea = snapshot.Max(NtIds.RespiratoryArrest) > 0.1f;
        var hypoxemia = arrest || apnea ? 100 : snapshot.Max(NtIds.Hypoxemia);
        var rate = hypoxemia / 100 + snapshot.Max(NtIds.TraumaticShock) / 100;
        var seconds = rate < MinNeuroRate ? float.PositiveInfinity : Math.Max(0, BrainDeath - snapshot.Max(NtIds.Neurotrauma)) / rate;
        var reversal = arrest ? ArrestReversalSeconds : apnea ? ApneaReversalSeconds : hypoxemia >= HypoxemiaForVolume ? VolumeReversalSeconds : 0;
        return new Prognosis(seconds, reversal);
    }

    /// <summary>
    /// Unconscious by NT: cardiac arrest, neurological damage &gt; 100, hypoxemia &gt; 80 or opioid overdose &gt; 60;
    /// or incapacitated by the base game.
    /// </summary>
    public bool Unconscious(PatientSnapshot snapshot) =>
        !snapshot.Vitals.Conscious || snapshot.Max(NtIds.CardiacArrest) > 0.1f || snapshot.Max(NtIds.Neurotrauma) > 100
        || snapshot.Max(NtIds.Hypoxemia) > 80 || snapshot.Max(NtIds.OpiateOverdose) > 60;

    /// <summary>In the stasis bag NT freezes almost all progression and forces arrest every cycle: there is nothing to treat until the patient is out of it.</summary>
    public bool Suspended(PatientSnapshot snapshot) => snapshot.Max(NtIds.Stasis) > 0;

    public bool IsContaminationTag(string tag) =>
        tag == "sepsis" || tag.StartsWith("acid:", StringComparison.Ordinal) || tag.StartsWith("alkal:", StringComparison.Ordinal);
}
