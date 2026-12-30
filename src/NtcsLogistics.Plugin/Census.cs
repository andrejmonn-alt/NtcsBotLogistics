using Barotrauma;
using Barotrauma.Items.Components;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Counts supplies on the crew's own submarine and the crew's subs docked to it (shuttles, drones).
/// Counts what lies in cabinets, crates and on the floor. Not counted: anything a character carries (alive or dead),
/// anything on an outpost, wreck or other foreign sub (even when docked), what waits in a fabricator's or deconstructor's input,
/// and empty items (condition 0).
/// </summary>
internal static class Census
{
    /// <summary>
    /// Stock of the given items, or of every item when <paramref name="itemIds"/> is null (the planner needs raw materials too).
    /// Null when there is no submarine (menus).
    /// </summary>
    internal static Stock? CountOwnSub(IReadOnlyCollection<string>? itemIds = null)
    {
        if (Submarine.MainSub is not { } sub) return null;

        var wanted = itemIds is null ? null : new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        var stock = new Stock();
        foreach (var item in Item.ItemList)
        {
            if (wanted is not null && !wanted.Contains(item.Prefab.Identifier.Value)) continue;
            if (!IsOwnStock(item, sub)) continue;
            stock.Add(item.Prefab.Identifier.Value, 1);
            MarkOwned(item);
        }
        return stock;
    }

    /// <summary>
    /// Where the counted units of <paramref name="itemId"/> are, e.g. "Медшкаф (Humpback) ×3". Every unit of that item in the world is
    /// listed; the ones the census skips are marked with the reason. For checking the census in game.
    /// </summary>
    internal static IReadOnlyList<string> Locate(string itemId)
    {
        if (Submarine.MainSub is not { } sub) return [];
        return Item.ItemList
            .Where(i => !i.Removed && i.Prefab.Identifier.Value.Equals(itemId, StringComparison.OrdinalIgnoreCase))
            .Select(i => $"{Place(i)}{(SkipReason(i, sub) is { } why ? $" — не считаю: {why}" : "")}")
            .GroupBy(s => s)
            .OrderBy(g => g.Key.Contains(" — не считаю") ? 1 : 0).ThenBy(g => g.Key)
            .Select(g => $"{g.Key} ×{g.Count()}")
            .ToList();
    }

    /// <summary>Units of any of <paramref name="itemIds"/> that belong to the crew's stock (same rules as the count).</summary>
    internal static IEnumerable<Item> FindOwnUnits(IEnumerable<string> itemIds, Character character)
    {
        if (Submarine.MainSub is not { } sub) return [];
        var ids = new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        return Item.ItemList.Where(i => ids.Contains(i.Prefab.Identifier.Value) && IsOwnStock(i, sub) && !i.IgnoreByAI(character)).ToList();
    }

