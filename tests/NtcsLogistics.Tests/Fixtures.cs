using NtcsLogistics.Core;

namespace NtcsLogistics.Tests;

/// <summary>
/// Recipes copied from Neurotrauma CS (Assets/Content/XML/Items, Dec 2026) so the tests use real numbers.
/// The mod will read recipes from the game at runtime; this list only feeds the tests.
/// </summary>
internal static class Nt
{
    private static Recipe R(string output, int amount, Station station, int medical, params (string Id, int Amount)[] ingredients) =>
        new(output, amount, station,
            ingredients.Select(i => new Ingredient(i.Id, i.Amount)).ToList(),
            new Dictionary<string, int> { ["medical"] = medical },
            Seconds: 15);

    public static readonly Recipe Tourniquet = R("tourniquet", 2, Station.MedicalFabricator, 15, ("organicfiber", 1));
    public static readonly Recipe Suture = R("suture", 16, Station.MedicalFabricator, 25, ("aluminium", 1), ("organicfiber", 2));
    public static readonly Recipe Gypsum = R("gypsum", 1, Station.MedicalFabricator, 15, ("calcium", 1));
    public static readonly Recipe Morphine = R("antidama1", 1, Station.MedicalFabricator, 18, ("opium", 2));
    public static readonly Recipe Bandage = R("antibleeding1", 2, Station.MedicalFabricator, 5, ("organicfiber", 1));
    public static readonly Recipe Mannitol = R("mannitol", 1, Station.MedicalFabricator, 80,
        ("adrenaline", 1), ("ethanol", 1), ("liquidoxygenite", 1), ("stabilozine", 1));

    public static RecipeBook Book() => new([Tourniquet, Suture, Gypsum, Morphine, Bandage, Mannitol]);

    public static Stock StockOf(params (string Id, int Count)[] items) =>
        new(items.ToDictionary(i => i.Id, i => i.Count));
}
