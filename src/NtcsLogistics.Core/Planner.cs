namespace NtcsLogistics.Core;

/// <summary>One action in a supply plan.</summary>
public abstract record PlanStep;

/// <summary>Run <paramref name="Recipe"/> <paramref name="Runs"/> times. Ingredients are planned in earlier steps.</summary>
public sealed record CraftStep(Recipe Recipe, int Runs) : PlanStep
{
    public int Produced => Recipe.OutputAmount * Runs;
}

/// <summary>Nothing on board and no usable recipe: these units have to be bought or found elsewhere.</summary>
public sealed record MissingStep(string ItemId, int Amount) : PlanStep;

/// <summary>A plan for one target item: steps in the order they must be done.</summary>
public sealed record SupplyPlan(string ItemId, int Wanted, IReadOnlyList<PlanStep> Steps)
{
    /// <summary>True when the plan needs nothing from outside (no <see cref="MissingStep"/>).</summary>
    public bool Complete => Steps.All(s => s is not MissingStep);
}

/// <summary>
/// Turns "I need N of item X" into steps, working the recipe tree backwards
/// (e.g. morphine → opium → poppy). Stock already on hand is used first, then recipes, and whatever is left is reported missing.
/// Pure logic: the plan is computed against a copy of the stock, the real stock is never changed.
/// </summary>
public sealed class Planner
{
    /// <summary>How deep the recipe tree is followed. Guards against very long or broken chains.</summary>
    public const int MaxDepth = 8;

    private readonly RecipeBook recipes;
    private readonly Func<Recipe, bool> canUse;

    /// <param name="recipes">All recipes the planner may use.</param>
    /// <param name="canUse">Filter for recipes the bot is allowed to run (station present, skill rules). Null = all.</param>
    public Planner(RecipeBook recipes, Func<Recipe, bool>? canUse = null)
    {
        this.recipes = recipes;
        this.canUse = canUse ?? (_ => true);
    }

    public SupplyPlan Plan(string itemId, int wanted, Stock stock)
    {
        if (wanted < 0) throw new ArgumentOutOfRangeException(nameof(wanted));
        var steps = new List<PlanStep>();
        var working = stock.Clone();
        Need(itemId, wanted, working, steps, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        return new SupplyPlan(itemId, wanted, steps);
    }

    /// <summary>
    /// Which of the ingredient's options to use: the first with enough stock, else the one with the most stock,
    /// else the main item (the one a recipe chain is followed for).
    /// </summary>
    private static string Choose(Ingredient ingredient, int amount, Stock stock)
    {
        var options = ingredient.Options.ToList();
        return options.FirstOrDefault(o => stock.Count(o) >= amount)
            ?? options.Where(o => stock.Count(o) > 0).OrderByDescending(stock.Count).FirstOrDefault()
            ?? ingredient.ItemId;
    }

    /// <summary>Makes sure <paramref name="amount"/> units of <paramref name="itemId"/> are available in <paramref name="stock"/>, then takes them.</summary>
    private void Need(string itemId, int amount, Stock stock, List<PlanStep> steps, HashSet<string> path, int depth)
    {
        if (amount <= 0) return;

        var missing = amount - stock.Take(itemId, amount);
        if (missing == 0) return;

        var recipe = depth < MaxDepth && !path.Contains(itemId)
            ? recipes.For(itemId).FirstOrDefault(canUse)
            : null;

        if (recipe is null)
        {
            steps.Add(new MissingStep(itemId, missing));
            return;
        }

        var runs = (missing + recipe.OutputAmount - 1) / recipe.OutputAmount;
        path.Add(itemId);
        foreach (var ingredient in recipe.Ingredients)
            Need(Choose(ingredient, ingredient.Amount * runs, stock), ingredient.Amount * runs, stock, steps, path, depth + 1);
        path.Remove(itemId);

        steps.Add(new CraftStep(recipe, runs));

        // A run can make more than needed (16 sutures from one run): the surplus stays in stock for later needs.
        var surplus = recipe.OutputAmount * runs - missing;
        stock.Add(itemId, surplus);
    }
}
