namespace NtcsLogistics.Core;

/// <summary>One part of a body the medic can take (Neurotrauma): the item it is worth, how it is taken, what damages it.</summary>
/// <param name="ItemId">The item whose price it is worth (hearttransplant…).</param>
/// <param name="Count">How many of that item (two kidneys).</param>
/// <param name="RemovedAffliction">Affliction that marks it taken (heartremoved…); null for a limb.</param>
/// <param name="DamageAffliction">Affliction whose strength (0–100) lowers its worth (heartdamage…); null for a limb.</param>
/// <param name="Limb">For a limb: which one (LeftArm, RightArm, LeftLeg, RightLeg), amputated.</param>
public sealed record BodyPart(string ItemId, int Count, string? RemovedAffliction, string? DamageAffliction, string? Limb);

/// <summary>
/// A crewmate who gives himself to medicine: how the body is valued and how the money is paid out. The money does not come from
/// anyone: each round, for ten rounds, 10% of the body's value appears and is shared by the donor, the fund and the bank.
/// </summary>
public static class Harvest
{
    public static readonly IReadOnlyList<BodyPart> Parts =
    [
        new("hearttransplant", 1, "heartremoved", "heartdamage", null),
        new("lungtransplant", 1, "lungremoved", "lungdamage", null),
        new("livertransplant", 1, "liverremoved", "liverdamage", null),
        new("kidneytransplant", 2, "kidneyremoved", "kidneydamage", null),
        new("larm", 1, null, null, "LeftArm"),
        new("rarm", 1, null, null, "RightArm"),
        new("lleg", 1, null, null, "LeftLeg"),
        new("rleg", 1, null, null, "RightLeg"),
    ];

    /// <summary>What stations pay for an item they buy, of its base price, by default (the game's StoreSellPriceModifier).</summary>
    public const double DefaultSellShare = 0.3;

    /// <summary>Worth of one part: its sale price × count × how healthy it is (100 damage = worthless).</summary>
    public static int Worth(int salePrice, int count, float damage) =>
        (int)Math.Round(salePrice * count * Math.Clamp(1 - damage / 100.0, 0, 1));

    /// <summary>A round's payment, shared.</summary>
    public sealed record Shares(int Bank, int Fund, int Donor);

    /// <summary>
    /// Shares a round's payment: half to the donor, a quarter each to the medical fund and the crew's bank.
    /// Whatever rounding leaves over goes to the bank, so the shares always add up to <paramref name="payment"/>.
    /// </summary>
    public static Shares Split(int payment)
    {
        if (payment <= 0) return new Shares(0, 0, 0);
        var donor = payment / 2;
        var fund = (payment - donor) / 2;
        return new Shares(payment - donor - fund, fund, donor);
    }

    /// <summary>Voluntary donors wait this many rounds before they may give themselves again.</summary>
    public const int DonationCooldownRounds = 10;

    /// <summary>Of the body's value, paid out each round (then shared by <see cref="Split"/>): ten rounds in all.</summary>
    public const double InstallmentShare = 0.10;

    /// <summary>This round's payment: 10% of the body's value, but no more than is left (the last one takes the remainder).</summary>
    public static int Installment(int bodyValue, int left)
    {
        if (left <= 0) return 0;
        var step = Math.Max(1, (int)Math.Round(bodyValue * InstallmentShare));
        // Less than a full step would be left over: pay it with this one, so it is ten payments, not eleven.
        return left - step < step ? left : step;
    }

}
