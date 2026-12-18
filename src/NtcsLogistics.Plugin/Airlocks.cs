using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Hatches that a docking circuit keeps shut while the sub is not docked. The port sends its state ("0" = not docked) every frame, and
/// when that signal reaches the hatch's set_state the hatch is slammed shut again right after a bot opens it: the bot hangs at the
/// hatch forever. While undocked such a hatch is marked "ignored by bots", so their pathfinding takes another exit (an airlock);
/// once docked, or when the hatch is open, the mark is removed. Only marks we set ourselves are ever removed, and a hatch is never
/// marked when it is the only way out.
/// </summary>
internal static class Airlocks
{
    private static readonly HashSet<Door> marked = [];

    internal static void Update(Submarine sub, Action<string, Color?> print)
    {
        var outerDoors = Item.ItemList
            .Where(i => i.Submarine == sub && i.GetComponent<Door>() is { LinkedGap: { IsRoomToRoom: false } })
            .Select(i => i.GetComponent<Door>()!)
            .ToList();

        foreach (var port in DockingPort.List.Where(p => p.Item.Submarine == sub && p.Door is not null))
        {
            var door = port.Door!;
            var forcedShut = !port.Docked && door.IsClosed && !door.HasIntegratedButtons
                && door.Item.GetConnectedComponents<DockingPort>(recursive: true).Contains(port);
            if (forcedShut && !marked.Contains(door))
            {
                var otherExit = outerDoors.Any(d => d != door && !d.Item.OrderedToBeIgnored && !marked.Contains(d));
                if (!otherExit || door.Item.OrderedToBeIgnored) continue;
                door.Item.OrderedToBeIgnored = true;
                marked.Add(door);
                print($"люк {door.Item.Name} (у стыковочного узла) держит закрытым схема стыковки — боты выходят через другой шлюз, пока не пристыкуемся", Color.LightBlue);
            }
            else if (!forcedShut && marked.Remove(door))
            {
                door.Item.OrderedToBeIgnored = false;
            }
        }
    }

    /// <summary>Removes our marks (round end), so they never end up saved with the sub.</summary>
    internal static void Reset()
    {
        foreach (var door in marked) if (!door.Item.Removed) door.Item.OrderedToBeIgnored = false;
        marked.Clear();
    }
}
