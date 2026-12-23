using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// A real breach: a hole in an outer wall of the sub that lets water into one of its rooms. A wall section outside every room (the
/// Legat has hull plating past its rooms) still opens a «gap» when it is hit, but no water comes in and the game's own leak fixing
/// refuses it (no room behind it) — counting it kept the mechanics under a «fix leaks» order with nothing they could weld: they went
/// and stood («Пробоина в «»»), and «Полная боевая готовность — пробоин 3» stayed up.
/// </summary>
internal static class Leaks
{
    internal static bool Real(Gap g, Submarine? sub) => !g.Removed && g.Submarine == sub && !g.IsRoomToRoom && g.Open > 0 && g.ConnectedDoor is null
        && g.ConnectedWall is { MaxHealth: > 0 } && g.linkedTo.Any(l => l is Hull);
}
