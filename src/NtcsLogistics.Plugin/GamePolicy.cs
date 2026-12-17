using Barotrauma;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>Builds the stock policy from what the loaded game has: every medicine, the important minimums, medical loot.</summary>
internal static class GamePolicy
{
    /// <summary>
    /// Medicines: products of the medical fabricator that are medical consumables (category Medical, stackable), which leaves out
    /// tools, implants and poisons. Important ones keep the higher minimums of <see cref="MedicalNorms.Default"/>, when the game has them.
    /// </summary>
    internal static StockPolicy Load(RecipeBook recipes, SalvageBook salvage)
    {
        var medicines = recipes.All
            .Where(r => r.Station == Station.MedicalFabricator)
            .Select(r => r.OutputId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(IsMedicine)
            .ToList();

        var explicitMinimums = MedicalNorms.Default.Targets
            .Where(t => ItemPrefab.Prefabs.TryGet(t.Key.ToIdentifier(), out _))
            .ToDictionary(t => t.Key, t => t.Value, StringComparer.OrdinalIgnoreCase);

        var semiFinished = salvage.Sources
            .Where(s => SalvageRules.MedicalInputs.Contains(s.InputId))
            .SelectMany(s => s.Outputs.Select(o => o.ItemId));

        return StockPolicy.Build(medicines, explicitMinimums, semiFinished, SalvageRules.AlwaysInputs);
    }

    private static bool IsMedicine(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab)
        && prefab.Category.HasFlag(MapEntityCategory.Medical)
        && !prefab.Category.HasFlag(MapEntityCategory.Equipment)
        && prefab.MaxStackSize > 1
        // Poisons (cyanide, chloral hydrate, deliriumine…) are medfab products too, but the medic does not stock them.
        && !prefab.Tags.Contains("poison".ToIdentifier());
}
