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
        ["antiparalysis"] = 4,   // wakes the operated: under the anaesthesia the heart stops
        ["antisepticspray"] = 1, // antiseptic sprayer (loaded with saline: washes the abdominal cavity)
        ["bloodanalyzer"] = 1,   // blood analyzer: blood types of the crew
        ["bodybag"] = 2,         // body bags for the dead
        // the addon «NTCS Thermal» (skipped without it): warmth for the frozen; its other drugs get the common minimum
        ["heatpads"] = 8,
        ["warm_rag"] = 3,
        ["warm_iv_bag"] = 3,     // these two fill one heating container
        ["heatcontainer"] = 1,
        ["towel"] = 1,
    });
}

/// <summary>
/// The Legat (mode «Легат» of «боты экипажа»): a crew of 20 with a medical department of three — reanimator, surgeon, traumatologist —
/// and the consumption seen in its fights (four gunshot cases at once, an operation each, blood and batteries by the dozen). Higher
/// minimums on top of <see cref="MedicalNorms.Default"/>; the batteries are kept by the medics too (the defibrillators and the autopulses
/// eat them), made at the fabricator by the engineer or the medic.
/// </summary>
public static class LegatNorms
{
    public static readonly StockNorms Default = new(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["tourniquet"] = 20,
        ["antibleeding1"] = 40,       // bandage
        ["suture"] = 64,
        ["gypsum"] = 16,
        ["antidama1"] = 20,           // morphine
        ["antibloodloss2"] = 30,      // blood pack O−: four gunshot cases took two dozen packs in ten minutes
        ["ringerssolution"] = 20,
        ["antibiotics"] = 12,
        ["antibloodloss1"] = 15,      // saline (cavity wash too)
        ["streptokinase"] = 6,
        ["adrenaline"] = 15,
        ["propofol"] = 8,             // the surgeon's anaesthesia
        ["antiparalysis"] = 8,        // wakes them after it: under it the heart stops
        ["mannitol"] = 8,             // the reanimator's (brain swelling)
        ["needle"] = 10,              // decompression of the chest
        ["drainage"] = 6,
        ["antinarc"] = 4,             // naloxone
        // equipment of the department
        ["surgerykit"] = 3,           // one for each medic
        ["antisepticspray"] = 2,
        ["bloodanalyzer"] = 1,
        ["autocpr"] = 3,              // autopulse: one in each room
        ["defibrillator"] = 3,
        ["bodybag"] = 6,
        ["stasisbag"] = 1,            // the hopeless, till the surgeon takes the organs
        ["organtoolbox"] = 1,         // refrigerated container for them
        // the batteries (defibrillators, AEDs, autopulses — about 8 minutes of autopulse per cell)
        ["batterycell"] = 30,
        ["fulguriumbatterycell"] = 10,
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
