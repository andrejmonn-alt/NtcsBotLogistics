namespace NtcsLogistics.Core;

/// <summary>One action in a supply plan.</summary>
public abstract record PlanStep;

/// <summary>Run <paramref name="Recipe"/> <paramref name="Runs"/> times. Ingredients are planned in earlier steps.</summary>
public sealed record CraftStep(Recipe Recipe, int Runs) : PlanStep
{
    public int Produced => Recipe.OutputAmount * Runs;
}

/// <summary>Take <paramref name="Count"/> units of <paramref name="Source"/>'s input apart in the deconstructor, for <paramref name="ForItemId"/>.</summary>
public sealed record SalvageStep(SalvageSource Source, int Count, string ForItemId) : PlanStep
{
    /// <summary>Units of <see cref="ForItemId"/> it is expected to give (rounded down).</summary>
    public int Expected => (int)Math.Floor(Source.ExpectedOf(ForItemId) * Count + 1e-9);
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
/// Turns "I need N of item X" into steps, working backwards: stock on hand first, then a recipe (whose ingredients are planned the same way),
/// then deconstructing raw materials on board, and whatever is left is reported missing.
/// Pure logic: plans are computed against a copy of the stock, the real stock is never changed.
/// </summary>
public sealed class Planner
{
    /// <summary>How deep the recipe tree is followed. Guards against very long or broken chains.</summary>
    public const int MaxDepth = 8;

    private readonly RecipeBook recipes;
    private readonly SalvageBook salvage;
    private readonly Func<Recipe, bool> canUse;

    /// <param name="recipes">All recipes the planner may use.</param>
    /// <param name="canUse">Filter for recipes the bot is allowed to run (station present, skill rules). Null = all.</param>
    /// <param name="salvage">Deconstruction sources the bot may use. Null = none.</param>
    public Planner(RecipeBook recipes, Func<Recipe, bool>? canUse = null, SalvageBook? salvage = null)
    {
        this.recipes = recipes;
        this.canUse = canUse ?? (_ => true);
        this.salvage = salvage ?? SalvageBook.Empty;
    }

    /// <summary>Plan for one item against its own copy of the stock.</summary>
    public SupplyPlan Plan(string itemId, int wanted, Stock stock) => PlanAll([(itemId, wanted)], stock)[0];

    /// <summary>
    /// Plans for several items in order, against ONE shared copy of the stock: raw material counted for an earlier plan
    /// is not counted again for a later one.
    /// </summary>
    public IReadOnlyList<SupplyPlan> PlanAll(IEnumerable<(string ItemId, int Wanted)> needs, Stock stock)
    {
        var working = stock.Clone();
        var plans = new List<SupplyPlan>();
        foreach (var (itemId, wanted) in needs)
        {
            if (wanted < 0) throw new ArgumentOutOfRangeException(nameof(needs));
            var steps = new List<PlanStep>();
            Need(itemId, wanted, working, steps, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            plans.Add(new SupplyPlan(itemId, wanted, steps));
        }
        return plans;
    }

    /// <summary>
    /// Plans the top-up of every short line of a stock report (worst first, as the report is sorted), against one shared stock.
    /// The units already there are counted in <see cref="StockLine.Have"/>, so they are set aside first: the plan makes the missing
    /// units on top of them instead of counting them again (4/10 morphine → make 6, not 2).
    /// </summary>
    public IReadOnlyList<SupplyPlan> PlanShortages(IEnumerable<StockLine> lines, Stock stock)
    {
        var shortages = lines.Where(l => l.Missing > 0).ToList();
        var working = stock.Clone();
        foreach (var line in shortages) working.Take(line.ItemId, working.Count(line.ItemId));
        return PlanAll(shortages.Select(l => (l.ItemId, l.Missing)), working);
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

        if (recipe is not null)
        {
            var runs = (missing + recipe.OutputAmount - 1) / recipe.OutputAmount;
            path.Add(itemId);
            foreach (var ingredient in recipe.Ingredients)
                Need(Choose(ingredient, ingredient.Amount * runs, stock), ingredient.Amount * runs, stock, steps, path, depth + 1);
            path.Remove(itemId);

            steps.Add(new CraftStep(recipe, runs));

            // A run can make more than needed (16 sutures from one run): the surplus stays in stock for later needs.
            stock.Add(itemId, recipe.OutputAmount * runs - missing);
            return;
        }

        missing = Salvage(itemId, missing, stock, steps);
        if (missing > 0) steps.Add(new MissingStep(itemId, missing));
    }

    /// <summary>
    /// Covers what it can of <paramref name="missing"/> by taking raw materials on board apart. Only sources already in stock are used
    /// (nothing is crafted just to be deconstructed). By-products go to stock. Returns how many are still missing.
    /// </summary>
    private int Salvage(string itemId, int missing, Stock stock, List<PlanStep> steps)
    {
        foreach (var source in salvage.For(itemId))
        {
            if (missing <= 0) break;
            var perUnit = source.ExpectedOf(itemId);
            var available = stock.Count(source.InputId);
            if (perUnit <= 0 || available == 0) continue;

            var count = Math.Min(available, (int)Math.Ceiling(missing / perUnit - 1e-9));
            stock.Take(source.InputId, count);
            var step = new SalvageStep(source, count, itemId);
            steps.Add(step);

            var got = step.Expected;
            var used = Math.Min(got, missing);
            missing -= used;
            stock.Add(itemId, got - used);
            foreach (var other in source.Outputs.Select(o => o.ItemId).Distinct(StringComparer.OrdinalIgnoreCase)
                         .Where(id => !string.Equals(id, itemId, StringComparison.OrdinalIgnoreCase)))
                stock.Add(other, (int)Math.Floor(source.ExpectedOf(other) * count + 1e-9));
        }
        return missing;
    }
}
