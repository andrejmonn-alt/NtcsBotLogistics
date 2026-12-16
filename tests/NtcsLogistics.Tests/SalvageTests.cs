using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

/// <summary>Deconstruction sources from the game's files (Content/Items/Materials, Dec 2026).</summary>
public class SalvageTests
{
    private static readonly SalvageSource FiberPlant = new("fiberplant", [new("organicfiber", 3)]);
    private static readonly SalvageSource Poppy = new("aquaticpoppy", [new("opium", 3)]);
    private static readonly SalvageSource Cryolite = new("cryolite", [new("sodium", 2)]);
    private static readonly SalvageSource Sylvite = new("sylvite", [new("sodium", 1), new("potassium", 2)]);

    private static Planner WithSalvage(params SalvageSource[] sources) => new(Nt.Book(), salvage: new SalvageBook(sources));

    [Fact]
    public void Raw_material_comes_from_deconstructing_a_plant()
    {
        // 6 tourniquets → 3 runs → 3 organic fiber → one fiber plant gives 3.
        var plan = WithSalvage(FiberPlant).Plan("tourniquet", 6, Nt.StockOf(("fiberplant", 2)));

        Assert.True(plan.Complete);
        var salvage = Assert.IsType<SalvageStep>(plan.Steps[0]);
        Assert.Equal("fiberplant", salvage.Source.InputId);
        Assert.Equal(1, salvage.Count);
        Assert.IsType<CraftStep>(plan.Steps[1]);
    }

    [Fact]
    public void Morphine_chain_goes_through_the_poppy()
    {
        // 2 morphine → 4 opium → two poppies (3 each).
        var plan = WithSalvage(Poppy).Plan("antidama1", 2, Nt.StockOf(("aquaticpoppy", 5)));

        Assert.True(plan.Complete);
        Assert.Equal(2, Assert.IsType<SalvageStep>(plan.Steps[0]).Count);
    }

    [Fact]
    public void Not_enough_sources_leaves_the_rest_missing()
    {
        var plan = WithSalvage(Poppy).Plan("antidama1", 2, Nt.StockOf(("aquaticpoppy", 1)));

        Assert.False(plan.Complete);
        Assert.Equal(1, Assert.IsType<MissingStep>(plan.Steps[1]).Amount);
    }

    [Fact]
    public void Richest_source_is_used_first_and_by_products_are_kept()
    {
        // Need 2 sodium: cryolite gives 2 per unit, sylvite 1 → one cryolite, sylvite untouched.
        var planner = new Planner(new RecipeBook([]), salvage: new SalvageBook([Sylvite, Cryolite]));

        var plan = planner.Plan("sodium", 2, Nt.StockOf(("cryolite", 1), ("sylvite", 1)));

        Assert.Equal("cryolite", Assert.IsType<SalvageStep>(Assert.Single(plan.Steps)).Source.InputId);
    }

    [Fact]
    public void Shared_stock_is_not_counted_twice_across_plans()
    {
        // One fiber: enough for 2 tourniquets OR 2 bandages, not both.
        var plans = new Planner(Nt.Book()).PlanAll([("tourniquet", 2), ("antibleeding1", 2)], Nt.StockOf(("organicfiber", 1)));

        Assert.True(plans[0].Complete);
        Assert.False(plans[1].Complete);
    }

    [Fact]
    public void Random_outputs_use_expected_amounts()
    {
        // Scrap: 2 random picks; iron has commonness 0.8 of 4.0 in total → 0.4 iron per scrap on average.
        var scrap = new SalvageSource("scrap", [new("iron", 0.4), new("copper", 0.4)]);
        var planner = new Planner(new RecipeBook([]), salvage: new SalvageBook([scrap]));

        var plan = planner.Plan("iron", 2, Nt.StockOf(("scrap", 10)));

        Assert.Equal(5, Assert.IsType<SalvageStep>(Assert.Single(plan.Steps)).Count);
    }
}

public class SalvageRulesTests
{
    [Fact]
    public void Fixed_block_gives_every_line()
    {
        // Cryolite: two sodium lines of 1.
        var outputs = SalvageRules.Expected([new("sodium", 1, 1), new("sodium", 1, 1)], chooseRandom: false, randomPicks: 1);

        Assert.Equal(2, new SalvageSource("cryolite", outputs).ExpectedOf("sodium"));
    }

    [Fact]
    public void Random_block_is_weighted_by_commonness()
    {
        // Scrap: 2 picks of 9 lines, total commonness 5.1; iron 0.8 → 2 × 0.8 / 5.1.
        var lines = new DeconstructLine[]
        {
            new("iron", 1, 0.8f), new("thorium", 1, 0.2f), new("steel", 1, 0.6f), new("aluminium", 1, 0.6f),
            new("titaniumaluminiumalloy", 1, 0.3f), new("copper", 1, 0.8f), new("rubber", 1, 0.5f), new("carbon", 1, 0.6f), new("lead", 1, 0.7f),
        };
        var source = new SalvageSource("scrap", SalvageRules.Expected(lines, chooseRandom: true, randomPicks: 2));

        Assert.Equal(2 * 0.8 / 5.1, source.ExpectedOf("iron"), 3);
    }

    [Fact]
    public void Plan_text_names_the_deconstructor()
    {
        var planner = new Planner(new RecipeBook([]), salvage: new SalvageBook([new SalvageSource("cryolite", [new("sodium", 2)])]));
        var plan = planner.Plan("sodium", 3, Nt.StockOf(("cryolite", 5)));

        Assert.Equal("разобрать в деконструкторе: cryolite ×2 → sodium ≈4", Assert.Single(PlanText.Steps(plan, id => id)));
    }

    [Fact]
    public void Whitelist_keeps_medical_items_out()
    {
        Assert.Contains("fiberplant", SalvageRules.DefaultInputs);
        Assert.DoesNotContain("antibleeding1", SalvageRules.DefaultInputs);
        Assert.DoesNotContain("steel", SalvageRules.DefaultInputs);
    }
}

public class ShortageTests
{
    [Fact]
    public void Units_already_there_are_not_counted_twice()
    {
        // In game: morphine 4/10, opium 4 → the plan must make 6 morphine (12 opium), not 2 from the 4 already counted.
        var stock = Nt.StockOf(("antidama1", 4), ("opium", 4));
        var lines = StockReport.Build(new StockNorms(new Dictionary<string, int> { ["antidama1"] = 10 }), stock);

        var plan = Assert.Single(new Planner(Nt.Book()).PlanShortages(lines, stock));

        Assert.Equal(6, plan.Wanted);
        Assert.Equal(6, plan.Steps.OfType<CraftStep>().Single().Produced);
        Assert.Equal(8, plan.Steps.OfType<MissingStep>().Single().Amount); // 12 opium needed, 4 on board
    }
}
