namespace NtcsLogistics.Core;

/// <summary>Default target stock of the medical bay, in Neurotrauma CS item identifiers. Will become configurable later.</summary>
public static class MedicalNorms
{
    public static readonly StockNorms Default = new(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["tourniquet"] = 6,
        ["antibleeding1"] = 10,   // bandage
        ["suture"] = 16,
        ["gypsum"] = 4,
        ["antidama1"] = 4,        // morphine
        ["antibloodloss2"] = 4,   // blood pack O−
        ["ringerssolution"] = 4,
        ["antibiotics"] = 2,
    });
}

/// <summary>One line of a stock report: how many there are against the target.</summary>
public sealed record StockLine(string ItemId, int Have, int Target)
{
    public int Missing => Math.Max(0, Target - Have);
}

/// <summary>Compares stock with the norms. Pure: the game adapter only formats and prints the result.</summary>
public static class StockReport
{
    /// <summary>All norm items, the most missing first, then by identifier.</summary>
    public static IReadOnlyList<StockLine> Build(StockNorms norms, Stock stock) =>
        norms.Targets
            .Select(t => new StockLine(t.Key, stock.Count(t.Key), t.Value))
            .OrderByDescending(l => l.Missing)
            .ThenBy(l => l.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Console line, e.g. "tourniquet 2/6 (−4)" or "suture 20/16 ok".</summary>
    public static string Format(StockLine line, string displayName) =>
        line.Missing > 0
            ? $"{displayName} {line.Have}/{line.Target} (-{line.Missing})"
            : $"{displayName} {line.Have}/{line.Target} ok";
}
