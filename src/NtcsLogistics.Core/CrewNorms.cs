namespace NtcsLogistics.Core;

/// <summary>
/// The minimum of medicines by the number of people aboard, players and bots alike.
/// <para>Worst: what one person takes who has got everything at once — all four limbs torn and broken, burnt, bled white, both lungs collapsed,
/// three operations, three times the heart stopped. The doses are Neurotrauma's own (a blood pack returns 30 of 200, a stitch closes 20 of a
/// wound, a cast or a tourniquet serves one limb) and the most any one patient took in the campaign of 28 Dec.</para>
/// <para>Usual: what one of the others takes meanwhile, by the same campaign (20 people, two crossings).</para>
/// A quarter of the crew is counted as hurt to the worst (one at least), the rest as usual: the worst for all twenty would cost some 150 000 €
/// and nothing would be left over for sale, which is what the crew lives on.
/// </summary>
public static class CrewNorms
{
    /// <summary>One in so many is hurt to the worst.</summary>
    public const int WorstOneIn = 4;

    public static readonly IReadOnlyDictionary<string, (int Worst, double Usual)> PerPerson =
        new Dictionary<string, (int, double)>(StringComparer.OrdinalIgnoreCase)
        {
            ["tourniquet"] = (4, 0),              // one for each limb
            ["antibleeding1"] = (12, 2),          // bandage: six sites, and changed once
            ["antibleeding2"] = (2, 0),           // plastiseal: a skin graft takes one
            ["antibleeding3"] = (3, 0),           // antibiotic glue
            ["suture"] = (15, 2),                 // two for each of six sites, one for each operation
            ["gypsum"] = (4, 0),                  // one for each limb
            ["ointment"] = (6, 0.5),              // one for each site
            ["antidama1"] = (3, 1),               // morphine
            ["antibloodloss2"] = (7, 0),          // O−: 200 of blood loss, 30 a pack
            ["antibloodloss1"] = (2, 0),          // saline
            ["ringerssolution"] = (2, 0),
            ["antibiotics"] = (2, 0),
            ["needle"] = (2, 0.5),
            ["drainage"] = (2, 0.5),
            ["adrenaline"] = (3, 0),              // one for each time the heart stops
            ["streptokinase"] = (1, 0),
            ["antinarc"] = (1, 0),                // naloxone
            ["mannitol"] = (2, 0),
            ["propofol"] = (3, 0.5),              // one for each operation
            ["antiparalysis"] = (3, 0.5),         // and one to wake him after it
            ["osteosynthesisimplants"] = (3, 0.5),
            ["spinalimplant"] = (1, 0),
            // the addon «NTCS Hematology» (skipped without it): 30 of 100 a pack or a phial, only what suits every group
            ["rbcpacko_negative"] = (2, 0),       // red cells
            ["ffppackab_negative"] = (1, 0),      // plasma
            ["pltpacko_negative"] = (1, 0),       // platelets
            ["cryopack"] = (1, 0),
            ["calciumgluconate"] = (1, 0),
            ["sodiumbicarbonate"] = (1, 0),
            ["potassiumchloride"] = (1, 0),
            ["heparin"] = (1, 0),
        };

    /// <summary>First to be bought: without these a man dies in minutes.</summary>
    private static readonly HashSet<string> Vital = new(StringComparer.OrdinalIgnoreCase)
        { "antibloodloss2", "tourniquet", "antibleeding1", "needle", "adrenaline", "suture", "drainage", "propofol", "antiparalysis" };

    /// <summary>How many of the crew are counted as hurt to the worst.</summary>
    public static int WorstCases(int crew) => (Math.Max(1, crew) + WorstOneIn - 1) / WorstOneIn;

    public static IReadOnlyDictionary<string, int> For(int crew)
    {
        crew = Math.Max(1, crew);
        var worst = WorstCases(crew);
        return PerPerson.ToDictionary(p => p.Key, p => (int)Math.Ceiling(p.Value.Worst * worst + p.Value.Usual * (crew - worst)),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Above this it is sold: a quarter over the minimum. Double, as for the rest, would leave a big crew nothing to sell.</summary>
    public static int CapFor(int minimum) => minimum + Math.Max(3, minimum / 4);

    /// <summary>Most needed first: the life-saving ones under half of their minimum, then by the share there is.</summary>
    public static IEnumerable<StockLine> ByNeed(IEnumerable<StockLine> lines) => lines
        .OrderBy(l => Vital.Contains(l.ItemId) && l.Have * 2 < l.Target ? 0 : 1)
        .ThenBy(l => l.Target <= 0 ? 1 : (double)l.Have / l.Target)
        .ThenByDescending(l => l.Missing);
}
