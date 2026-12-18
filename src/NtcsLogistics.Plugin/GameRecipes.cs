using Barotrauma;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Reads fabrication recipes from the loaded game content (vanilla, Neurotrauma CS, any other mod) into the Core's model.
/// Only recipes a fabricator or medical fabricator makes, and that need no talent-unlocked recipe, are kept.
/// </summary>
internal static class GameRecipes
{
    private static readonly Identifier MedicalFabricator = "medicalfabricator".ToIdentifier();
    private static readonly Identifier Fabricator = "fabricator".ToIdentifier();

    private static RecipeBook? cached;

    /// <summary>Content only changes between rounds: read once per round (<see cref="Invalidate"/> at round start).</summary>
    internal static RecipeBook Load() => cached ??= Read();

    internal static void Invalidate() => cached = null;

    private static RecipeBook Read()
    {
        var recipes = new List<Recipe>();
        foreach (var prefab in ItemPrefab.Prefabs)
        {
            foreach (var game in prefab.FabricationRecipes.Values)
            {
                if (game.RequiresRecipe || StationOf(game) is not { } station) continue;

                var ingredients = new List<Ingredient>();
                var usable = true;
                foreach (var required in game.RequiredItems)
                {
                    var options = required.ItemPrefabs.Select(p => p.Identifier.Value).Distinct().ToList();
                    if (options.Count == 0) { usable = false; break; }
                    var main = !required.DefaultItem.IsEmpty && options.Contains(required.DefaultItem.Value)
                        ? required.DefaultItem.Value
                        : options[0];
                    ingredients.Add(new Ingredient(main, required.Amount) { Alternatives = options.Where(o => o != main).ToList() });
                }
                if (!usable) continue;

                recipes.Add(new Recipe(
                    game.TargetItemPrefabIdentifier.Value,
                    Math.Max(1, game.Amount),
                    station,
                    ingredients,
                    game.RequiredSkills.GroupBy(s => s.Identifier.Value).ToDictionary(g => g.Key, g => (int)g.Max(s => s.Level)),
                    game.RequiredTime));
            }
        }
        return new RecipeBook(recipes);
    }

    /// <summary>Medical fabricator if it is listed, else the regular fabricator (no list = any fabricator); other machines are skipped.</summary>
    private static Station? StationOf(FabricationRecipe recipe)
    {
        var stations = recipe.SuitableFabricatorIdentifiers;
        if (stations.Contains(MedicalFabricator)) return Station.MedicalFabricator;
        if (stations.IsDefaultOrEmpty || stations.Contains(Fabricator)) return Station.Fabricator;
        return null;
    }
}
