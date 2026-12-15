using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class PlannerTests
{
    [Fact]
    public void Stock_on_hand_is_used_first_and_nothing_is_crafted()
    {
        var plan = new Planner(Nt.Book()).Plan("tourniquet", 3, Nt.StockOf(("tourniquet", 5)));

        Assert.Empty(plan.Steps);
        Assert.True(plan.Complete);
    }

    [Fact]
    public void Missing_tourniquets_are_crafted_from_organic_fiber()
    {
        // 3 needed, recipe gives 2 per run → 2 runs, 2 fiber.
        var plan = new Planner(Nt.Book()).Plan("tourniquet", 3, Nt.StockOf(("organicfiber", 5)));

        var craft = Assert.IsType<CraftStep>(Assert.Single(plan.Steps));
        Assert.Equal("tourniquet", craft.Recipe.OutputId);
        Assert.Equal(2, craft.Runs);
        Assert.True(plan.Complete);
    }

    [Fact]
    public void Partial_stock_is_topped_up_by_crafting_only_the_difference()
    {
        // 1 on hand, 5 wanted → 4 missing → 2 runs.
        var plan = new Planner(Nt.Book()).Plan("tourniquet", 5, Nt.StockOf(("tourniquet", 1), ("organicfiber", 9)));

        Assert.Equal(2, Assert.IsType<CraftStep>(Assert.Single(plan.Steps)).Runs);
    }

    [Fact]
    public void One_suture_run_makes_sixteen()
    {
        var plan = new Planner(Nt.Book()).Plan("suture", 3, Nt.StockOf(("aluminium", 1), ("organicfiber", 2)));

        var craft = Assert.IsType<CraftStep>(Assert.Single(plan.Steps));
        Assert.Equal(1, craft.Runs);
        Assert.Equal(16, craft.Produced);
    }

    [Fact]
    public void Ingredient_with_no_recipe_and_no_stock_is_reported_missing()
    {
        // Morphine needs 2 opium per run; opium is bought, not crafted, in Neurotrauma CS.
        var plan = new Planner(Nt.Book()).Plan("antidama1", 2, new Stock());

        Assert.False(plan.Complete);
        var missing = Assert.IsType<MissingStep>(plan.Steps[0]);
        Assert.Equal("opium", missing.ItemId);
        Assert.Equal(4, missing.Amount);
        Assert.IsType<CraftStep>(plan.Steps[^1]);
    }

    [Fact]
    public void Only_the_missing_part_of_an_ingredient_is_reported()
    {
        var plan = new Planner(Nt.Book()).Plan("antidama1", 2, Nt.StockOf(("opium", 3)));

        Assert.Equal(1, Assert.IsType<MissingStep>(plan.Steps[0]).Amount);
    }

    [Fact]
    public void Recipes_the_bot_may_not_use_are_skipped()
    {
        // e.g. skill rule: forbid recipes above medical 50 → mannitol (80) is missing, not crafted.
        var planner = new Planner(Nt.Book(), canUse: r => r.RequiredSkills.GetValueOrDefault("medical") <= 50);
        var stock = Nt.StockOf(("adrenaline", 1), ("ethanol", 1), ("liquidoxygenite", 1), ("stabilozine", 1));

        var plan = planner.Plan("mannitol", 1, stock);

        var missing = Assert.IsType<MissingStep>(Assert.Single(plan.Steps));
        Assert.Equal("mannitol", missing.ItemId);
    }

    [Fact]
    public void Planning_never_changes_the_real_stock()
    {
        // Each plan works on its own copy; the real stock changes only when the bot actually takes items.
        var stock = Nt.StockOf(("organicfiber", 1));
        var planner = new Planner(Nt.Book());

        var first = planner.Plan("tourniquet", 2, stock);
        var second = planner.Plan("antibleeding1", 2, stock);

        Assert.True(first.Complete);
        Assert.True(second.Complete);
        Assert.Equal(1, stock.Count("organicfiber"));
    }

    [Fact]
    public void Recipe_loop_does_not_hang()
    {
        var book = new RecipeBook([
            new Recipe("a", 1, Station.Fabricator, [new Ingredient("b", 1)], new Dictionary<string, int>(), 1),
            new Recipe("b", 1, Station.Fabricator, [new Ingredient("a", 1)], new Dictionary<string, int>(), 1),
        ]);

        var plan = new Planner(book).Plan("a", 1, new Stock());

        Assert.False(plan.Complete);
        Assert.Contains(plan.Steps, s => s is MissingStep { ItemId: "a" });
    }
}
