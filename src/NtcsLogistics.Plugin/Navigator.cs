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
    private static System.Reflection.FieldInfo? monstersField;
    private static bool monstersLooked;

    /// <summary>The creatures a monster mission was given for (the game keeps them in a private list), or null if it cannot be read.</summary>
    private static IEnumerable<Character>? MissionMonsters(Mission mission)
    {
        if (!monstersLooked)
        {
            monstersLooked = true;
            monstersField = mission.GetType().GetField("allMonsters", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        }
        try { return monstersField?.GetValue(mission) as IEnumerable<Character>; }
        catch { return null; }
    }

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
    internal static bool Approaching => Enabled && (mode is "point-go" or "point-close" || covering is not null) && Bot() is not null;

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
        maneuverPoint = null;
        berth = null;
        minesFor = 0;
        mode = "";
        stay = null;
        covering = null;
        noCoverUntil = 0;
        target = null;
        helm = 0;
        stuckSeconds = 0;
        given.Clear();
        mineHeld.Clear();
        givenPrey.Clear();
        preyFor = 0;
        progress = null;
        farHold = 0;
        idleSince = double.MaxValue;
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

        atHelm = Character.CharacterList.Any(c => !c.IsDead && c.SelectedItem == steering.Item);
        if (Alongside(nav, steering, sub, print)) return;
        var (wanted, point, label) = Decide(sub);
        if (NoWay(nav, sub, wanted, point, label, print)) (wanted, point, label) = Decide(sub);
        // The way to the point comes first. The hull is turned for the guns only when the creature is the task itself and we already
        // stand by it: in the round of 25 December the Legat turned after every pentalith within 60 m and made 43 m in ten minutes
        // (20:33–20:44), and then, left alone, 600 m in four. A chance creature: the guns shoot on the way, the sub keeps going.
        if (hunting && wanted == "point-hold")
        {
            if (Maneuver(nav, steering, sub, print)) return;
        }
        else
        {
            EndManeuver(print, null);
            if (wanted == "point-hold" && point is { } at) { if (CoverOre(nav, steering, sub, at, label, print)) return; }
            else covering = null;
        }
        // No mission points left and the outpost ahead: docking takes the helm (checked twice a second while it runs).
        if (wanted == "destination" && Docking.Update(nav, steering, sub, print))
        {
            timer = 0.5f;
            mode = "docking";
            return;
        }
        if (wanted != "destination") Docking.Reset();
        Apply(nav, steering, sub, wanted, point, label, print);
        Nudge(nav, steering, print);
        Status(nav, steering, sub, print);
    }

    private static double idleSince = double.MaxValue;
    private static double modeSince;
    private static bool atHelm;

    /// <summary>
    /// The steer order given, and he stands idle away from the helm: the order is given afresh (dismissed first, so the game builds a
    /// new objective for it). Round 8: «за штурвалом никого (… — idle)» for a minute and a half from the start, the order in his list
    /// all the while; the autopilot drove the sub without him.
    /// </summary>
    private static void Nudge(Character nav, Steering steering, Action<string, Color?> print)
    {
        var idle = nav.SelectedItem != steering.Item && nav.AIController is HumanAIController ai
            && ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle;
        if (!idle) { idleSince = double.MaxValue; return; }
        var now = Timing.TotalTime;
        if (idleSince == double.MaxValue) { idleSince = now; return; }
        if (now - idleSince < 15) return;
        idleSince = now;
        if (nav.CurrentOrders?.FirstOrDefault(o => o.Identifier == "steer") is not { } order) return;
        nav.SetOrder(order.GetDismissal(), isNewOrder: true, speak: false, force: true);
        nav.SetOrder(new Order(order.Prefab, order.Option, steering.Item, steering).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
            isNewOrder: true, speak: false, force: true);
        print($"штурман: {nav.Name} стоял без дела, штурвал свободен — приказ «к штурвалу» отдан заново", Color.LightBlue);
    }

    private static double statusAt;

    /// <summary>
    /// Every 30 s in the log: what he is doing, how far the point is, how fast the sub goes and who stands at the helm — round 7 left
    /// nothing to say why the Legat stood still for minutes.
    /// </summary>
    private static void Status(Character nav, Steering steering, Submarine sub, Action<string, Color?> print)
    {
        if (Timing.TotalTime - statusAt < 30) return;
        statusAt = Timing.TotalTime;
        var at = Character.CharacterList.FirstOrDefault(c => !c.IsDead && c.SelectedItem == steering.Item);
        if (sub.Velocity.Length() < 0.3f && mode is not ("point-hold" or "hold"))
        {
            var engines = SubCache.GetRepairables(sub).Select(r => r.Item).Where(i => !i.Removed && i.Submarine == sub && i.GetComponent<Engine>() is not null)
                .Select(i => $"«{i.Name}» {i.ConditionPercentage:0}%, питание {(i.GetComponent<Engine>()!.Voltage):0.0}, тяга {i.GetComponent<Engine>()!.Force:0}, вода {i.CurrentHull?.WaterPercentage ?? 0:0}%");
            print($"штурман: стоим — {string.Join("; ", engines)}; воды в лодке {SubCache.GetHulls(sub).Where(h => !h.IsWetRoom).Select(h => h.WaterPercentage).DefaultIfEmpty(0).Average():0}%; терминал {steering.Item.ConditionPercentage:0}%", null);
        }
        var to = target is { } t ? $", до точки {(int)(Vector2.Distance(t, sub.WorldPosition) / 100)} м" : "";
        print($"штурман: режим «{mode}»{(targetLabel is { Length: > 0 } ? $" («{targetLabel}»)" : "")}{to}, скорость {sub.Velocity.Length():0.0}, за штурвалом: {(at is null ? $"никого ({nav.Name} — {(nav.AIController as HumanAIController)?.ObjectiveManager?.CurrentObjective?.DebugTag ?? "?"})" : at.Name)}", null);
    }

    private static bool bridgeAbandoned;

    // ---------------------------------------------------------------- the guns over the ore

    /// <summary>The point held, and where the sub stood then.</summary>
    private static (Vector2 Point, string Label, Vector2 At)? stay;
    /// <summary>Moving so that a gun holds the ore: where to, since when.</summary>
    private static (Vector2 To, double Since)? covering;
    private static double noCoverUntil;

    /// <summary>
    /// At the ore of a mission the sub is set so that a loaded gun holds the place: then the miners work there with monsters about. The least
    /// move of 30 m at the most, through clear water, that brings most of the ore under a gun. True while she moves (the miners wait, a minute and a half at most).
    /// </summary>
    private static bool CoverOre(Character nav, Steering steering, Submarine sub, Vector2 point, string label, Action<string, Color?> print)
    {
        stay = (point, label, sub.WorldPosition);
        var now = Timing.TotalTime;
        if (now < noCoverUntil && noCoverUntil - now < 300) { covering = null; return false; }
        var ore = Mechanic.MissionOre(point).Select(i => i.WorldPosition).ToList();
        if (ore.Count == 0) { covering = null; return false; }
        var guns = Cover.Guns(sub);
        bool Held(Vector2 shift) => ore.Count(o => guns.Any(g => Cover.Hits(sub, g, o, shift))) * 2 >= ore.Count;
        if (Held(Vector2.Zero))
        {
            if (covering is not null) print($"штурман: руда «{label}» под прицелом орудий — добытчики могут выходить", Color.LightGreen);
            covering = null;
            return false;
        }
        if (covering is { } go)
        {
            if (now - go.Since < 90 && Vector2.Distance(go.To, sub.WorldPosition) > 200) { HoldAt(nav, steering, go.To); return true; }
            print($"штурман: под «{label}» орудия навести не вышло — добыча только без монстров рядом", Color.Orange);
            covering = null;
            noCoverUntil = now + 240;
            return false;
        }
        // The cheap tests for all the places first, the rays only for the nearest forty: all of it for all of them would stop the frame.
        var places = new List<Vector2>();
        foreach (var g in guns)
            foreach (var o in ore.Take(4))
                for (var a = 0; a < 24; a++)
                {
                    var dir = new Vector2(MathF.Cos(a * MathF.PI / 12), MathF.Sin(a * MathF.PI / 12));
                    if (!g.IsWithinAimingRadius(g.Item.WorldPosition + dir * 1000)) continue;
                    foreach (var range in new[] { 1500f, 2500f, 3500f })
                    {
                        var shift = o - dir * range - g.Item.WorldPosition;
                        var to = sub.WorldPosition + shift;
                        if (shift.Length() <= 3000 && !(to.Y < Floor(sub) && to.Y < sub.WorldPosition.Y)) places.Add(shift);
                    }
                }
        var move = places.OrderBy(p => p.LengthSquared()).Take(40).FirstOrDefault(p => Fits(sub, sub.WorldPosition + p) && Held(p));
        if (move == Vector2.Zero)
        {
            print($"штурман: места, откуда орудия достают до «{label}», рядом нет — добыча только без монстров рядом", Color.Orange);
            noCoverUntil = now + 240;
            return false;
        }
        covering = (sub.WorldPosition + move, now);
        nav.Report($"Встаю так, чтобы орудия прикрывали «{label}», {move.Length() / 100:0} м. Добытчикам ждать.", identifier: "ntcslogistics.coverore".ToIdentifier(), minDurationBetweenSimilar: 30);
        print($"штурман: сдвиг {move.Length() / 100:0} м, чтобы орудия прикрывали «{label}»", Color.LightBlue);
        HoldAt(nav, steering, covering.Value.To);
        return true;
    }

    /// <summary>The whole hull, two metres over, gets there and stands there without touching rock.</summary>
    private static bool Fits(Submarine sub, Vector2 to)
    {
        float w = sub.Borders.Width / 2f + 200, h = sub.Borders.Height / 2f + 200;
        var centre = sub.WorldPosition + new Vector2(sub.Borders.X + sub.Borders.Width / 2f, sub.Borders.Y - sub.Borders.Height / 2f);
        var shift = to - sub.WorldPosition;
        Vector2[] rim = [new(-w, h), new(0, h), new(w, h), new(w, 0), new(w, -h), new(0, -h), new(-w, -h), new(-w, 0)];
        for (var i = 0; i < rim.Length; i++)
            if (!Cover.Open(centre + rim[i], centre + rim[i] + shift, 0) || !Cover.Open(centre + rim[i] + shift, centre + rim[(i + 1) % rim.Length] + shift, 0)) return false;
        return true;
    }

    // ---------------------------------------------------------------- a sunken sub of the RKKF

    private static Vector2? berth;
    private static double berthAt;

    /// <summary>
    /// To the sub whose people are being saved (<see cref="SunkenRescue"/>), and beside it: along the passages while it is far or behind rock, the last
    /// stretch slowly to a place next to it where our hull fits. Stands while anybody of ours is out there. True while it steers.
    /// </summary>
    private static bool Alongside(Character nav, Steering steering, Submarine sub, Action<string, Color?> print)
    {
        if (Engineer.LastRod && !SunkenRescue.OnScene || SunkenRescue.Wreck is not { Removed: false } wreck) { berth = null; return false; }
        EndManeuver(print, null);
        covering = null;
        Docking.Reset();
        var now = Timing.TotalTime;
        var gap = SunkenRescue.Between(sub, wreck);
        if (SunkenRescue.OnScene || CrewOutside(sub) is not null)
        {
            if (berth is not { } here || Vector2.Distance(here, sub.WorldPosition) > 1500) berth = here = sub.WorldPosition;
            HoldAt(nav, steering, here);
            Status(nav, steering, sub, print);
            return true;
        }
        if (berth is null || now - berthAt > 15)
        {
            berthAt = now;
            // Beside, above, below: 12 m between the hulls. The nearest one the hull gets to without touching rock.
            float dx = (sub.Borders.Width + wreck.Borders.Width) / 2f + 1200, dy = (sub.Borders.Height + wreck.Borders.Height) / 2f + 1200;
            berth = new[] { new Vector2(dx, 0), new Vector2(-dx, 0), new Vector2(0, dy), new Vector2(0, -dy) }.Select(o => wreck.WorldPosition + o)
                .OrderBy(p => Vector2.DistanceSquared(p, sub.WorldPosition)).Where(p => Vector2.Distance(p, sub.WorldPosition) < 12000 && Fits(sub, p))
                .Cast<Vector2?>().FirstOrDefault();
        }
        if (berth is { } to)
        {
            var way = to - sub.WorldPosition;
            var step = Math.Min(way.Length(), way.Length() > 4000 ? 2500 : 800);
            HoldAt(nav, steering, way.LengthSquared() > 1 ? sub.WorldPosition + Vector2.Normalize(way) * step : to);
            target = to;
            targetLabel = SunkenRescue.Label;
        }
        // Near, and no place to stand by her: no nearer than this, the men swim the rest.
        else if (gap < 4000) HoldAt(nav, steering, sub.WorldPosition);
        else Apply(nav, steering, sub, "point-go", wreck.WorldPosition, SunkenRescue.Label, print);
        Nudge(nav, steering, print);
        Status(nav, steering, sub, print);
        return true;
    }

    // ---------------------------------------------------------------- bringing a gun to bear

    private static Vector2? maneuverPoint;
    private static double maneuverSet, maneuverReported = double.MinValue;
    private const double ManeuverHoldSeconds = 20;
    /// <summary>60 m: a creature further off is the guns' business when it comes closer, not the helm's.</summary>
    private const float ManeuverRange = 6000;

    /// <summary>A gun that can fire now: powered and loaded (or firing without shells).</summary>
    internal static bool Ready(Turret t) => t.HasPowerToShoot() && (t.LaunchWithoutProjectile || t.GetLoadedProjectiles().Any());

    internal static bool Gun(Item i) => !i.Removed && i.Condition > 0
        && !i.Prefab.Identifier.Value.Contains("hardpoint", StringComparison.OrdinalIgnoreCase)
        && !i.Prefab.Identifier.Value.Contains("searchlight", StringComparison.OrdinalIgnoreCase);

    private static bool CanHit(Turret t, Character c) => t.IsWithinAimingRadius(c.WorldPosition)
        && Vector2.Distance(t.Item.WorldPosition, c.WorldPosition) < Math.Max(t.AIRange, 3000);

    /// <summary>The middle of the gun's arc, as a direction in the world (checked against the game's own arc test).</summary>
    private static Vector2 ArcCentre(Turret t)
    {
        var mid = MathHelper.ToRadians((t.RotationLimits.X + t.RotationLimits.Y) / 2);
        var a = new Vector2(MathF.Cos(mid), -MathF.Sin(mid));
        if (t.IsWithinAimingRadius(t.Item.WorldPosition + a * 1000)) return a;
        var b = new Vector2(MathF.Cos(mid), MathF.Sin(mid));
        return t.IsWithinAimingRadius(t.Item.WorldPosition + b * 1000) ? b : a;
    }

    /// <summary>
    /// When creatures are within 60 m and not one loaded gun can reach any of them (out of every arc, or the guns that could are
    /// empty): a point for the autopilot that puts the nearest creature in the middle of the arc of the loaded gun that needs the
    /// least movement. The point is kept at least 20 s and moved only when the new one is 8 m off — no twitching at the helm. Once a gun
    /// reaches, the point holds 8 s more (it would swing out again), then the usual course.
    /// </summary>
    private static bool Maneuver(Character nav, Steering steering, Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        var guns = SubCache.GetTurrets(sub).Where(t => Gun(t.Item) && !Guard.Explosive(t.Item) && Ready(t.Turret)).Select(t => t.Turret).ToList();
        var threats = SubCache.GetHostiles().Where(c => !c.IsDead && !c.Removed && c.Submarine != sub
                && !c.SpeciesName.Value.Contains("mine", StringComparison.OrdinalIgnoreCase)
                && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < ManeuverRange + sub.Borders.Width / 2f)
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition)).ToList();
        if (guns.Count == 0 || threats.Count == 0) return EndManeuver(print, guns.Count == 0 && threats.Count > 0 ? "стрелять нечем" : null);
        if (threats.Any(c => guns.Any(g => CanHit(g, c))))
        {
            if (maneuverPoint is { } keep && now - maneuverSet < 8) { HoldAt(nav, steering, keep); return true; }
            return EndManeuver(print, "орудие достаёт цель");
        }
        if (maneuverPoint is { } held && now - maneuverSet < ManeuverHoldSeconds) { HoldAt(nav, steering, held); return true; }

        var target = threats[0];
        (Turret Gun, Vector2 Point, float Shift)? best = null;
        foreach (var g in guns)
        {
            var dir = ArcCentre(g);
            var range = Math.Clamp(Vector2.Distance(g.Item.WorldPosition, target.WorldPosition) * 0.8f, 1000, Math.Max(1500, g.AIRange * 0.7f));
            var shift = target.WorldPosition - dir * range - g.Item.WorldPosition;
            if (shift.Length() > 2500) shift = Vector2.Normalize(shift) * 2500;
            var point = sub.WorldPosition + shift;
            // Never down into the abyss for the sake of a shot: turn by turn after a sentry the Legat sank from 1400 to 1670 m.
            if (point.Y < sub.WorldPosition.Y && point.Y < Floor(sub) && !AbyssWatch.Is(target)) continue;
            if (!Clear(sub, point)) continue;
            if (best is null || shift.Length() < best.Value.Shift) best = (g, point, shift.Length());
        }
        if (best is not { } plan) return EndManeuver(print, null);
        if (maneuverPoint is { } old && Vector2.Distance(old, plan.Point) < 800) plan = plan with { Point = old };
        maneuverPoint = plan.Point;
        maneuverSet = now;
        if (now - maneuverReported > 30)
        {
            maneuverReported = now;
            var hour = Hydrophone.Hour(target.WorldPosition - sub.WorldPosition);
            Ustav.Report(nav, $"Цель на {hour} ч. вне секторов огня — довожу корпус под «{plan.Gun.Item.Name}», {(int)(plan.Shift / 100)} м.",
                Ustav.ChannelOf(nav), identifier: "ntcslogistics.maneuver".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"штурман: {Ustav.ContactName(target)} вне секторов огня — сдвиг {(int)(plan.Shift / 100)} м под «{plan.Gun.Item.Name}»", Color.LightBlue);
        }
        HoldAt(nav, steering, plan.Point);
        return true;
    }

    /// <summary>The lowest the middle of the sub goes after a prey: 60 m above the abyss.</summary>
    private static float Floor(Submarine sub) => (Level.Loaded?.AbyssStart ?? float.MinValue) + 6000 + sub.Borders.Height / 2f;

    private static bool EndManeuver(Action<string, Color?> print, string? why)
    {
        if (maneuverPoint is null) return false;
        maneuverPoint = null;
        if (why is not null) print($"штурман: манёвр окончен — {why}, прежний курс", Color.LightBlue);
        return false;
    }

    private static void HoldAt(Character nav, Steering steering, Vector2 point)
    {
        mode = "maneuver";
        steering.SetMaintainPosition();
        steering.PosToMaintain = point;
        if (nav.CurrentOrders?.Any(o => o.Identifier == "steer" && o.Option == "maintainposition") != true
            && OrderPrefab.Prefabs.TryGet("steer".ToIdentifier(), out var prefab))
            nav.SetOrder(new Order(prefab, "maintainposition".ToIdentifier(), steering.Item, steering).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
    }

    private static bool HelmUnsafe(Steering steering, Character nav) => steering.Item.CurrentHull is { } bridge
        && (bridge.FireSources.Count > 0 || SteamPipes.Bursting(bridge) || bridge.OxygenPercentage < 25 && !nav.IsProtectedFromPressure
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
        var why = steering.Item.CurrentHull is { FireSources.Count: > 0 } ? "пожар" : SteamPipes.Bursting(steering.Item.CurrentHull) ? "пар из трубы" : steering.Item.CurrentHull is { WaterPercentage: > 60 } ? "вода" : "нет воздуха";
        Ustav.Report(nav, $"В навигационной {why} — оставляю штурвал, автопилот держит курс. Потушить и доложить!", Channel.Emergency,
            identifier: "ntcslogistics.helmleft".ToIdentifier(), minDurationBetweenSimilar: 30);
        print($"штурман: в навигационной {why} — у штурвала никого, автопилот держит курс", Color.Orange);
    }

    /// <summary>What to do now: hold (crew outside, or at a mission point), go to a mission point, or go to the destination.</summary>
    /// <summary>Standing by the mission's own monster (set by <see cref="Decide"/>).</summary>
    private static bool hunting;

    private static (string Mode, Vector2? Point, string Label) Decide(Submarine sub)
    {
        hunting = false;
        if (Rkkf.HoldUs) return ("hold", null, "переговоры и стыковка (РККФ или патруль Коалиции)");
        if (Sweep.Active) return ("hold", null, "СБ на зачистке");
        if (CrewOutside(sub) is { } diver) return ("hold", null, $"{diver.Name} снаружи");

        if (MineAhead(sub) is { } mine) return ("hold", null, $"впереди мина, {(int)(Mechanic.DistanceToHull(sub, mine.WorldPosition) / 100)} м — расчётам снять");

        // Only the missions the crew took: not the automatic side objectives the game adds by itself (passing civilian or
        // faction subs, encounters) — their sonar markers are not our task.
        var points = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
            .Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && !m.Completed)
            .SelectMany(m => m.SonarLabels.Select(l => (Pos: l.Position, Label: l.Label.Value is { Length: > 0 } t ? t : m.Name.Value, Standoff: m.GetType().Name == "MonsterMission", Mission: m)))
            .Where(p => Hull.FindHull(p.Pos, null, useWorldCoordinates: true)?.Submarine is not { } on || on != sub) // a cargo carried aboard
            .Where(p => !(p.Standoff && givenPrey.Contains(p.Label)) && !given.Any(g => g.Label == p.Label && Vector2.Distance(g.At, p.Pos) < 6000))
            .ToList();
        if (points.Count == 0 || Engineer.LastRod || Autonomy.SkipTasks && Autonomy.Active) return ("destination", null, "");

        // Holding at a point: stay while a label is still there.
        // (Not for a monster to kill: there the creatures, not the marker, decide — below.)
        // A hold far from the point (150 m+, the way in was not found) is tried again after a minute along the passages.
        // Back from a halt for a diver, or from moving under the guns, it is the same place still: before, the sub left the point and took two
        // minutes to come back to it after every man who came aboard (29 Dec, 18:35, 18:38, 18:42, 18:46).
        var kept = mode == "point-hold" ? target : mode is "hold" or "maneuver" && stay is { } s && Vector2.Distance(s.At, sub.WorldPosition) < 4000 ? s.Point : null;
        if (kept is { } held && points.Any(p => !p.Standoff && Vector2.Distance(p.Pos, held) < 1500)
            && !(Vector2.Distance(held, sub.WorldPosition) > 15000 && Timing.TotalTime - modeSince > 60))
            return ("point-hold", held, stay?.Label ?? targetLabel);

        var next = points.OrderBy(p => Vector2.DistanceSquared(p.Pos, sub.WorldPosition)).First();
        // Closing in: keep to the point chosen (with several labels — mines — the nearest kept changing, and he re-announced it every 4 s).
        if (mode == "point-close" && target is { } chosen && points.Where(p => Vector2.Distance(p.Pos, chosen) < 1500).FirstOrDefault() is { Label: not null } same)
            next = same;
        var dist = Vector2.Distance(next.Pos, sub.WorldPosition);
        // Stopped counts only while someone stands at the helm: at the start of round 9 the navigator was still walking to it, the sub
        // stood, and 12 s later he gave up on «Цель» 765 m off — «ближе не пройти» — and held there for good.
        stuckSeconds = sub.Velocity.Length() < 0.3f && atHelm ? stuckSeconds + Interval : 0;
        // A monster to kill: not the mission's marker but the creatures themselves. Within 45 m of the nearest one — hold and let the
        // guns work (the maneuver turns the hull for them); further — close in on it slowly. Holding 35 m from the marker, the Legat
        // stood 20 minutes while the barracudas it was sent for circled 130 m away out of every gun's reach (Legat-3, 01:08–01:28).
        if (next.Standoff)
        {
            // The mission's own monsters (the hammerhead it was taken for), not any creature: with "any hostile within 300 m of
            // the marker" a raptor at our hull made him hold where he stood, and the Legat never left the start (round 6, 02:44 and
            // 02:52 — "На точке «Молотоглав»" from the first second). Without the mission's list: creatures within 60 m of the marker.
            var targets = MissionMonsters(next.Mission);
            var prey = (targets ?? SubCache.GetHostiles().Where(c => Vector2.Distance(c.WorldPosition, next.Pos) < 6000))
                .Where(c => !c.IsDead && !c.Removed && c.Submarine is null
                    && !c.SpeciesName.Value.Contains("mine", StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition)).FirstOrDefault();
            if (prey is not null)
            {
                hunting = true;
                var away = Vector2.Distance(prey.WorldPosition, sub.WorldPosition) - sub.Borders.Width / 2f;
                // Carried down to the abyss (unless the prey is of the abyss itself): up first, the guns work on the way.
                var floor = Floor(sub);
                if (!AbyssWatch.Is(prey) && sub.WorldPosition.Y < floor - (mode == "climb" ? 0 : 1500))
                {
                    var up = new Vector2(sub.WorldPosition.X, floor + 500);
                    if (mode == "climb" && target is { } climbing) up = climbing;
                    if (Clear(sub, up)) return ("climb", up, next.Label);
                }
                // It went down there itself: wait for it above.
                if (!AbyssWatch.Is(prey) && prey.WorldPosition.Y < floor - 4500 && sub.WorldPosition.Y < floor + 3000)
                    return ("point-hold", mode == "point-hold" && target is { } above ? above : sub.WorldPosition, next.Label);
                // Hold within 45 m, chase again only past 60 m: no flipping between the two at the edge.
                if (away < (mode == "point-hold" ? 6000 : 4500))
                    return ("point-hold", mode == "point-hold" && target is { } here ? here : sub.WorldPosition, next.Label);
                // Far off (150 m+) or rock between: along the passages towards it (re-planned only when it has moved 30 m).
                if (away > 15000 || !Clear(sub, prey.WorldPosition))
                {
                    var go = target is { } was && mode == "point-go" && Vector2.Distance(was, prey.WorldPosition) < 3000 ? was : prey.WorldPosition;
                    return ("point-go", go, next.Label);
                }
                // The prey moves: the point follows it only when it has gone 15 m from the last one (no re-announcing every tick).
                var chase = target is { } last && mode == "point-close" && Vector2.Distance(last, prey.WorldPosition) < 1500 ? last : prey.WorldPosition;
                return ("point-close", chase, next.Label);
            }
            if (dist < 3500) return ("point-hold", next.Pos, next.Label);
        }
        // Just hit the rocks closing in, or rock between us and the point: hold here, the divers swim the rest.
        // Mines about the point: no nearer than 45 m to it, the guns take them from there. On 30 Dec the Legat went in among them at «Mine Signal» and lost
        // two officers and seventeen plates of her side.
        if (!next.Standoff && Mechanic.DistanceToHull(sub, next.Pos) < 4500 && Mines(next.Pos) > 0) return ("point-hold", next.Pos, next.Label);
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
            // Far off with rock between: on along the passages (the autopilot's path goes round), not a hold 765 m short.
            if (!next.Standoff && !Clear(sub, next.Pos) && dist > 15000) return ("point-go", next.Pos, next.Label);
            if (next.Standoff || !Clear(sub, next.Pos)) return ("point-hold", next.Pos, next.Label);
            return ("point-close", next.Pos, next.Label);
        }
        if (stuckSeconds > 30 && dist < 6000) return ("point-hold", next.Pos, next.Label);
        return ("point-go", next.Pos, next.Label);
    }

    private static int Mines(Vector2 at) => SubCache.GetHostiles().Count(c => !c.IsDead && !c.Removed && c.SpeciesName.Value.Contains("mine", StringComparison.OrdinalIgnoreCase)
        && Vector2.Distance(c.WorldPosition, at) < 4000);

    private static readonly Dictionary<ushort, double> mineHeld = new();

    /// <summary>
    /// A mine in the way with a gun of ours on it: the sub stops 35 m short and gives the guns three quarters of a minute, once for each mine. Barotraumatic's nuclear
    /// one kills through the hull at 14 m.
    /// </summary>
    private static Character? MineAhead(Submarine sub)
    {
        var now = Timing.TotalTime;
        foreach (var c in SubCache.GetHostiles())
        {
            if (c.IsDead || c.Removed || c.Submarine is not null || c.SpeciesName.Value is var s && (!s.Contains("mine", StringComparison.OrdinalIgnoreCase) || s.Contains("mineral", StringComparison.OrdinalIgnoreCase))) continue;
            if (Mechanic.DistanceToHull(sub, c.WorldPosition) > 3500) continue;
            var held = mineHeld.TryGetValue(c.ID, out var since);
            if (!held && Vector2.Dot(sub.Velocity, c.WorldPosition - sub.WorldPosition) <= 0) continue;
            if (!SubCache.GetTurrets(sub).Any(t => Gun(t.Item) && Ready(t.Turret) && CanHit(t.Turret, c))) continue;
            if (!held) mineHeld[c.ID] = since = now;
            if (now - since < 45) return c;
        }
        return null;
    }

    /// <summary>How long he has stood before the mines with none of them gone.</summary>
    private static float minesFor;
    private static int minesLeft;

    /// <summary>Points given up for this round: no way in for the sub.</summary>
    private static readonly List<(string Label, Vector2 At)> given = new();
    /// <summary>The nearest the sub has come to the point it goes to, and when; the second try goes straight for the point itself.</summary>
    private static (string Label, float Best, double At, bool Direct)? progress;
    private static float farHold;
    private static float preyFor, preyLife;
    /// <summary>Monster tasks given up: the creature moves about, so they go by the name alone.</summary>
    private static readonly HashSet<string> givenPrey = new();

    /// <summary>
    /// No nearer to the point for two and a half minutes: another way is tried, and after as much again the point is left and the sub goes on.
    /// On 30 Dec the Legat hung 199 m from «Distress Beacon» for 27 minutes: it rocked to and fro, each jerk of the hull started the count of
    /// "stuck" anew, and the way there was laid again and again. The same for a hold far from the point with nobody out: eight minutes.
    /// True when the point was just given up.
    /// </summary>
    private static bool NoWay(Character nav, Submarine sub, string wanted, Vector2? point, string label, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (point is not { } p) { if (wanted == "destination") { progress = null; farHold = 0; } else if (progress is { } halt) progress = halt with { At = halt.At + Interval }; return false; }
        var dist = Vector2.Distance(p, sub.WorldPosition);
        string? why = null;
        if (wanted == "point-hold")
        {
            farHold = !hunting && Mechanic.DistanceToHull(sub, p) > 10000 ? farHold + Interval : 0;
            if (farHold > 480) why = "ближе не пройти, и людей туда никто не ведёт";
            var mines = hunting ? 0 : Mines(p);
            minesFor = mines == 0 || mines < minesLeft || label != targetLabel ? 0 : minesFor + Interval;
            minesLeft = mines;
            // By the prey, and in six minutes not a scratch on it: the guns do not reach it, or it lies behind rock. On 30 Dec the Legat stood a quarter
            // of an hour by the trichordates, twice.
            var hurt = hunting ? SubCache.GetHostiles().Where(c => !c.IsDead && !c.IsHuman && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 15000).Sum(c => c.Vitality) : 0;
            preyFor = !hunting || label != targetLabel || Math.Abs(hurt - preyLife) > 5 ? 0 : preyFor + Interval;
            preyLife = hurt;
            if (preyFor > 360) why = "шесть минут стоим, а до твари орудия не достают";
            if (minesFor > 180) why = "там мины, орудия до них отсюда не достают";
        }
        if (wanted == "point-go" && atHelm)
        {
            if (progress is not { } was || was.Label != label || now < was.At - 5) progress = (label, dist, now, false);
            else if (dist < was.Best - 1000) progress = was with { Best = dist, At = now };
            else if (now - was.At > 150)
            {
                if (was.Direct) why = "лодке туда не пройти";
                else
                {
                    progress = was with { At = now, Direct = true };
                    mode = "";   // the way is laid anew
                    print($"штурман: к «{label}» ближе {(int)(was.Best / 100)} м не подойти за {150} с — пробую другой путь", Color.Orange);
                }
            }
        }
        else if (wanted == "point-go" && progress is { } idle) progress = idle with { At = idle.At + Interval };
        if (why is null) return false;
        given.Add((label, p));
        if (hunting) givenPrey.Add(label);
        progress = null;
        farHold = 0;
        mode = "";
        nav.Report($"К точке «{label}» {(int)(dist / 100)} м, {why}. Снимаю её с маршрута, идём дальше.", identifier: "ntcslogistics.noway".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"штурман: точка «{label}» снята с маршрута — {why} ({(int)(dist / 100)} м)", Color.Orange);
        return true;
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
                // Far from the point (60 m+) the held position runs 25 m ahead: with 6 m the heavy Legat crept at a walking pace and
                // took the 515 m to «Цель» for a standstill (round 7, 12:39–12:46). Within 60 m — the old crawl, 6 m.
                var step = toward.Length() > 6000 ? 2500 : 600;
                steering.PosToMaintain = toward.Length() > 800 ? sub.WorldPosition + Vector2.Normalize(toward) * Math.Min(step, toward.Length() - 800) : sub.WorldPosition;
                break;
            case "maintainposition" when wanted == "climb" && point is { } upTo:
                steering.SetMaintainPosition();
                steering.PosToMaintain = upTo;
                break;
            case "maintainposition":
                if (changed) steering.PosToMaintain = null;   // hold where the sub is now, not at the point (it may be inside a wall)
                steering.SetMaintainPosition();
                break;
            case "navigatetactical" when point is { } go:
                if (changed) steering.SetMaintainPosition();  // resets the tactical flag, so the new target gets a fresh path
                steering.SetDestinationTactical(progress is { Direct: true } ? go : OnMainPath(go));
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
        // A new point for the same task (the prey moved): steer to it without a word. Round 5: «схожу с прохода» 64 times in
        // ten minutes, every 4 s, as the shrimp swam about.
        if (wanted == mode && label == targetLabel)
        {
            target = point;
            return;
        }

        var line = wanted switch
        {
            "point-go" => $"Идём к точке задания «{label}», {(int)(Vector2.Distance(point!.Value, sub.WorldPosition) / 100)} м.",
            "point-hold" when point is { } h && Vector2.Distance(h, sub.WorldPosition) > Arrive + 1500
                => $"До точки «{label}» {(int)(Vector2.Distance(h, sub.WorldPosition) / 100)} м, ближе лодке не пройти — держу позицию здесь.",
            "point-hold" => $"На точке «{label}». Держу позицию, пока задание там не выполнено.",
            "climb" => $"Бездна близко — поднимаюсь на {(int)(Math.Max(0, point!.Value.Y - sub.WorldPosition.Y) / 100)} м, цель берём сверху.",
            "point-close" => $"У точки «{label}»: схожу с прохода, подхожу ближе малым ходом.",
            "destination" => mode is "point-hold" or "point-go" ? "Точек заданий больше нет — идём к пункту назначения." : "Идём к пункту назначения.",
            _ => $"Стоим: {label}.",
        };
        nav.Report(line, identifier: "ntcslogistics.nav".ToIdentifier(), minDurationBetweenSimilar: 1);
        print($"{nav.Name}, штурман: {line}", Color.LightBlue);
        mode = wanted;
        modeSince = Timing.TotalTime;
        target = point;
        targetLabel = label;
        stuckSeconds = 0;
    }

    /// <summary>Monsters on the sonar within 80 m: once a minute and a half per monster.</summary>
    private static void ReportContacts(Character nav, Submarine sub)
    {
        // With security aboard the hydrophone watch reports the creatures (Hydrophone): the navigator does not repeat it.
        if (Security.Bots().Any(b => b.Submarine == sub)) return;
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
