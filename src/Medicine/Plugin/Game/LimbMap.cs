using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Converts between game limbs and the Core's body sites.</summary>
internal static class LimbMap
{
    /// <summary>Hands and forearms count as the arm; thighs and feet, as the leg; jaw, as the head.</summary>
    internal static BodySite ToSite(LimbType type) => type switch
    {
        LimbType.Head or LimbType.Jaw => BodySite.Head,
        LimbType.LeftArm or LimbType.LeftForearm or LimbType.LeftHand => BodySite.LeftArm,
        LimbType.RightArm or LimbType.RightForearm or LimbType.RightHand => BodySite.RightArm,
        LimbType.LeftLeg or LimbType.LeftThigh or LimbType.LeftFoot => BodySite.LeftLeg,
        LimbType.RightLeg or LimbType.RightThigh or LimbType.RightFoot => BodySite.RightLeg,
        _ => BodySite.Torso,
    };

    /// <summary>
    /// The limb the game's health interface passes when treating the site: the first of the same health region, severed or not
    /// (the thigh, for the leg); for the whole body, the torso. The game's <c>GetLimb</c> skips a severed limb, and the explosion tears the leg off
    /// below the knee: the bot passed null and NT's handler failed without applying anything.
    /// </summary>
    internal static Limb? FindLimb(Character character, BodySite site)
    {
        var ragdoll = character.AnimController;
        var region = ragdoll.GetLimb(site switch
        {
            BodySite.Head => LimbType.Head,
            BodySite.LeftArm => LimbType.LeftArm,
            BodySite.RightArm => LimbType.RightArm,
            BodySite.LeftLeg => LimbType.LeftLeg,
            BodySite.RightLeg => LimbType.RightLeg,
            _ => LimbType.Torso,
        }, excludeSevered: false);
        return region is null ? null : ragdoll.Limbs.FirstOrDefault(l => l.HealthIndex == region.HealthIndex);
    }
}
