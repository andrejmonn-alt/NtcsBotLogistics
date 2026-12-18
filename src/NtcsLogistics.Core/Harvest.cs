namespace NtcsLogistics.Core;

/// <summary>One part of a body the medic can take (Neurotrauma): the item it is worth, how it is taken, what damages it.</summary>
/// <param name="ItemId">The item whose price it is worth (hearttransplant…).</param>
/// <param name="Count">How many of that item (two kidneys).</param>
/// <param name="RemovedAffliction">Affliction that marks it taken (heartremoved…); null for a limb.</param>
/// <param name="DamageAffliction">Affliction whose strength (0–100) lowers its worth (heartdamage…); null for a limb.</param>
/// <param name="Limb">For a limb: which one (LeftArm, RightArm, LeftLeg, RightLeg), amputated.</param>
public sealed record BodyPart(string ItemId, int Count, string? RemovedAffliction, string? DamageAffliction, string? Limb);

/// <summary>How a body is valued and how the money is shared.</summary>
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

    public enum Mode
    {
        /// <summary>Highest measure (murder, debt): a third each to the bank, the fund and the victims; the rest to the bank. Paid at once.</summary>
        Sentence,
        /// <summary>Gave himself to medicine: half to the donor (paid 10% of the value per round), the other half shared by the fund and the bank.</summary>
        Voluntary,
    }

    /// <summary>A share of the money.</summary>
    public sealed record Shares(int Bank, int Fund, int Person);

    /// <summary>
    /// Splits a body's value. <c>Person</c> is the victims' third (sentence) or the donor's half (voluntary).
    /// Whatever rounding leaves over goes to the bank, so the shares always add up to <paramref name="value"/>.
    /// </summary>
    public static Shares Split(int value, Mode mode)
    {
        if (value <= 0) return new Shares(0, 0, 0);
        if (mode == Mode.Sentence)
        {
            var third = (int)Math.Floor(value * 0.33);
            return new Shares(value - 2 * third, third, third);
        }
        var person = value / 2;
        var fund = (value - person) / 2;
        return new Shares(value - person - fund, fund, person);
    }

    /// <summary>Voluntary donors wait this many rounds before they may give themselves again.</summary>
    public const int DonationCooldownRounds = 10;

    /// <summary>Of the body's value, paid to the donor each round.</summary>
    public const double InstallmentShare = 0.10;

    /// <summary>This round's payment to a donor: 10% of the body's value, but no more than is left.</summary>
    public static int Installment(int bodyValue, int left) =>
        Math.Max(0, Math.Min(left, (int)Math.Round(bodyValue * InstallmentShare)));

    /// <summary>Unpaid fines above this make the medic pass the highest measure.</summary>
    public const int DebtLimit = 2000;

    /// <summary>A crewmate dying within this many seconds of being hurt by another counts as murdered by him.</summary>
    public const float MurderWindowSeconds = 60;
}
