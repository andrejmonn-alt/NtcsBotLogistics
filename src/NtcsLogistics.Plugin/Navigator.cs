using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The navigator: an assistant bot at the helm. He sails the sub to the points of the active missions (the labels on the sonar),
/// nearest first, and holds position at each until the mission's label there disappears; when none are left, he heads for the
/// level's destination. He holds position while any of the crew is outside, reports monsters on the sonar, and never touches the
/// helm while a player steers or when a player has given him another order. Never at an outpost.
/// </summary>
internal static class Navigator
{
    private const string Job = "assistant";
    private const float Interval = 2;
    /// <summary>Within 25 m of a mission point the sub has arrived.</summary>
    private const float Arrive = 2500;
    /// <summary>Monsters within 80 m are reported.</summary>
    private const float ContactRange = 8000;

    internal static bool Enabled = true;

    private static float timer;
    private static string mode = "";
    private static Vector2? target;
    private static string targetLabel = "";
    private static float stuckSeconds;
    private static readonly Dictionary<Character, double> reported = new();

    internal static Character? Bot() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(Job))
        .OrderBy(c => c.ID).FirstOrDefault();

    internal static void Reset()
    {
        Docking.Reset();
        mode = "";
        target = null;
        stuckSeconds = 0;
        reported.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (!Enabled || Submarine.MainSub is not { } sub || Level.Loaded is null || Level.IsLoadedOutpost || Outpost.Docked()) return;
        if (Bot() is not { } nav) return;
        var steering = Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<Steering>()).FirstOrDefault(s => s is not null);
        if (steering is null) return;

        ReportContacts(nav, sub);

        // A player at the helm, or a player's own order for the navigator: hands off.
        if (Character.CharacterList.Any(c => !c.IsBot && !c.IsDead && c.SelectedItem == steering.Item)) return;
        if (nav.CurrentOrders is { } orders && orders.Any(o => o.Identifier != "dismissed" && o.Identifier != "steer")) return;

        var (wanted, point, label) = Decide(sub);
        // No mission points left and the outpost ahead: docking takes the helm (checked twice a second while it runs).
        if (wanted == "destination" && Docking.Update(nav, steering, sub, print))
        {
            timer = 0.5f;
            mode = "docking";
            return;
        }
        if (wanted != "destination") Docking.Reset();
        Apply(nav, steering, sub, wanted, point, label, print);
    }

    /// <summary>What to do now: hold (crew outside, or at a mission point), go to a mission point, or go to the destination.</summary>
    private static (string Mode, Vector2? Point, string Label) Decide(Submarine sub)
    {
        if (Rkkf.HoldUs) return ("hold", null, "переговоры и стыковка челнока РККФ");
        if (CrewOutside(sub) is { } diver) return ("hold", null, $"{diver.Name} снаружи");

        // Only the missions the crew took: not the automatic side objectives the game adds by itself (passing civilian or
        // faction subs, encounters) — their sonar markers are not our task.
        var points = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
            .Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && !m.Completed)
            .SelectMany(m => m.SonarLabels.Select(l => (Pos: l.Position, Label: l.Label.Value is { Length: > 0 } t ? t : m.Name.Value)))
            .Where(p => Hull.FindHull(p.Pos, null, useWorldCoordinates: true)?.Submarine is not { } on || on != sub) // a cargo carried aboard
            .ToList();
        if (points.Count == 0) return ("destination", null, "");

        // Holding at a point: stay while a label is still there.
        if (mode == "point-hold" && target is { } held && points.Any(p => Vector2.Distance(p.Pos, held) < 1500)) return ("point-hold", held, targetLabel);

        var next = points.OrderBy(p => Vector2.DistanceSquared(p.Pos, sub.WorldPosition)).First();
        var close = Vector2.Distance(next.Pos, sub.WorldPosition) < Arrive || Vector2.Distance(OnMainPath(next.Pos), sub.WorldPosition) < 1500;
        // The autopilot stops short when the point is inside rock: slow for 30 s within 60 m counts as arrived too.
        stuckSeconds = sub.Velocity.Length() < 0.5f ? stuckSeconds + Interval : 0;
        if (close || (stuckSeconds > 30 && Vector2.Distance(next.Pos, sub.WorldPosition) < 6000)) return ("point-hold", next.Pos, next.Label);
        return ("point-go", next.Pos, next.Label);
    }

    /// <summary>
    /// The autopilot follows the level's main passage and will not turn off it into side caves, so a mission point is approached
    /// at the main-passage waypoint nearest to it (the point itself when there is none).
    /// </summary>
    private static Vector2 OnMainPath(Vector2 point) => WayPoint.WayPointList
        .Where(w => w.Submarine is null && w.Tunnel is { Type: Level.TunnelType.MainPath })
        .Select(w => w.WorldPosition)
        .DefaultIfEmpty(point)
        .OrderBy(p => Vector2.DistanceSquared(p, point))
        .First();

    private static Character? CrewOutside(Submarine sub) => Character.CharacterList.FirstOrDefault(c => c.IsHuman && !c.IsDead && c.IsOurCrew()
        && c.Submarine is null && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 30000);

    private static void Apply(Character nav, Steering steering, Submarine sub, string wanted, Vector2? point, string label, Action<string, Color?> print)
    {
        var option = wanted switch { "point-go" => "navigatetactical", "destination" => "navigatetodestination", _ => "maintainposition" };
        var changed = wanted != mode || (point is { } p && target is { } t && Vector2.Distance(p, t) > 500) || (point is null) != (target is null);

        // The destination is set here on every tick, not left to the bot: an order not given by a player does not let the AI pilot
        // change the destination ("override"), so on his own he would only keep holding wherever the sub was.
        switch (option)
        {
            case "maintainposition":
                if (changed) steering.PosToMaintain = null;   // hold where the sub is now, not at the point (it may be inside a wall)
                steering.SetMaintainPosition();
                break;
            case "navigatetactical" when point is { } go:
                if (changed) steering.SetMaintainPosition();  // resets the tactical flag, so the new target gets a fresh path
                steering.SetDestinationTactical(OnMainPath(go));
                break;
            case "navigatetodestination":
                steering.SetDestinationLevelEnd();
                break;
        }
        if (nav.CurrentOrders?.Any(o => o.Identifier == "steer" && o.Option == option) != true
            && OrderPrefab.Prefabs.TryGet("steer".ToIdentifier(), out var prefab))
        {
            nav.SetOrder(new Order(prefab, option.ToIdentifier(), steering.Item, steering).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
        }
        if (!changed) return;

        var line = wanted switch
        {
            "point-go" => $"Идём к точке задания «{label}», {(int)(Vector2.Distance(point!.Value, sub.WorldPosition) / 100)} м.",
            "point-hold" => $"На точке «{label}». Держу позицию, пока задание там не выполнено.",
            "destination" => mode is "point-hold" or "point-go" ? "Точек заданий больше нет — идём к пункту назначения." : "Идём к пункту назначения.",
            _ => $"Стоим: {label}.",
        };
        nav.Report(line, identifier: "ntcslogistics.nav".ToIdentifier(), minDurationBetweenSimilar: 1);
        print($"{nav.Name}, штурман: {line}", Color.LightBlue);
        mode = wanted;
        target = point;
        targetLabel = label;
        stuckSeconds = 0;
    }

    /// <summary>Monsters on the sonar within 80 m: once a minute and a half per monster.</summary>
    private static void ReportContacts(Character nav, Submarine sub)
    {
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => c.IsHostile()))
        {
            var diff = c.WorldPosition - sub.WorldPosition;
            var dist = diff.Length();
            if (dist > ContactRange || (reported.TryGetValue(c, out var at) && now - at < 90)) continue;
            reported[c] = now;
            var side = (diff.X >= 0 ? "справа" : "слева") + (Math.Abs(diff.Y) > 500 ? (diff.Y > 0 ? ", сверху" : ", снизу") : "");
            nav.Report($"Контакт на сонаре: {Ustav.ContactName(c)}, {(int)(dist / 100)} м, {side}.", identifier: $"ntcslogistics.contact.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        }
        foreach (var gone in reported.Keys.Where(c => c.Removed || c.IsDead).ToList()) reported.Remove(gone);
    }

    internal static string Describe()
    {
        var nav = Bot();
        return nav is null ? "в экипаже нет бота-помощника (штурмана)"
            : $"штурман {nav.Name}: {(Enabled ? "включён" : "выключен")}, режим «{(mode == "" ? "ещё не выбран" : mode)}»{(targetLabel is { Length: > 0 } ? $", точка «{targetLabel}»" : "")}";
    }
}
