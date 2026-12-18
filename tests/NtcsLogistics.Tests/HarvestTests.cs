using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class HarvestTests
{
    [Fact]
    public void Healthy_body_at_base_prices_is_about_8000()
    {
        var prices = new Dictionary<string, int>
        {
            ["hearttransplant"] = 4000, ["lungtransplant"] = 2000, ["livertransplant"] = 1000, ["kidneytransplant"] = 400,
            ["larm"] = 50, ["rarm"] = 50, ["lleg"] = 50, ["rleg"] = 50,
        };

        var total = Harvest.Parts.Sum(p => Harvest.Worth(prices[p.ItemId], p.Count, 0));

        Assert.Equal(8000, total);
    }

    [Fact]
    public void Damaged_organ_is_worth_less()
    {
        Assert.Equal(700, Harvest.Worth(1000, 1, 30));
        Assert.Equal(0, Harvest.Worth(1000, 1, 100));
    }

    [Fact]
    public void Sentence_splits_in_thirds_and_rest_to_bank()
    {
        var shares = Harvest.Split(8000, Harvest.Mode.Sentence);

        Assert.Equal(2640, shares.Fund);
        Assert.Equal(2640, shares.Person);
        Assert.Equal(2720, shares.Bank); // 2640 + the 80 left over
    }

    [Fact]
    public void Voluntary_gives_half_to_the_donor_and_a_quarter_each()
    {
        var shares = Harvest.Split(2401, Harvest.Mode.Voluntary);

        Assert.Equal(1200, shares.Person);
        Assert.Equal(600, shares.Fund);
        Assert.Equal(601, shares.Bank);
        Assert.Equal(2401, shares.Bank + shares.Fund + shares.Person);
    }

    [Fact]
    public void Donor_is_paid_ten_percent_a_round_until_his_half_is_paid()
    {
        var left = 1200;
        var rounds = 0;
        while (left > 0)
        {
            left -= Harvest.Installment(2400, left);
            rounds++;
        }
        Assert.Equal(5, rounds);
    }
}
