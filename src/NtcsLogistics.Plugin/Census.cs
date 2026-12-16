using Barotrauma;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Counts medical supplies on the crew's own submarine (and subs docked to it).
/// Counts what lies in cabinets, crates and on the floor; what a living character carries is theirs and is not counted.
/// Empty items (condition 0) are not counted.
/// </summary>
internal static class Census
{
    /// <summary>
    /// Stock on the main submarine of team 1 (the players' crew): of the given items, or of every item when <paramref name="itemIds"/> is null
    /// (the planner needs raw materials too). Null when there is no submarine (menus).
    /// </summary>
    internal static Stock? CountOwnSub(IReadOnlyCollection<string>? itemIds = null)
    {
        if (Submarine.MainSub is not { } sub) return null;

        var wanted = itemIds is null ? null : new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        var stock = new Stock();
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || item.Condition <= 0) continue;
            var id = item.Prefab.Identifier.Value;
            if (wanted is not null && !wanted.Contains(id)) continue;

            var holder = item.GetRootInventoryOwner() as Character;
            if (holder is { IsDead: false }) continue;

            var where = holder?.Submarine ?? item.Submarine;
            if (where is null || where != sub && !sub.IsConnectedTo(where)) continue;

            stock.Add(id, 1);
        }
        return stock;
    }

    /// <summary>The item's in-game name in the player's language, or its identifier if the item is unknown.</summary>
    internal static string DisplayName(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab) ? prefab.Name.Value : itemId;
}
