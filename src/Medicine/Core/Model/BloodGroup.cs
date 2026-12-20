namespace NtcsBotAi.Core;

/// <summary>ABO/Rh blood type. Mapping the mod's IDs to the group is the profile's job.</summary>
public enum BloodGroup { ONeg, OPos, ANeg, APos, BNeg, BPos, ABNeg, ABPos }

/// <summary>Transfusion compatibility of packed red blood cells.</summary>
public static class Blood
{
    [Flags]
    private enum Antigen { None = 0, A = 1, B = 2, Rh = 4 }

    /// <summary>True if every antigen of the donor also exists in the recipient.</summary>
    public static bool CanReceive(BloodGroup recipient, BloodGroup donor) => (Antigens(donor) & ~Antigens(recipient)) == 0;

    private static Antigen Antigens(BloodGroup group) => group switch
    {
        BloodGroup.ONeg => Antigen.None,
        BloodGroup.OPos => Antigen.Rh,
        BloodGroup.ANeg => Antigen.A,
        BloodGroup.APos => Antigen.A | Antigen.Rh,
        BloodGroup.BNeg => Antigen.B,
        BloodGroup.BPos => Antigen.B | Antigen.Rh,
        BloodGroup.ABNeg => Antigen.A | Antigen.B,
        BloodGroup.ABPos => Antigen.A | Antigen.B | Antigen.Rh,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
    };
}
