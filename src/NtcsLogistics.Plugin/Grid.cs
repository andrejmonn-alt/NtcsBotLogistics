using Barotrauma;
using Barotrauma.Items.Components;

namespace NtcsLogistics;

/// <summary>
/// The sub in distress (rooms flooded, or the electricity down) and the order in which her grid is brought back. The Legat's wiring is a
/// tree: everything hangs on one junction box by the reactor, then on two behind it. In the round of 27 Dec all 17 stood at 0% and the
/// engineers took them in no order at all — for twenty minutes the engines got nothing, whatever they mended. Now: from the reactor outwards.
/// </summary>
internal static class Grid
{
    private static readonly Dictionary<Item, int> steps = new();
    private static Submarine? of;
    private static double stepsAt = -100, crisisAt = -100;
    private static bool crisis;

    internal static void Reset()
    {
        steps.Clear();
        of = null;
        stepsAt = crisisAt = -100;
        crisis = false;
    }

    internal static bool IsBox(Item i) => i.GetComponent<PowerTransfer>() is not null;
    internal static bool IsCapacitor(Item i) => i.Prefab.Identifier.Value.Contains("supercapacitor");

    /// <summary>How many devices of the grid lie between the reactor and this one, by the wires (broken ones count: the wires are there).</summary>
    internal static int Steps(Submarine sub, Item item)
    {
        var now = Timing.TotalTime;
        if (of != sub || now < stepsAt || now - stepsAt > 15)
        {
            of = sub;
            stepsAt = now;
            steps.Clear();
            var queue = new Queue<Item>();
            if (SubCache.GetReactorContainer(sub)?.Item is { Removed: false } reactor) { steps[reactor] = 0; queue.Enqueue(reactor); }
            while (queue.Count > 0)
            {
                var at = queue.Dequeue();
                foreach (var c in at.Connections ?? [])
                {
                    if (!c.IsPower) continue;
                    foreach (var r in c.Recipients)
                    {
                        if (r?.Item is not { Removed: false } next || !r.IsPower || steps.ContainsKey(next)) continue;
                        steps[next] = steps[at] + 1;
                        // Only what passes the power on leads further.
                        if (IsBox(next) || next.GetComponent<PowerContainer>() is not null) queue.Enqueue(next);
                    }
                }
            }
        }
        return steps.TryGetValue(item, out var n) ? n : 99;
    }

    /// <summary>More than a quarter of the rooms' volume under water (ballast not counted), or three junction boxes dead and more.</summary>
    internal static bool Crisis
    {
        get
        {
            var now = Timing.TotalTime;
            if (now >= crisisAt && now - crisisAt < 2) return crisis;
            crisisAt = now;
            crisis = false;
            if (Submarine.MainSub is not { } sub) return false;
            float water = 0, volume = 0;
            foreach (var h in SubCache.GetHulls(sub))
            {
                if (h.Removed || h.IsWetRoom || (h.RoomName ?? "").Contains("ballast", StringComparison.OrdinalIgnoreCase)) continue;
                water += Math.Min(h.WaterVolume, h.Volume);
                volume += h.Volume;
            }
            crisis = volume > 0 && water / volume > 0.25f
                || SubCache.GetRepairables(sub).Count(r => !r.Item.Removed && r.Item.Condition <= 0 && IsBox(r.Item)) >= 3;
            return crisis;
        }
    }

    /// <summary>It stands in water up to the middle of the room and more: an engine there loses 1% a second, mending it is for nothing.</summary>
    internal static bool Drowned(Item i) => i.CurrentHull is { WaterPercentage: > 45 };
}
