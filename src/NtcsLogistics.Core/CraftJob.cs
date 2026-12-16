namespace NtcsLogistics.Core;

/// <summary>Something the bot can go and do now.</summary>
public abstract record BotJob;

/// <summary>Run <see cref="Recipe"/> <see cref="Runs"/> times in a fabricator.</summary>
public sealed record CraftJob(Recipe Recipe, int Runs) : BotJob
{
    public int Produced => Recipe.OutputAmount * Runs;
}

/// <summary>Take <see cref="Count"/> units of the source's input apart in the deconstructor, for <see cref="ForItemId"/>.</summary>
public sealed record SalvageJob(SalvageSource Source, int Count, string ForItemId) : BotJob;

/// <summary>Picks the job the bot can start right now from a set of plans.</summary>
public static class BotJobs
{
    /// <summary>
    /// The first step, in plan order, that can start with what is on board now: a craft whose ingredients are there (runs cut down to
    /// what they allow), or a deconstruction whose source items are there. Null when nothing can be started.
    /// </summary>
    /// <param name="stationAvailable">Is a free fabricator of the recipe's kind there? Null = yes.</param>
    /// <param name="canSalvage">Can the bot deconstruct now (a free deconstructor)? Salvage steps are skipped when false.</param>
    public static BotJob? FirstReady(IEnumerable<SupplyPlan> plans, Stock stock, Func<Recipe, bool>? stationAvailable = null, bool canSalvage = true)
    {
        foreach (var step in plans.SelectMany(p => p.Steps))
        {
            switch (step)
            {
                case SalvageStep salvage when canSalvage:
                    var count = Math.Min(salvage.Count, stock.Count(salvage.Source.InputId));
                    if (count > 0) return new SalvageJob(salvage.Source, count, salvage.ForItemId);
                    break;

                case CraftStep craft when stationAvailable is null || stationAvailable(craft.Recipe):
                    var runs = craft.Runs;
                    foreach (var ingredient in craft.Recipe.Ingredients)
                        runs = Math.Min(runs, ingredient.Options.Sum(stock.Count) / Math.Max(1, ingredient.Amount));
                    if (runs > 0) return new CraftJob(craft.Recipe, runs);
                    break;
            }
        }
        return null;
    }
}
