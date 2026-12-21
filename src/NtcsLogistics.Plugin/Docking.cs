using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Docking at the outpost at the end of the route. The ports are chosen the way the game chooses them when a round starts docked:
/// on the sub, a vertical port on its top half — the one marked "main docking port", otherwise the one nearest the sub's centre
/// line; on the outpost, a free vertical port (the main one if marked). Then two moves with the autopilot's hold-position control:
/// first across (X) to a point 10 m straight below the outpost's port, then slowly straight up (Y) until the ports meet, and dock.
/// </summary>
internal static class Docking
{
    /// <summary>Within 50 m of the docking position the navigator hands the helm to this.</summary>
    private const float StartDistance = 5000;
    /// <summary>The "below the port" point: 10 m under the docking position.</summary>
    private const float Below = 1000;
    private const float AlignX = 40, AlignY = 150;

    private enum Phase { None, Request, Across, Up }
    private static Phase phase;
    private static double requestedAt;
    private static DockingPort? mine, theirs;

    internal static bool Active => phase != Phase.None;

    internal static void Reset()
    {
        phase = Phase.None;
        mine = theirs = null;
    }

    /// <summary>True while docking is under way (the navigator then leaves the helm settings alone).</summary>
    internal static bool Update(Character nav, Steering steering, Submarine sub, Action<string, Color?> print)
    {
        if (Level.Loaded is not { Type: LevelData.LevelType.LocationConnection, EndOutpost: { } outpost }) { Reset(); return false; }
        if (sub.DockedTo.Contains(outpost)) { Reset(); return false; }

        mine ??= SubPort(sub);
        theirs ??= OutpostPort(outpost);
        if (mine is null || theirs is null) { Reset(); return false; }

        var dockPos = DockingPort.GetSubPositionForDockingFromBelow(mine, theirs);
        var offset = sub.WorldPosition - dockPos;
        if (phase == Phase.None)
        {
            if (offset.Length() > StartDistance) return false;
            // Art. 26: identification codes, purpose, crew, cargo, no infection or damage — then art. 28: docking only by the
            // Командарм's order.
            phase = Phase.Request;
            requestedAt = Timing.TotalTime;
            var crew = Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine == sub);
            var infected = Character.CharacterList.Any(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine == sub
                && (c.CharacterHealth?.GetAfflictionStrengthByIdentifier("huskinfection".ToIdentifier()) ?? 0) > 0);
            var leaks = Gap.GapList.Any(g => !g.IsRoomToRoom && g.Open > 0 && g.Submarine == sub && g.ConnectedDoor is null);
            nav.Report($"Станция, я «{Ustav.CallSign(sub)}», код {Ustav.Code(sub)}. Цель — швартовка. Экипаж — {crew}. Груз — штатный. "
                + (infected ? "Внимание: на борту признаки заражения. " : "Признаков заражения нет. ") + (leaks ? "Есть пробоины." : "Аварий нет."),
                identifier: "ntcslogistics.dockcode".ToIdentifier(), minDurationBetweenSimilar: 30);
            nav.Report("Командарм, прошу разрешения на стыковку.", delay: 3, identifier: "ntcslogistics.dockask".ToIdentifier(), minDurationBetweenSimilar: 30);
            if (Captain.Bot() is { } captain)
                captain.Report("Стыковку разрешаю. Повышенная готовность на время стыковки: шлюз, связь, досмотр.", delay: 6,
                    identifier: "ntcslogistics.dockok".ToIdentifier(), minDurationBetweenSimilar: 30);
            print($"{nav.Name}, штурман: стыковка — наш узел «{mine.Item.Name}» ({(int)mine.Item.Position.X}, {(int)mine.Item.Position.Y}), узел станции «{theirs.Item.Name}»", Color.LightBlue);
        }

        switch (phase)
        {
            case Phase.Request:
                // The bot Командарм answers at once; a player Командарм has 15 s to stop it (ntcslog nav off).
                Hold(steering, sub.WorldPosition);
                if (Timing.TotalTime - requestedAt > (Captain.Bot() is null ? 15 : 8))
                {
                    phase = Phase.Across;
                    nav.Report("Принял. Встаю под стыковочный узел.", identifier: "ntcslogistics.dockstart".ToIdentifier(), minDurationBetweenSimilar: 30);
                }
                break;

            case Phase.Across:
                Hold(steering, dockPos - new Vector2(0, Below));
                if (Math.Abs(offset.X) < AlignX && Math.Abs(offset.Y + Below) < AlignY && sub.Velocity.Length() < 0.5f)
                {
                    phase = Phase.Up;
                    nav.Report("Под узлом, по оси совмещён. Подъём.", identifier: "ntcslogistics.dockup".ToIdentifier(), minDurationBetweenSimilar: 30);
                }
                break;

            case Phase.Up:
                Hold(steering, dockPos);
                // Drifted sideways on the way up: back below the port and again.
                if (Math.Abs(offset.X) > AlignX * 3) { phase = Phase.Across; break; }
                var gap = theirs.Item.WorldPosition - mine.Item.WorldPosition;
                if (Math.Abs(gap.X) < AlignX && Math.Abs(gap.Y) < AlignY + theirs.DockedDistance)
                {
                    mine.Dock(theirs);
                    Esteem.Deed(nav, 2, "dock", "чисто пришвартовался", everyone: true, cap: 4);
                    nav.Report("Стыковка завершена. Командарм, доклад: пришвартованы.", identifier: "ntcslogistics.docked".ToIdentifier(), minDurationBetweenSimilar: 30);
                    print($"{nav.Name}, штурман: пристыковались", Color.LightGreen);
                    Reset();
                }
                break;
        }
        return Active;
    }

    /// <summary>The autopilot's hold-position control pulls the sub to the point and slows down as it gets close.</summary>
    private static void Hold(Steering steering, Vector2 point)
    {
        steering.AutoPilot = true;
        steering.SetMaintainPosition();
        steering.PosToMaintain = point;
    }

    /// <summary>The port of ours our navigator docks to stations with (the sub's main top port, else the top port nearest its middle).</summary>
    internal static DockingPort? SubPort(Submarine sub)
    {
        DockingPort? best = null;
        var closest = float.MaxValue;
        foreach (var port in DockingPort.List)
        {
            if (port.IsHorizontal || port.Docked || port.Item.Submarine != sub) continue;
            if (port.Item.WorldPosition.Y < sub.WorldPosition.Y) continue;   // on the top of the sub
            var dist = Math.Abs(port.Item.WorldPosition.X - sub.WorldPosition.X);
            if ((best is null || dist < closest || port.MainDockingPort) && best is not { MainDockingPort: true })
            {
                best = port;
                closest = dist;
            }
        }
        return best;
    }

    private static DockingPort? OutpostPort(Submarine outpost) => DockingPort.List
        .Where(p => !p.IsHorizontal && !p.Docked && p.Item.Submarine == outpost)
        .OrderBy(p => p.MainDockingPort ? 0 : 1)
        .FirstOrDefault();
}
