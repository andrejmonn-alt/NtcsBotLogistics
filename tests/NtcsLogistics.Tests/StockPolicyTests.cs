using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class StockPolicyTests
{
    // Saline (antibloodloss1) → Ringer's solution; morphine → fentanyl (antidama2). Simplified recipes for the logic.
    private static readonly Recipe Ringer = new("ringerssolution", 1, Station.MedicalFabricator,
        [new Ingredient("antibloodloss1", 1), new Ingredient("potassium", 1)], new Dictionary<string, int>(), 15);
    private static readonly Recipe Fentanyl = new("antidama2", 1, Station.MedicalFabricator,
        [new Ingredient("antidama1", 2)], new Dictionary<string, int>(), 15);
    private static readonly SalvageSource Bladder = new("swimbladder", [new("stabilozine", 2), new("antibloodloss1", 3)]);

    private static StockPolicy Policy() => StockPolicy.Build(
        ["antibloodloss1", "ringerssolution", "antidama1", "antidama2"],
        new Dictionary<string, int> { ["antidama1"] = 10 },
        ["stabilozine"],
        ["swimbladder"]);

    private static RecipeBook Book() => new([Ringer, Fentanyl]);

    [Fact]
    public void Every_medicine_gets_at_least_three_and_explicit_ones_keep_theirs()
    {
        var policy = Policy();

        Assert.Equal(3, policy.Minimum("ringerssolution"));
        Assert.Equal(10, policy.Minimum("antidama1"));
        Assert.Equal(20, policy.Cap("antidama1"));
        Assert.Equal(6, policy.Cap("ringerssolution"));
    }

    [Fact]
    public void Morphine_below_its_minimum_is_not_turned_into_fentanyl()
    {
        var job = SurplusJobs.Next(Policy(), Book(), new SalvageBook([]), Nt.StockOf(("antidama1", 10), ("antidama2", 0)));

        Assert.Null(job);
    }

    [Fact]
    public void Morphine_above_its_minimum_can_become_fentanyl()
    {
        var job = Assert.IsType<CraftJob>(SurplusJobs.Next(Policy(), Book(), new SalvageBook([]), Nt.StockOf(("antidama1", 14))));

        Assert.Equal("antidama2", job.Recipe.OutputId);
        Assert.Equal(2, job.Runs); // 4 spare morphine, 2 per run
    }

    [Fact]
    public void Surplus_saline_becomes_ringer_up_to_the_cap()
    {
        // Saline 10 (min 3 → 7 spare), Ringer 4 (cap 6) → 2 runs.
        var stock = Nt.StockOf(("antibloodloss1", 10), ("potassium", 20), ("ringerssolution", 4), ("antidama1", 10), ("antidama2", 6));

        var job = Assert.IsType<CraftJob>(SurplusJobs.Next(Policy(), Book(), new SalvageBook([]), stock));

        Assert.Equal("ringerssolution", job.Recipe.OutputId);
        Assert.Equal(2, job.Runs);
    }

    [Fact]
    public void Swim_bladders_are_always_taken_apart_first()
    {
        var stock = Nt.StockOf(("swimbladder", 2), ("antibloodloss1", 10), ("potassium", 5));

        var job = Assert.IsType<SalvageJob>(SurplusJobs.Next(Policy(), Book(), new SalvageBook([Bladder]), stock));

        Assert.Equal(2, job.Count);
        Assert.Null(SurplusJobs.Next(Policy(), new RecipeBook([]), new SalvageBook([Bladder]), stock, canSalvage: false));
    }

    [Fact]
    public void Deficit_planning_does_not_eat_another_medicine_below_its_minimum()
    {
        // Fentanyl 0/3 needs morphine, but morphine is at its minimum (10): the plan must not take it.
        var policy = Policy();
        var stock = Nt.StockOf(("antidama1", 10));
        var lines = StockReport.Build(policy.Norms, stock);

        var plan = new Planner(Book()).PlanShortages(lines, policy.Spare(stock)).Single(p => p.ItemId == "antidama2");

        Assert.False(plan.Complete);
    }
}
