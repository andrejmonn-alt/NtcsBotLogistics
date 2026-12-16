using NtcsLogistics.Core;
using Xunit;

namespace NtcsLogistics.Tests;

public class PlanTextTests
{
    private static string Name(string id) => id switch
    {
        "tourniquet" => "Жгут",
        "organicfiber" => "Органическое волокно",
        "antidama1" => "Морфин",
        "opium" => "Опиум",
        _ => id,
    };

    [Fact]
    public void Craftable_plan_names_station_runs_and_inputs()
    {
        var plan = new Planner(Nt.Book()).Plan("tourniquet", 3, Nt.StockOf(("organicfiber", 5)));

        Assert.Equal("Жгут -3: можно сделать", PlanText.Header(plan, Name));
        Assert.Equal("сделать в медфабрикаторе: Жгут ×4 (2 раз) из: Органическое волокно ×2", Assert.Single(PlanText.Steps(plan, Name)));
    }

    [Fact]
    public void Missing_raw_material_is_reported()
    {
        var plan = new Planner(Nt.Book()).Plan("antidama1", 1, new Stock());

        Assert.Equal("Морфин -1: не хватает сырья", PlanText.Header(plan, Name));
        Assert.Contains("нет и не из чего сделать: Опиум ×2 — купить или найти", PlanText.Steps(plan, Name));
    }

    [Fact]
    public void Alternative_ingredient_with_stock_is_used()
    {
        // A recipe that accepts either "steel" or "iron": only iron is on board → iron is used, nothing is missing.
        var book = new RecipeBook([
            new Recipe("plate", 1, Station.Fabricator, [new Ingredient("steel", 2) { Alternatives = ["iron"] }],
                new Dictionary<string, int>(), 5),
        ]);

        var plan = new Planner(book).Plan("plate", 1, Nt.StockOf(("iron", 3)));

        Assert.True(plan.Complete);
    }
}
