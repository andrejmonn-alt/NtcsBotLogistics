namespace NtcsBotAi.Core;

/// <summary>
/// Immutable reading of a patient at one instant. A missing reading is 0.
/// Repeated readings of the same (affliction, site) pair keep the largest.
/// </summary>
public sealed class PatientSnapshot(int patientId, double time, Vitals vitals, IEnumerable<AfflictionReading> readings, BloodGroup? bloodGroup = null)
{
    private readonly Dictionary<(string Id, BodySite Site), float> strengths = Index(readings);

    public int PatientId { get; } = patientId;

    /// <summary>Instant of the reading, in game seconds.</summary>
    public double Time { get; } = time;

    public Vitals Vitals { get; } = vitals;

    /// <summary>Filled in by whoever builds the snapshot, through the profile's mapping; <c>null</c> = unknown.</summary>
    public BloodGroup? BloodGroup { get; } = bloodGroup;

    public float Get(string id, BodySite site) => strengths.GetValueOrDefault((id, site));

    /// <summary>All readings (one per affliction and site), for diagnostics.</summary>
    public IEnumerable<AfflictionReading> Readings => strengths.Select(kv => new AfflictionReading(kv.Key.Id, kv.Key.Site, kv.Value));

    /// <summary>Strength on the whole body (<see cref="BodySite.Body"/>).</summary>
    public float Body(string id) => Get(id, BodySite.Body);

    /// <summary>Largest strength of the affliction at any site; 0 if absent.</summary>
    public float Max(string id)
    {
        var max = 0f;
        foreach (var ((key, _), strength) in strengths)
            if (key == id && strength > max) max = strength;
        return max;
    }

    /// <summary>Sites where the affliction has at least <paramref name="min"/>, in <see cref="BodySite"/> order.</summary>
    public IEnumerable<BodySite> SitesWith(string id, float min = 0.01f) =>
        Enum.GetValues<BodySite>().Where(site => Get(id, site) >= min);

    private static Dictionary<(string, BodySite), float> Index(IEnumerable<AfflictionReading> readings)
    {
        var index = new Dictionary<(string, BodySite), float>();
        foreach (var r in readings)
            index[(r.Id, r.Site)] = Math.Max(r.Strength, index.GetValueOrDefault((r.Id, r.Site)));
        return index;
    }
}
