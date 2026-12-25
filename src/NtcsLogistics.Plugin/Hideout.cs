using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Hiding a wanted player from the arrest shuttle. When it comes out, the crew names a room: dry, shut off by doors on every side, far
/// from the top hatch. Once he is in it and the shuttle is near (or docked), our bots weld its doors shut; the guards look for him through
/// the rest of the sub, cannot get in, and leave empty-handed. The doors are freed when they are gone — or at once if the room floods or
/// burns.
/// </summary>
internal static class Hideout
{
    internal static Hull? Room { get; private set; }
    private static readonly List<Door> doors = new();
    private static readonly HashSet<Door> welded = new();

    internal static bool Shut => welded.Count > 0;

    /// <summary>Round over: forgets everything (the level is gone with its doors).</summary>
    internal static void Clear()
    {
        Room = null;
        doors.Clear();
        welded.Clear();
    }

    /// <summary>Behind welded doors: nobody sees him.</summary>
    internal static bool Hides(Character c) => Shut && Room is not null && c.CurrentHull == Room;

    /// <summary>The doors of a room if they close it off completely; null if it has an open passage, a way outside, or none at all.</summary>
    private static List<Door>? DoorsOf(Hull hull)
    {
        var found = new List<Door>();
        foreach (var gap in Gap.GapList)
        {
            if (!gap.linkedTo.Contains(hull)) continue;
            if (gap.ConnectedDoor is { } door)
            {
                if (!gap.IsRoomToRoom || door.IsBroken || !door.CanBeWelded) return null;
                found.Add(door);
            }
            else if (gap.IsRoomToRoom) return null;
        }
        return found.Count is > 0 and <= 3 ? found : null;
    }

    /// <summary>Picks the room and tells the crew. Without a fit room the wanted man is on his own.</summary>
    internal static void Call(Submarine us, List<Character> wanted, string whose)
    {
        Clear();
        var hatch = KomarikVisit.OurTopPort(us)?.Item.WorldPosition ?? us.WorldPosition;
        var best = Inspection.Rooms(us)
            .Where(h => h.Rect.Width >= 120 && h.WaterPercentage < 5 && h.FireSources.Count == 0
                && !Item.ItemList.Any(i => i.CurrentHull == h && (i.GetComponent<Reactor>() is not null || i.GetComponent<Steering>() is not null)))
            .Select(h => (Hull: h, Doors: DoorsOf(h)))
            .Where(x => x.Doors is not null && x.Doors.All(d => !d.HasIntegratedButtons || wanted.All(w => d.HasAccess(w))))
            .OrderBy(x => x.Doors!.Count).ThenByDescending(x => Vector2.DistanceSquared(x.Hull.WorldPosition, hatch)).FirstOrDefault();
        var names = string.Join(", ", wanted.Select(w => w.Name));
        if (best.Hull is null)
        {
            Ustav.Banner($"Арестный челнок {whose} идёт за: {names}. Глухого отсека на лодке нет — прячьтесь подальше от люка.");
            return;
        }
        Room = best.Hull;
        doors.AddRange(best.Doors!);
        Ustav.Banner($"Арестный челнок {whose} идёт за: {names}. Спрячьтесь в отсеке «{Room.DisplayName}» — двери заварим.");
        (Security.Bots().FirstOrDefault(b => !b.IsDead && !b.IsIncapacitated) ?? Captain.Bot())?.Report(
            $"{names} — в отсек «{Room.DisplayName}», живо! Заварим двери, пока не уйдут.", channel: Channel.Emergency,
            identifier: "ntcslogistics.hideout".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    /// <param name="near">The shuttle is close or docked: time to shut the doors.</param>
    internal static void Update(List<Character> wanted, List<Character> guards, bool near, Action<string, Color?> print)
    {
        if (Room is not { Removed: false } room) return;
        var inside = wanted.Any(w => !w.IsDead && !w.Removed && w.CurrentHull == room);
        if (Shut && (!inside || room.WaterPercentage > 25 || room.FireSources.Count > 0)) { Release(print); return; }
        if (!inside || !near || room.WaterPercentage > 25 || room.FireSources.Count > 0) return;
        if (guards.Any(g => !g.IsDead && g.CurrentHull == room)) return;   // too late: they are in
        var first = !Shut;
        foreach (var d in doors)
        {
            if (d.Item.Removed || welded.Contains(d)) continue;
            if (d.IsOpen) { d.TrySetState(open: false, isNetworkMessage: false, sendNetworkMessage: true); continue; }   // welded at the next look
            d.Stuck = 100;
            if (d.IsStuck) welded.Add(d);
        }
        if (first && Shut)
        {
            print($"укрытие: двери отсека «{room.DisplayName}» заварены", Color.LightGreen);
            foreach (var w in wanted.Where(w => w.CurrentHull == room)) Ustav.Notice(w, "Двери заварены. Сиди тихо, пока они не уйдут.");
        }
    }

    internal static void Release(Action<string, Color?> print)
    {
        if (!Shut) return;
        foreach (var d in welded.Where(d => !d.Item.Removed)) d.Stuck = 0;
        welded.Clear();
        print("укрытие: двери снова открываются", Color.LightGreen);
    }
}
