namespace NtcsLogistics.Core;

/// <summary>One output of deconstructing an item: on average how many units one deconstruction gives.</summary>
public sealed record SalvageOutput(string ItemId, double Expected);

/// <summary>What deconstructing one unit of <see cref="InputId"/> gives.</summary>
public sealed record SalvageSource(string InputId, IReadOnlyList<SalvageOutput> Outputs)
{
    public double ExpectedOf(string itemId) =>
        Outputs.Where(o => string.Equals(o.ItemId, itemId, StringComparison.OrdinalIgnoreCase)).Sum(o => o.Expected);
}

/// <summary>
/// Deconstruction sources the planner may use, looked up by what they give.
/// Only items the bot may take apart belong here (raw materials: ore, plants, scrap) — the caller decides which.
/// </summary>
public sealed class SalvageBook
{
    public static readonly SalvageBook Empty = new([]);

    private readonly Dictionary<string, List<SalvageSource>> byOutput = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, SalvageSource> byInput = new(StringComparer.OrdinalIgnoreCase);

    public SalvageBook(IEnumerable<SalvageSource> sources)
    {
        foreach (var source in sources)
        {
            byInput[source.InputId] = source;
            foreach (var output in source.Outputs.Select(o => o.ItemId).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!byOutput.TryGetValue(output, out var list)) byOutput[output] = list = new List<SalvageSource>();
                list.Add(source);
            }
        }
    }

    /// <summary>All sources.</summary>
    public IEnumerable<SalvageSource> Sources => byInput.Values;

    /// <summary>The source for taking <paramref name="inputId"/> apart, or null.</summary>
    public SalvageSource? ByInput(string inputId) => byInput.TryGetValue(inputId, out var s) ? s : null;

    /// <summary>Sources that give <paramref name="itemId"/>, the richest first.</summary>
    public IEnumerable<SalvageSource> For(string itemId) =>
        byOutput.TryGetValue(itemId, out var list)
            ? list.OrderByDescending(s => s.ExpectedOf(itemId))
            : Enumerable.Empty<SalvageSource>();
}

/// <summary>One &lt;Item&gt; line of an item's &lt;Deconstruct&gt; block, as the game stores it.</summary>
public sealed record DeconstructLine(string ItemId, int Amount, float Commonness);

/// <summary>Which items the bot may take apart, and how a deconstruct block turns into expected outputs.</summary>
public static class SalvageRules
{
    /// <summary>
    /// Raw materials only (vanilla Content/Items/Materials): ores and minerals, medical plants, scrap.
    /// Never equipment, never the medical items the bot is stocking, never refined materials (steel, plastic) another job may need.
    /// </summary>
    public static readonly IReadOnlySet<string> DefaultInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // minerals and ores
        "titanite", "brockite", "thorianite", "amblygonite", "sphalerite", "pyromorphite", "quartz", "diamond",
        "hydroxyapatite", "uraniumore", "ilmenite", "stannite", "chalcopyrite", "esperite", "galena", "triphylite",
        "langbeinite", "chamosite", "ironore", "polyhalite", "graphite", "sylvite", "lazulite", "bornite",
        "cassiterite", "cryolite", "aragonite", "chrysoprase",
        // medical plants
        "fiberplant", "elastinplant", "aquaticpoppy", "yeastshroom", "slimebacteria",
        // medical creature loot
        "swimbladder", "adrenalinegland",
        // scrap
        "scrap",
    };

    /// <summary>Ores and minerals found on level walls (what the mechanic collects).</summary>
    public static readonly IReadOnlySet<string> Minerals = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "titanite", "brockite", "thorianite", "amblygonite", "sphalerite", "pyromorphite", "quartz", "diamond",
        "hydroxyapatite", "uraniumore", "ilmenite", "stannite", "chalcopyrite", "esperite", "galena", "triphylite",
        "langbeinite", "chamosite", "ironore", "polyhalite", "graphite", "sylvite", "lazulite", "bornite",
        "cassiterite", "cryolite", "aragonite", "chrysoprase",
    };

    /// <summary>Sources whose products are medical (plants, creature loot): their outputs count as semi-finished goods to use up.</summary>
    public static readonly IReadOnlySet<string> MedicalInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "fiberplant", "elastinplant", "aquaticpoppy", "yeastshroom", "slimebacteria", "swimbladder", "adrenalinegland",
    };

    /// <summary>
    /// Loot that is only good for taking apart: the bot deconstructs it whenever it lies on board
    /// (a swim bladder gives stabilozine and saline, a gland adrenaline). Plants are kept until something needs them.
    /// </summary>
    public static readonly IReadOnlySet<string> AlwaysInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "swimbladder", "adrenalinegland",
    };

    /// <summary>
    /// Average output per deconstruction. Fixed blocks give every line. A "chooserandom" block picks <paramref name="randomPicks"/> different
    /// lines weighted by commonness; each line's chance is estimated as picks × commonness / total, at most 1 (slightly cautious).
    /// </summary>
    public static IReadOnlyList<SalvageOutput> Expected(IReadOnlyList<DeconstructLine> lines, bool chooseRandom, int randomPicks)
    {
        var total = lines.Sum(l => Math.Max(0f, l.Commonness));
        return lines
            .Select(l => new SalvageOutput(l.ItemId,
                !chooseRandom ? l.Amount
                : total <= 0 ? 0
                : l.Amount * Math.Min(1.0, randomPicks * Math.Max(0f, l.Commonness) / total)))
            .Where(o => o.Expected > 0)
            .ToList();
    }
}
