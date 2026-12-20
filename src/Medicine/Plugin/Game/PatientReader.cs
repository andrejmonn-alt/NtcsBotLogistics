using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Reads a game character into a Core <see cref="PatientSnapshot"/>.</summary>
internal static class PatientReader
{
    internal static PatientSnapshot Read(Character character, double now)
    {
        var health = character.CharacterHealth;
        var readings = new List<AfflictionReading>();
        BloodGroup? bloodGroup = null;
        foreach (var affliction in health.GetAllAfflictions())
        {
            var id = affliction.Identifier.Value;
            var limb = health.GetAfflictionLimb(affliction);
            readings.Add(new AfflictionReading(id, limb is null ? BodySite.Body : LimbMap.ToSite(limb.type), affliction.Strength));
            bloodGroup ??= Runtime.Profile?.BloodGroupOfAffliction(id);
        }
        var hull = character.CurrentHull;
        var vitals = new Vitals(!character.IsDead, !character.IsUnconscious, character.Oxygen, OutsideSub: hull is null,
            InUnsafeHull: SecureStep.UnsafeHere(character),
            RecentlyIncapacitated: Runtime.Round?.RecentlyIncapacitated(character, now) ?? character.IsIncapacitated,
            SuitWithoutAir: SecureStep.SuitWithoutOxygen(character) is not null);
        return new PatientSnapshot(character.ID, now, vitals, readings, bloodGroup);
    }
}
