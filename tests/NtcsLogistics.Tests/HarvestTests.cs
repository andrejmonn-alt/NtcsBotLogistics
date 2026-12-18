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

        Assert.Equal(8000, Harvest.Parts.Sum(p => Harvest.Worth(prices[p.ItemId], p.Count, 0)));
    }

    [Fact]
    public void Damaged_organ_is_worth_less()
    {
        Assert.Equal(700, Harvest.Worth(1000, 1, 30));
        Assert.Equal(0, Harvest.Worth(1000, 1, 100));
    }

    [Fact]
    public void A_payment_is_half_to_the_donor_and_a_quarter_each()
    {
        var shares = Harvest.Split(241);

        Assert.Equal(120, shares.Donor);
        Assert.Equal(60, shares.Fund);
        Assert.Equal(61, shares.Bank);
    }

    [Fact]
    public void Ten_rounds_of_ten_percent_pay_out_the_whole_value()
    {
        var left = 2405;
        var rounds = 0;
        while (left > 0)
        {
            left -= Harvest.Installment(2405, left);
            rounds++;
        }
        Assert.Equal(10, rounds);
    }
}
