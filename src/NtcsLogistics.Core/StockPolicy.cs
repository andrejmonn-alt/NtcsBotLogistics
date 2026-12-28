namespace NtcsLogistics.Core;

/// <summary>
/// How the medic keeps the medical bay:
/// <list type="bullet">
/// <item>a minimum of every medicine (3, more for the important ones): units up to it are never used as an ingredient,
/// so morphine is not all turned into fentanyl;</item>
/// <item>a cap per medicine: above the minimum, semi-finished goods are turned into medicines until those reach the cap
/// (saline into Ringer's solution or blood);</item>
/// <item>loot that is only good for taking apart is always deconstructed (swim bladders).</item>
/// </list>
/// </summary>
public sealed record StockPolicy(
    IReadOnlyDictionary<string, int> Minimums,
    IReadOnlyDictionary<string, int> Caps,
    IReadOnlySet<string> SurplusInputs,
    IReadOnlySet<string> AlwaysSalvage)
{
    public const int DefaultMinimum = 3;

    public StockNorms Norms => new(Minimums);

    public int Minimum(string itemId) => Minimums.TryGetValue(itemId, out var n) ? n : 0;

    /// <summary>The cap of a medicine; items without one are never made from surplus.</summary>
    public int? Cap(string itemId) => Caps.TryGetValue(itemId, out var n) ? n : null;

    /// <summary>Cap for a minimum: double it, and at least 3 more.</summary>
    public static int CapFor(int minimum) => Math.Max(minimum * 2, minimum + 3);

    /// <summary>What may be used as an ingredient: the stock minus the units each item keeps as its minimum.</summary>
    public Stock Spare(Stock stock)
    {
        var spare = stock.Clone();
        foreach (var (id, minimum) in Minimums) spare.Take(id, minimum);
        return spare;
    }

    /// <param name="medicines">Every medicine the game has (made in the medical fabricator): each gets at least <see cref="DefaultMinimum"/>.</param>
    /// <param name="explicitMinimums">Higher minimums for the important ones (<see cref="MedicalNorms.Default"/>).</param>
    /// <param name="semiFinished">Extra items to use up beyond the medicines themselves (outputs of medical plants and loot).</param>
    /// <param name="crew">Minimums by the number of people aboard (<see cref="CrewNorms"/>): they stand instead of the others.</param>
    /// <param name="alwaysSalvage">Loot to deconstruct whenever it is on board.</param>
    public static StockPolicy Build(IEnumerable<string> medicines, IReadOnlyDictionary<string, int> explicitMinimums,
        IEnumerable<string> semiFinished, IEnumerable<string> alwaysSalvage, IReadOnlyDictionary<string, int>? crew = null)
    {
        var minimums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in medicines) minimums[id] = DefaultMinimum;
        foreach (var (id, n) in explicitMinimums) minimums[id] = Math.Max(n, minimums.GetValueOrDefault(id));
        foreach (var (id, n) in crew ?? new Dictionary<string, int>()) minimums[id] = n;

        var caps = minimums.ToDictionary(m => m.Key, m => crew?.ContainsKey(m.Key) == true ? CrewNorms.CapFor(m.Value) : CapFor(m.Value), StringComparer.OrdinalIgnoreCase);
        var surplus = new HashSet<string>(minimums.Keys, StringComparer.OrdinalIgnoreCase);
        surplus.UnionWith(semiFinished);
        return new StockPolicy(minimums, caps, surplus, new HashSet<string>(alwaysSalvage, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Jobs for when every minimum that can be reached is reached: use up loot and semi-finished goods.</summary>
public static class SurplusJobs
{
    /// <summary>
    /// First, deconstruct loot that is only good for that. Then, the medicine furthest below its cap that a recipe can make
    /// right now from spare stock, using at least one semi-finished good. Null when there is nothing to do.
    /// </summary>
    public static BotJob? Next(StockPolicy policy, RecipeBook recipes, SalvageBook salvage, Stock stock,
        Func<Recipe, bool>? stationAvailable = null, bool canSalvage = true)
    {
        var spare = policy.Spare(stock);

        if (canSalvage)
        {
            foreach (var input in policy.AlwaysSalvage.OrderBy(i => i, StringComparer.OrdinalIgnoreCase))
            {
                if (salvage.ByInput(input) is not { Outputs.Count: > 0 } source || spare.Count(input) == 0) continue;
                return new SalvageJob(source, spare.Count(input), source.Outputs[0].ItemId);
            }
        }

        var candidates = recipes.All
            .Where(r => policy.Cap(r.OutputId) is { } cap && stock.Count(r.OutputId) < cap)
            .Where(r => stationAvailable is null || stationAvailable(r))
            .OrderBy(r => (double)stock.Count(r.OutputId) / policy.Cap(r.OutputId)!.Value)
            .ThenBy(r => r.OutputId, StringComparer.OrdinalIgnoreCase);

        foreach (var recipe in candidates)
        {
            var usesSurplus = recipe.Ingredients.Any(i => i.Options.Any(o => policy.SurplusInputs.Contains(o) && spare.Count(o) > 0));
            if (!usesSurplus) continue;

            var room = policy.Cap(recipe.OutputId)!.Value - stock.Count(recipe.OutputId);
            var runs = (room + recipe.OutputAmount - 1) / recipe.OutputAmount;
            foreach (var ingredient in recipe.Ingredients)
                runs = Math.Min(runs, ingredient.Options.Sum(spare.Count) / Math.Max(1, ingredient.Amount));
            if (runs > 0) return new CraftJob(recipe, runs);
        }
        return null;
    }
}
