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
        // NTCS Bot Logistics: a limb torn or cut off. NT's amputation mark breaks the limb and clears itself, so the snapshot gets a
        // synthetic reading of its own for each severed arm or leg (the limb replacement surgery reads it).
        foreach (var site in character.AnimController.Limbs.Where(l => l.IsSevered).Select(l => LimbMap.ToSite(l.type))
                     .Where(s => s is BodySite.LeftArm or BodySite.RightArm or BodySite.LeftLeg or BodySite.RightLeg).Distinct())
            readings.Add(new AfflictionReading(NtcsBotAi.Profiles.Neurotrauma.NtIds.Severed, site, 100));
        var hull = character.CurrentHull;
        var vitals = new Vitals(!character.IsDead, !character.IsUnconscious, character.Oxygen, OutsideSub: hull is null,
            InUnsafeHull: SecureStep.UnsafeHere(character),
            RecentlyIncapacitated: Runtime.Round?.RecentlyIncapacitated(character, now) ?? character.IsIncapacitated,
            SuitWithoutAir: SecureStep.SuitWithoutOxygen(character) is not null);
        return new PatientSnapshot(character.ID, now, vitals, readings, bloodGroup);
    }
}
