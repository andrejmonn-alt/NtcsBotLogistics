namespace NtcsLogistics.Core;

/// <summary>One fabrication job for the bot: run <see cref="Recipe"/> <see cref="Runs"/> times.</summary>
public sealed record CraftJob(Recipe Recipe, int Runs)
{
    public int Produced => Recipe.OutputAmount * Runs;
}

/// <summary>Picks the job the bot can start right now from a set of plans.</summary>
public static class CraftJobs
{
    /// <summary>
    /// The first craft step, in plan order, whose ingredients are on board now (salvage steps are not done by the bot yet).
    /// Runs are cut down to what the ingredients on board allow. Null when nothing can be started.
    /// </summary>
    public static CraftJob? FirstReady(IEnumerable<SupplyPlan> plans, Stock stock, Func<Recipe, bool>? stationAvailable = null)
    {
        foreach (var craft in plans.SelectMany(p => p.Steps).OfType<CraftStep>())
        {
            if (stationAvailable is not null && !stationAvailable(craft.Recipe)) continue;
            var runs = craft.Runs;
            foreach (var ingredient in craft.Recipe.Ingredients)
            {
                var onBoard = ingredient.Options.Sum(stock.Count);
                runs = Math.Min(runs, onBoard / Math.Max(1, ingredient.Amount));
            }
            if (runs > 0) return new CraftJob(craft.Recipe, runs);
        }
        return null;
    }
}