    /// <summary>The nearest medicine cabinet on the crew's own subs that has room for <paramref name="product"/>, or null.</summary>
    internal static ItemContainer? FindCabinet(Item product, Character character)
    {
        if (Submarine.MainSub is not { } sub) return null;
        return Item.ItemList
            .Where(i => i.Prefab.Identifier.Value is "medcabinet" && i.Submarine is { Info.IsPlayer: true } where && sub.IsConnectedTo(where)
                && i.HasAccess(character))
            .Select(i => i.GetComponent<ItemContainer>())
            .Where(c => c is not null && c.Inventory.CanBePut(product))
            .OrderBy(c => Microsoft.Xna.Framework.Vector2.DistanceSquared(c!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
    }

    /// <summary>Any cupboard or crate aboard that takes it, the nearest: better than the floor (fuel rods and medicine lay about by the fabricators).</summary>
    internal static ItemContainer? AnyBox(Item product, Character character)
    {
        if (Submarine.MainSub is not { } sub) return null;
        return Item.ItemList
            .Where(i => !i.Removed && i.Submarine == sub && i.ParentInventory is null && i.GetComponent<Pickable>() is null && i.GetComponent<Reactor>() is null && i.GetComponent<Fabricator>() is null
                && i.GetComponent<Deconstructor>() is null && i.GetComponent<Turret>() is null && !Ammo.Loader(i) && !Cargo.Is(i) && i.HasAccess(character))
            .Select(i => i.GetComponent<ItemContainer>())
            .Where(c => c is not null && c.Inventory.CanBePut(product))
            .OrderBy(c => Microsoft.Xna.Framework.Vector2.DistanceSquared(c!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
    }

    /// <summary>
    /// Same answer as <see cref="SkipReason"/> being null, with the cheap checks first and no strings built (tester's fix: this runs
    /// for every item in the world).
    /// </summary>
    private static bool IsOwnStock(Item item, Submarine sub)
    {
        if (item.Removed || item.Condition <= 0f) return false;
        var where = item.Submarine;
        if (where == null) return false;
        if (where.Info is not { IsPlayer: true }) return false;
        if (where != sub && !sub.IsConnectedTo(where)) return false;
        if (item.GetRootInventoryOwner() is Character) return false;
        if (item.Container is { } box)
        {
            if (box.GetComponent<Fabricator>() is { } fabricator && item.ParentInventory == fabricator.InputContainer?.Inventory) return false;
            if (box.GetComponent<Deconstructor>() is { } deconstructor && item.ParentInventory == deconstructor.InputContainer?.Inventory) return false;
        }
        var missionIds = MissionItemIds();
        if (missionIds.Count > 0 && missionIds.Contains(item.Prefab.Identifier.Value)) return false;
        return !Cargo.Is(item);
    }

    private static System.Reflection.PropertyInfo? spawnedResourcesProp;

    /// <summary>
    /// The crew's own mark ("inventory number"), saved with the item: put on everything the census has counted as stock and on
    /// everything the medic bought or drew. The medic never pays a crewmate for an item that carries it.
    /// </summary>
    internal static readonly Identifier OwnedTag = "ntcs_owned".ToIdentifier();

    internal static void MarkOwned(Item item)
    {
        if (!item.HasTag(OwnedTag)) item.AddTag(OwnedTag);
    }

    private static HashSet<string> missionItemIds = new(StringComparer.OrdinalIgnoreCase);
    private static long missionItemsReadAt;

    /// <summary>
    /// Minerals an active mining mission asks for (all units of those kinds, so the extra ones the crew collects stay too):
    /// the medic never counts, uses or takes them apart. Read at most once a second.
    /// </summary>
    internal static IReadOnlySet<string> MissionItemIds()
    {
        var now = Environment.TickCount64;
        if (now - missionItemsReadAt < 5000) return missionItemIds;
        missionItemsReadAt = now;
        // MineralMission is internal to the game, so its SpawnedResources is read by reflection (the property looked up once).
        var missions = GameMain.GameSession?.Missions;
        if (missions == null)
        {
            missionItemIds.Clear();
            return missionItemIds;
        }
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in missions)
        {
            if (m.GetType().Name != "MineralMission") continue;
            spawnedResourcesProp ??= m.GetType().GetProperty("SpawnedResources");
            if (spawnedResourcesProp?.GetValue(m) is not IEnumerable<List<Item>> groups) continue;
            foreach (var list in groups)
            {
                if (list == null) continue;
                foreach (var i in list)
                    if (i?.Prefab != null) ids.Add(i.Prefab.Identifier.Value);
            }
        }
        missionItemIds = ids;
        return missionItemIds;
    }

    /// <summary>Why the item is not part of the crew's stock, or null when it is.</summary>
    private static string? SkipReason(Item item, Submarine sub)
    {
        if (item.Removed) return "удалён";
        if (item.Condition <= 0) return "пустой";
        if (MissionItemIds().Contains(item.Prefab.Identifier.Value)) return "нужно для задания";
        if (Cargo.Is(item)) return "груз задания";
        if (item.GetRootInventoryOwner() is Character holder) return holder.IsDead ? $"на теле {holder.Name}" : $"у {holder.Name}";
        // What waits in a machine's input is being processed; finished products in its output are stock.
        if (item.Container is { } box)
        {
            if (box.GetComponent<Fabricator>() is { } fabricator && item.ParentInventory == fabricator.InputContainer?.Inventory)
                return "в фабрикаторе на входе";
            if (box.GetComponent<Deconstructor>() is { } deconstructor && item.ParentInventory == deconstructor.InputContainer?.Inventory)
                return "в деконструкторе на входе";
        }

        var where = item.Submarine;
        if (where is null) return "вне подлодки";
        if (where.Info is not { IsPlayer: true }) return "чужая станция/аванпост";
        if (where != sub && !sub.IsConnectedTo(where)) return "другая подлодка";
        return null;
    }

    /// <summary>"Медшкаф (Humpback)", or "на полу (Humpback)".</summary>
    private static string Place(Item item)
    {
        var container = item.RootContainer?.Name ?? (item.GetRootInventoryOwner() is Character c ? c.Name : "на полу");
        return $"{container} ({item.Submarine?.Info?.Name ?? "вне подлодки"})";
    }

    /// <summary>True while any powered deconstructor on the crew's own subs is working (an unpowered one never finishes).</summary>
    internal static bool DeconstructorBusy()
    {
        if (Submarine.MainSub is not { } sub) return false;
        return Item.ItemList.Any(i => i.Submarine is { Info.IsPlayer: true } where && sub.IsConnectedTo(where)
            && i.GetComponent<Deconstructor>() is { IsActive: true, HasPower: true });
    }

    /// <summary>Is there a powered deconstructor on the crew's own subs the bot may use?</summary>
    internal static bool HasDeconstructor(Character character)
    {
        if (Submarine.MainSub is not { } sub) return false;
        return Item.ItemList.Any(i => i.Submarine is { Info.IsPlayer: true } where && sub.IsConnectedTo(where)
            && i.GetComponent<Deconstructor>() is { HasPower: true } && i.HasAccess(character) && !i.IgnoreByAI(character));
    }

    /// <summary>The item's in-game name in the player's language, or its identifier if the item is unknown.</summary>
    internal static string DisplayName(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab) ? prefab.Name.Value : itemId;
}
