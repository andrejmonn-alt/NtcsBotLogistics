using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class TradeTests
{
    [Fact]
    public void Missing_items_are_summed_in_plan_order()
    {
        var plans = new Planner(Nt.Book()).PlanAll([("tourniquet", 4), ("antibleeding1", 2)], new Stock());

        var wanted = Trade.Wanted(plans);

        Assert.Equal("organicfiber", wanted[0].ItemId);
        Assert.Equal(3, wanted[0].Amount); // 2 for tourniquets + 1 for bandages
    }

    [Fact]
    public void Budget_of_100_is_never_exceeded()
    {
        var offers = new Dictionary<string, Offer> { ["antibiotics"] = new(45, 10), ["opium"] = new(30, 10) };

        var lines = Trade.Buy([("antibiotics", 3), ("opium", 5)], id => offers.GetValueOrDefault(id), Trade.DefaultBudget);

        Assert.Equal(2, lines[0].Amount);  // 90
        Assert.Single(lines);              // 10 left: no opium at 30
        Assert.True(lines.Sum(l => l.Total) <= 100);
    }

    [Fact]
    public void Not_sold_or_out_of_stock_is_skipped()
    {
        var lines = Trade.Buy([("x", 2), ("y", 2)], id => id == "y" ? new Offer(10, 1) : null, 100);

        Assert.Equal(("y", 1), (lines.Single().ItemId, lines.Single().Amount));
    }

    [Fact]
    public void Only_what_is_above_the_cap_is_sold()
    {
        var policy = StockPolicy.Build(["ringerssolution"], new Dictionary<string, int> { ["antidama1"] = 10 }, [], []);

        var excess = Trade.Excess(policy, Nt.StockOf(("antidama1", 25), ("ringerssolution", 6), ("opium", 50)));

        var line = Assert.Single(excess);
        Assert.Equal("antidama1", line.ItemId);
        Assert.Equal(5, line.Amount);
    }

    [Fact]
    public void Requested_items_come_first_at_least_one()
    {
        var plans = new Planner(Nt.Book()).PlanAll([("tourniquet", 4)], new Stock());

        var wanted = Trade.Wanted(plans, ["antibloodloss2"]);

        Assert.Equal(("antibloodloss2", 1), wanted[0]);
        Assert.Equal("organicfiber", wanted[1].ItemId);
    }

    [Fact]
    public void Sales_are_split_half_and_half()
    {
        Assert.Equal((50, 50), Trade.SplitSale(100));
        Assert.Equal((50, 51), Trade.SplitSale(101));
    }
}
