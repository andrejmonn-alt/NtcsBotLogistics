using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Goods of a delivery task (crates of medicine, ore, explosives, and everything in them): nobody's stock. No bot counts, takes, sells,
/// melts or loads them. The game marks each with the tag «cargomission»; the bots' own work passes by whatever has «ignorebyai».
/// </summary>
internal static class Cargo
{
    private static readonly HashSet<ushort> marked = new();
    private static float timer;
    private static bool any;

    internal static void Reset()
    {
        marked.Clear();
        timer = 0;
        any = false;
    }

    /// <summary>The thing itself is freight, or lies in a crate that is.</summary>
    internal static bool Is(Item item)
    {
        if (!any) return false;
        for (var i = item; i is not null; i = i.Container)
            if (i.HasTag(Tags.CargoMissionItem)) return true;
        return false;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        // Looked for before anybody has had the time to touch it, then now and again.
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 5;
        any = GameMain.GameSession?.Missions.Any(m => m.GetType().Name == "CargoMission") == true;
        if (!any) return;
        var fresh = 0;
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || marked.Contains(item.ID) || !Is(item)) continue;
            marked.Add(item.ID);
            fresh++;
            if (!item.HasTag(Tags.IgnoredByAI)) item.AddTag(Tags.IgnoredByAI);
        }
        if (fresh > 0) print($"груз задания: {fresh} шт. под запретом — экипаж их не берёт, не продаёт и не разбирает", Color.LightBlue);
    }
}
