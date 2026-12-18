using Barotrauma;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Reads deconstruction outputs from the loaded game content for the items the bot may take apart (<see cref="SalvageRules.DefaultInputs"/>).
/// Only outputs the regular deconstructor gives on its own (no extra item needed) and for an item in good condition are kept.
/// </summary>
internal static class GameSalvage
{
    private static SalvageBook? cached;

    /// <summary>Content only changes between rounds: read once per round (<see cref="Invalidate"/> at round start).</summary>
    internal static SalvageBook Load() => cached ??= Read();

    internal static void Invalidate() => cached = null;

    private static SalvageBook Read()
    {
        var sources = new List<SalvageSource>();
        foreach (var prefab in ItemPrefab.Prefabs)
        {
            var id = prefab.Identifier.Value;
            if (!SalvageRules.DefaultInputs.Contains(id) || !prefab.AllowDeconstruct) continue;

            var lines = prefab.DeconstructItems
                .Where(d => d.RequiredOtherItem.Length == 0
                    && d.RequiredDeconstructor.Any(r => r.Value.Equals("deconstructor", StringComparison.OrdinalIgnoreCase))
                    && d.MaxCondition >= 1.0f
                    && !d.ItemIdentifier.IsEmpty)
                .Select(d => new DeconstructLine(d.ItemIdentifier.Value, d.Amount, d.Commonness))
                .ToList();
            if (lines.Count == 0) continue;

            var outputs = SalvageRules.Expected(lines, prefab.RandomDeconstructionOutput, prefab.RandomDeconstructionOutputAmount);
            if (outputs.Count > 0) sources.Add(new SalvageSource(id, outputs));
        }
        return new SalvageBook(sources);
    }
}
