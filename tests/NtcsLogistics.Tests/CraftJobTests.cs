using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class CraftJobTests
{
    [Fact]
    public void Runs_are_cut_to_the_ingredients_on_board()
    {
        // Morphine 4/10 with 4 opium: plan wants 6 runs, only 2 can start now.
        var stock = Nt.StockOf(("antidama1", 4), ("opium", 4));
        var lines = StockReport.Build(new StockNorms(new Dictionary<string, int> { ["antidama1"] = 10 }), stock);
        var plans = new Planner(Nt.Book()).PlanShortages(lines, stock);

        var job = Assert.IsType<CraftJob>(BotJobs.FirstReady(plans, stock));

        Assert.Equal("antidama1", job.Recipe.OutputId);
        Assert.Equal(2, job.Runs);
    }

    [Fact]
    public void Nothing_ready_without_ingredients()
    {
        var plans = new Planner(Nt.Book()).PlanAll([("antidama1", 2)], new Stock());

        Assert.Null(BotJobs.FirstReady(plans, new Stock()));
    }

    [Fact]
    public void Missing_station_skips_the_job()
    {
        var stock = Nt.StockOf(("organicfiber", 3));
        var plans = new Planner(Nt.Book()).PlanAll([("tourniquet", 2)], stock);

        Assert.Null(BotJobs.FirstReady(plans, stock, r => r.Station != Station.MedicalFabricator));
    }

    [Fact]
    public void Deconstruction_comes_first_when_the_chain_starts_with_it()
    {
        // No opium, 3 poppies on board: first job is taking poppies apart.
        var poppy = new SalvageSource("aquaticpoppy", [new("opium", 3)]);
        var stock = Nt.StockOf(("aquaticpoppy", 3));
        var plans = new Planner(Nt.Book(), salvage: new SalvageBook([poppy])).PlanAll([("antidama1", 2)], stock);

        var job = Assert.IsType<SalvageJob>(BotJobs.FirstReady(plans, stock));

        Assert.Equal("aquaticpoppy", job.Source.InputId);
        Assert.Equal(2, job.Count);
        Assert.Null(BotJobs.FirstReady(plans, stock, canSalvage: false));
    }
}
