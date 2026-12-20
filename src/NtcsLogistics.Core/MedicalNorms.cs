namespace NtcsLogistics.Core;

/// <summary>Default target stock of the medical bay, in Neurotrauma CS item identifiers. Will become configurable later.</summary>
public static class MedicalNorms
{
    /// <summary>Sized for a crew of 5 with one medic in Neurotrauma: about two of each life-saving item per person.</summary>
    public static readonly StockNorms Default = new(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["tourniquet"] = 10,
        ["antibleeding1"] = 20,   // bandage
        ["suture"] = 32,          // two medfab runs of 16
        ["gypsum"] = 8,
        ["antidama1"] = 10,       // morphine
        ["antibloodloss2"] = 8,   // blood pack O−
        ["ringerssolution"] = 8,
        ["antibiotics"] = 5,
        ["antibloodloss1"] = 6,   // saline: also washes an infected abdominal cavity
        ["streptokinase"] = 2,    // heart attack
        // equipment the medic keeps (Neurotrauma; skipped where the game has no such item)
        ["surgerykit"] = 1,      // surgery kit
        ["antisepticspray"] = 1, // antiseptic sprayer (loaded with saline: washes the abdominal cavity)
        ["bloodanalyzer"] = 1,   // blood analyzer: blood types of the crew
        ["bodybag"] = 2,         // body bags for the dead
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
