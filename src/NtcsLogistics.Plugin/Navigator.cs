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
    private const float Arrive = 1200;
    /// <summary>Monsters within 80 m are reported.</summary>
    private const float ContactRange = 8000;

    internal static bool Enabled = true;

    private static float timer;
    private static string mode = "";
    private static Vector2? target;
    private static string targetLabel = "";
    private static float stuckSeconds;
    /// <summary>After hitting the rocks while closing in on a point: no closing in for 2 minutes — hold where it is.</summary>
    private static double noCloseUntil;

    /// <summary>The sub hit the rocks (from the ship's log): while closing in, stop at once and hold.</summary>
    internal static void OnImpact()
    {
        if (mode != "point-close") return;
        noCloseUntil = Timing.TotalTime + 120;
        Rkkf.Log("штурман: удар о скалы при подходе к точке — стоп, держу позицию, к точке больше не лезу", Color.Orange);
    }

    /// <summary>
    /// Is the water between the sub and (8 m short of) the point free of rock? Three rays — the middle and near the top and bottom
    /// of the hull — against the level's walls. The old close-in went in a straight line through the cave wall: at 2000 m the
    /// sub hit the rocks twice, 18 breaches, the whole crew dead in seconds.
    /// </summary>
    private static bool Clear(Submarine sub, Vector2 point)
    {
        var to = point - sub.WorldPosition;
        if (to.LengthSquared() < 1) return true;
        var end = point - Vector2.Normalize(to) * 800;
        var half = sub.Borders.Height * 0.4f;
        foreach (var off in new[] { 0f, half, -half })
        {
            var a = FarseerPhysics.ConvertUnits.ToSimUnits(sub.WorldPosition + new Vector2(0, off));
            var b = FarseerPhysics.ConvertUnits.ToSimUnits(end + new Vector2(0, off));
            if (Submarine.PickBody(a, b, collisionCategory: Physics.CollisionLevel) is not null) return false;
        }
        return true;
    }
    private static readonly Dictionary<Character, double> reported = new();

    /// <summary>Under way to a mission point: the mechanics wait aboard (going out would make him stop and hold for them short of it).</summary>
    internal static bool Approaching => Enabled && mode is "point-go" or "point-close" && Bot() is not null;

    /// <summary>
    /// Who steers: the navigator; with him dead or down (or none aboard), the captain takes the helm himself — on the Legat the
    /// navigator Katerina Chapman lay dying and the sub drifted under Moloch with nobody at the wheel. Given the order the navigator
    /// gets back, the game dismisses the captain from the helm by itself.
    /// </summary>
    internal static Character? Bot() => Own() ?? Captain.Bot();

    private static Character? Own() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(Job))
        .OrderBy(c => c.ID).FirstOrDefault();

    private static ushort helm;

    /// <summary>Says aloud when the helm changes hands between the navigator and the captain.</summary>
    private static void HandOver(Character nav, Action<string, Color?> print)
    {
        if (helm == nav.ID) return;
        var first = helm == 0;
        helm = nav.ID;
        if (nav.HasJob(Job))
        {
            if (!first) Ustav.Report(nav, "Штурман на месте, принимаю штурвал.", Ustav.ChannelOf(nav), identifier: "ntcslogistics.helm".ToIdentifier(), minDurationBetweenSimilar: 30);
            return;
        }
        Ustav.Report(nav, "Штурмана нет — управление судном принимаю на себя.", Ustav.ChannelOf(nav), identifier: "ntcslogistics.helm".ToIdentifier(), minDurationBetweenSimilar: 30);
        print($"{nav.Name}: штурмана нет — капитан за штурвалом", Color.LightBlue);
    }

    internal static void Reset()
    {
        Docking.Reset();
        mode = "";
        target = null;
        helm = 0;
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

        // The bridge on fire, without air or flooding: nobody stands at the helm — he leaves (the game's own flight and fire-fighting
        // take over) and the autopilot keeps the last course. Captain Chaney took the wheel in the burning navigation room at 22:34 and
        // burned there within 40 s, after the navigator (Legat-3).
        if (HelmUnsafe(steering, nav))
        {
            LeaveHelm(nav, steering, print);
            return;
        }
        bridgeAbandoned = false;
        HandOver(nav, print);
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

    private static bool bridgeAbandoned;

    private static bool HelmUnsafe(Steering steering, Character nav) => steering.Item.CurrentHull is { } bridge
        && (bridge.FireSources.Count > 0 || bridge.OxygenPercentage < 25 && !nav.IsProtectedFromPressure
            || bridge.WaterPercentage > 60 && nav.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear) is null);

    private static void LeaveHelm(Character nav, Steering steering, Action<string, Color?> print)
    {
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.IsOurCrew()))
        {
            if (c.CurrentOrders?.FirstOrDefault(o => o.Identifier == "steer" && o.OrderGiver is null) is { } order)
                c.SetOrder(order.GetDismissal(), isNewOrder: true, speak: false, force: true);
            if (c.SelectedItem == steering.Item) c.SelectedItem = null;
        }
        if (bridgeAbandoned) return;
        bridgeAbandoned = true;
        var why = steering.Item.CurrentHull is { FireSources.Count: > 0 } ? "пожар" : steering.Item.CurrentHull is { WaterPercentage: > 60 } ? "вода" : "нет воздуха";
        Ustav.Report(nav, $"В навигационной {why} — оставляю штурвал, автопилот держит курс. Потушить и доложить!", Channel.Emergency,
            identifier: "ntcslogistics.helmleft".ToIdentifier(), minDurationBetweenSimilar: 30);
        print($"штурман: в навигационной {why} — у штурвала никого, автопилот держит курс", Color.Orange);
    }

    /// <summary>What to do now: hold (crew outside, or at a mission point), go to a mission point, or go to the destination.</summary>
    private static (string Mode, Vector2? Point, string Label) Decide(Submarine sub)
    {
        if (Rkkf.HoldUs) return ("hold", null, "переговоры и стыковка (РККФ или патруль Коалиции)");
        if (CrewOutside(sub) is { } diver) return ("hold", null, $"{diver.Name} снаружи");

        // Only the missions the crew took: not the automatic side objectives the game adds by itself (passing civilian or
        // faction subs, encounters) — their sonar markers are not our task.
        var points = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
            .Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && !m.Completed)
            .SelectMany(m => m.SonarLabels.Select(l => (Pos: l.Position, Label: l.Label.Value is { Length: > 0 } t ? t : m.Name.Value, Standoff: m.GetType().Name == "MonsterMission")))
            .Where(p => Hull.FindHull(p.Pos, null, useWorldCoordinates: true)?.Submarine is not { } on || on != sub) // a cargo carried aboard
            .ToList();
        if (points.Count == 0) return ("destination", null, "");

        // Holding at a point: stay while a label is still there.
        if (mode == "point-hold" && target is { } held && points.Any(p => Vector2.Distance(p.Pos, held) < 1500)) return ("point-hold", held, targetLabel);

        var next = points.OrderBy(p => Vector2.DistanceSquared(p.Pos, sub.WorldPosition)).First();
        // Closing in: keep to the point chosen (with several labels — mines — the nearest kept changing, and he re-announced it every 4 s).
        if (mode == "point-close" && target is { } chosen && points.Where(p => Vector2.Distance(p.Pos, chosen) < 1500).Select(p => (p.Pos, p.Label, p.Standoff)).FirstOrDefault() is { Label: not null } same)
            next = same;
        var dist = Vector2.Distance(next.Pos, sub.WorldPosition);
        stuckSeconds = sub.Velocity.Length() < 0.3f ? stuckSeconds + Interval : 0;
        // A monster to kill (mines too): never close in — stop 35 m off and let the guns work.
        if (next.Standoff && dist < 3500) return ("point-hold", next.Pos, next.Label);
        // Just hit the rocks closing in, or rock between us and the point: hold here, the divers swim the rest.
        if ((mode == "point-close" || dist < 8000) && Timing.TotalTime < noCloseUntil) return ("point-hold", next.Pos, next.Label);
        if (mode == "point-close" && !Clear(sub, next.Pos))
        {
            Rkkf.Log($"штурман: до точки «{next.Label}» скалы — дальше не иду, держу позицию ({(int)(dist / 100)} м)", Color.Orange);
            noCloseUntil = Timing.TotalTime + 60;
            return ("point-hold", next.Pos, next.Label);
        }
        // At the point (12 m), or wedged on the way in for 15 s: hold there.
        if (dist < Arrive || (mode == "point-close" && stuckSeconds > 15)) return ("point-hold", next.Pos, next.Label);
        // At the main passage next to the point (within 50 m of its passage waypoint — the autopilot often stops well short of it),
        // or stopped on the way there for 10 s: from there straight in towards the point itself, slowly (the autopilot will not leave
        // the passage). Before, he went in only within 15 m of the waypoint, and a sub that stopped 20+ m off sat there for good,
        // still "on the way", 100+ m from the point.
        if (mode == "point-close") return ("point-close", next.Pos, next.Label);
        if (Vector2.Distance(OnMainPath(next.Pos), sub.WorldPosition) < 5000 || (mode == "point-go" && stuckSeconds > 10))
        {
            stuckSeconds = 0;   // a fresh count for getting wedged on the way in
            if (next.Standoff || !Clear(sub, next.Pos)) return ("point-hold", next.Pos, next.Label);
            return ("point-close", next.Pos, next.Label);
        }
        if (stuckSeconds > 30 && dist < 6000) return ("point-hold", next.Pos, next.Label);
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
            case "maintainposition" when wanted == "point-close" && point is { } closeIn:
                // Hold-position control towards a point 10 m short of the mission point: it slows down as it gets there.
                // A crawl: the held position is moved only 6 m ahead every 2 s (it used to be the point itself, so the sub ran at it at full
                // speed). Stops 8 m short.
                var toward = closeIn - sub.WorldPosition;
                steering.SetMaintainPosition();
                steering.PosToMaintain = toward.Length() > 800 ? sub.WorldPosition + Vector2.Normalize(toward) * Math.Min(600, toward.Length() - 800) : sub.WorldPosition;
                break;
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
            "point-close" => $"У точки «{label}»: схожу с прохода, подхожу ближе малым ходом.",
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
            Ustav.Collect("contacts", nav, Ustav.ChannelOf(nav), "Контакты на сонаре: ", $"{Ustav.ContactName(c)}, {(int)(dist / 100)} м, {side}");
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
