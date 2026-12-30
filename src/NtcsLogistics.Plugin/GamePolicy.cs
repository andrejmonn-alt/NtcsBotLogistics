using Barotrauma;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>Builds the stock policy from what the loaded game has: every medicine, the important minimums, medical loot.</summary>
internal static class GamePolicy
{
    /// <summary>
    /// Medicines: products of the medical fabricator that are medical consumables (category Medical, stackable), which leaves out
    /// tools and implants; poisons get a minimum of 1. Important ones keep the higher minimums of <see cref="MedicalNorms.Default"/>, when the game has them.
    /// </summary>
    internal static StockPolicy Load(RecipeBook recipes, SalvageBook salvage)
    {
        var products = recipes.All
            .Where(r => r.Station == Station.MedicalFabricator)
            .Select(r => r.OutputId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(IsMedicalConsumable)
            .ToList();
        // «NTCS Thermal»: nanites at 400 € a phial, for vessels already frozen — one is kept, not three.
        var medicines = products.Where(id => !IsPoison(id) && id != "aafn"
            // «NTCS Hematology»: of the red cells, plasma and platelets of eight groups only those that suit everybody are kept.
            && !NtcsBotAi.Profiles.Neurotrauma.HematologyPack.IsRareProduct(id)).ToList();

        var explicitMinimums = MedicalNorms.Default.Targets
            .Where(t => ItemPrefab.Prefabs.TryGet(t.Key.ToIdentifier(), out _))
            .ToDictionary(t => t.Key, t => t.Value, StringComparer.OrdinalIgnoreCase);
        // The Legat's department: its own, higher norms (and the batteries) on top.
        if (ModSettings.LegatRoster)
            foreach (var (id, n) in LegatNorms.Default.Targets.Where(t => ItemPrefab.Prefabs.TryGet(t.Key.ToIdentifier(), out _)))
                explicitMinimums[id] = Math.Max(n, explicitMinimums.GetValueOrDefault(id));
        // Poisons (cyanide, chloral hydrate, deliriumine…): one of each is kept, for the odd use.
        foreach (var poison in products.Where(id => IsPoison(id) || id == "aafn")) explicitMinimums.TryAdd(poison, PoisonMinimum);

        var semiFinished = salvage.Sources
            .Where(s => SalvageRules.MedicalInputs.Contains(s.InputId))
            .SelectMany(s => s.Outputs.Select(o => o.ItemId));

        // By the number of people aboard: these stand instead of the fixed numbers above.
        var crew = CrewNorms.For(CrewCount())
            .Where(t => ItemPrefab.Prefabs.TryGet(t.Key.ToIdentifier(), out _))
            .ToDictionary(t => t.Key, t => t.Value, StringComparer.OrdinalIgnoreCase);
        return StockPolicy.Build(medicines, explicitMinimums, semiFinished, SalvageRules.AlwaysInputs, crew);
    }

    /// <summary>The living of our crew, players and bots.</summary>
    internal static int CrewCount() => Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew());

    private const int PoisonMinimum = 1;

    private static bool IsMedicalConsumable(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab)
        && prefab.Category.HasFlag(MapEntityCategory.Medical)
        && !prefab.Category.HasFlag(MapEntityCategory.Equipment)
        && prefab.MaxStackSize > 1;

    private static bool IsPoison(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab) && prefab.Tags.Contains("poison".ToIdentifier());
}
