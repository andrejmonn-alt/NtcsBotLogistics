namespace NtcsBotAi.Core;

/// <summary>Body site of a reading or intervention. <see cref="Body"/> is the whole body, not a limb.</summary>
public enum BodySite { Head, Torso, LeftArm, RightArm, LeftLeg, RightLeg, Body }

public static class BodySiteExtensions
{
    /// <summary>Arms and legs: where a tourniquet fits.</summary>
    public static bool IsExtremity(this BodySite site) => site is BodySite.LeftArm or BodySite.RightArm or BodySite.LeftLeg or BodySite.RightLeg;

    /// <summary>Any physical limb (everything except the whole body).</summary>
    public static bool IsLimb(this BodySite site) => site != BodySite.Body;
}
