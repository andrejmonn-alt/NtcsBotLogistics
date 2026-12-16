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

        var job = CraftJobs.FirstReady(plans, stock);

        Assert.NotNull(job);
        Assert.Equal("antidama1", job.Recipe.OutputId);
        Assert.Equal(2, job.Runs);
    }

    [Fact]
    public void Nothing_ready_without_ingredients()
    {
        var plans = new Planner(Nt.Book()).PlanAll([("antidama1", 2)], new Stock());

        Assert.Null(CraftJobs.FirstReady(plans, new Stock()));
    }

    [Fact]
    public void Missing_station_skips_the_job()
    {
        var stock = Nt.StockOf(("organicfiber", 3));
        var plans = new Planner(Nt.Book()).PlanAll([("tourniquet", 2)], stock);

        Assert.Null(CraftJobs.FirstReady(plans, stock, r => r.Station != Station.MedicalFabricator));
    }
}
