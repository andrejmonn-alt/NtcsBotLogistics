namespace NtcsLogistics.Core;

/// <summary>Where a recipe is made.</summary>
public enum Station
{
    Fabricator,
    MedicalFabricator,
}

/// <summary>
/// One ingredient of a recipe: an item identifier and how many units it takes.
/// Some game recipes accept any of several items (any item with a tag): those go in <see cref="Alternatives"/>.
/// </summary>
public sealed record Ingredient(string ItemId, int Amount)
{
    /// <summary>Other items that can be used instead of <see cref="ItemId"/>.</summary>
    public IReadOnlyList<string> Alternatives { get; init; } = Array.Empty<string>();

    /// <summary><see cref="ItemId"/> followed by the alternatives.</summary>
    public IEnumerable<string> Options => Alternatives.Prepend(ItemId);
}

/// <summary>
/// One fabrication recipe, as the game's XML describes it: one run consumes the ingredients and gives
/// <see cref="OutputAmount"/> units of <see cref="OutputId"/>.
/// </summary>
public sealed record Recipe(
    string OutputId,
    int OutputAmount,
    Station Station,
    IReadOnlyList<Ingredient> Ingredients,
    IReadOnlyDictionary<string, int> RequiredSkills,
    float Seconds);

/// <summary>All known recipes, looked up by the item they produce.</summary>
public sealed class RecipeBook
{
    private readonly Dictionary<string, List<Recipe>> byOutput = new(StringComparer.OrdinalIgnoreCase);

    public RecipeBook(IEnumerable<Recipe> recipes)
    {
        foreach (var recipe in recipes)
        {
            if (recipe.OutputAmount <= 0) throw new ArgumentException($"Recipe for '{recipe.OutputId}' produces nothing.");
            if (!byOutput.TryGetValue(recipe.OutputId, out var list)) byOutput[recipe.OutputId] = list = new List<Recipe>();
            list.Add(recipe);
        }
    }

    /// <summary>Every recipe, grouped by product.</summary>
    public IEnumerable<Recipe> All => byOutput.Values.SelectMany(l => l);

    /// <summary>Recipes that produce <paramref name="itemId"/>, in the order they were added (first = preferred).</summary>
    public IReadOnlyList<Recipe> For(string itemId) =>
        byOutput.TryGetValue(itemId, out var list) ? list : Array.Empty<Recipe>();
}
