using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The reactor's safety, while no player stands at its controls. The game's automatic control is slow: it moves the fission rate by
/// a few percent a second. A fresh rod put into an almost empty reactor running at full fission multiplies the heat at once (heat =
/// fission × fuel): «Реактор перегрет!» came 2–3 s after each of the three refuellings of Legat-3 (22:29, 22:30, 22:33), and the
/// engine room caught fire. So: when the fuel jumps up, the fission rate is cut to what the new fuel needs; above the safe
/// temperature it is cut fast, below it the automatic control takes over again. The turbine is never turned up; it is turned
/// down when it gives far more than the grid takes: with half the junction boxes dead the load falls at once, the game's control follows
/// slowly, and the overvoltage burns the boxes just mended.
/// </summary>
internal static class ReactorGuard
{
    private const float Interval = 0.1f;
    /// <summary>Fires start above the upper end of the optimal temperature (60% for an unskilled hand), meltdown above the allowed one.</summary>
    private const float SafeTemperature = 56;
    /// <summary>The heat a fresh rod may give at once: fission × fuel / 100 × 2.</summary>
    private const float HeatAfterRefuel = 45;

    private static float timer;
    private static readonly Dictionary<Item, float> lastFuel = new();
    private static readonly Dictionary<Item, double> lastEvent = new();
    private static readonly Dictionary<Item, double> lastReport = new();

    internal static void Reset()
    {
        lastFuel.Clear();
        lastEvent.Clear();
        lastReport.Clear();
        Visitors.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        // The reactor from the shared cache (a scan of every item ten times a second would cost).
        if (SubCache.GetReactorContainer(sub)?.Item is { } only) Watch(only, print);
        // The visitors' reactors run as hot after a fresh rod: on 30 Dec six of the Komarik burnt one after another by theirs.
        Visitors.RemoveWhere(i => i.Removed);
        foreach (var other in Visitors) if (other.Submarine is { } theirs && !Rkkf.Hidden(theirs)) Watch(other, (line, colour) => print($"{theirs.Info?.Name}: {line}", colour));
    }

    /// <summary>Reactors of the subs that visit us (<see cref="ShipCare"/> adds them).</summary>
    internal static readonly HashSet<Item> Visitors = new();

    private static void Watch(Item item, Action<string, Color?> print)
    {
        {
            if (item.Removed || item.Condition <= 0 || item.GetComponent<Reactor>() is not { } reactor) return;
            var fuel = item.OwnInventory?.AllItems.Where(i => i.Condition > 0).Sum(i => i.Condition) ?? 0;
            var before = lastFuel.TryGetValue(item, out var f) ? f : fuel;
            lastFuel[item] = fuel;
            // A player at the controls, or one who switched the automatic control off himself: his reactor.
            if (!reactor.PowerOn || !reactor.AutoTemp || Character.CharacterList.Any(c => !c.IsBot && !c.IsDead && c.SelectedItem == item)) return;

            var changed = false;
            if (fuel > before + 15 && fuel > 0)
            {
                var safe = MathHelper.Clamp(HeatAfterRefuel * 100 / (fuel * 2), 5, 100);
                if (reactor.FissionRate > safe)
                {
                    Report(item, print, $"реактор: свежий стержень (топливо {before:0} → {fuel:0}) — деление {reactor.FissionRate:0}% → {safe:0}%, чтобы не перегреть");
                    reactor.FissionRate = safe;
                    reactor.TargetFissionRate = safe;
                    changed = true;
                }
            }
            var limit = SteamPipes.Limit(item) ?? SafeTemperature;
            if (reactor.Temperature > limit && reactor.FissionRate > (limit < SafeTemperature ? 0 : 5))
            {
                // Faster the hotter: 8% of fission a second at the edge, up to 32% near meltdown.
                var step = MathHelper.Lerp(2, 8, MathUtils.InverseLerp(limit, 90, reactor.Temperature)) * (Interval / 0.25f);
                reactor.FissionRate = Math.Max(limit < SafeTemperature ? 0 : 5, reactor.FissionRate - (limit < SafeTemperature ? step * 2 : step));
                reactor.TargetFissionRate = Math.Min(reactor.TargetFissionRate, reactor.FissionRate);
                changed = true;
                Report(item, print, $"реактор: температура {reactor.Temperature:0}% — гашу деление до {reactor.FissionRate:0}%");
            }
            var load = reactor.Load;
            var output = -reactor.CurrPowerConsumption;
            if (reactor.MaxPowerOutput > 0 && output > 200 && output > load * 1.15f)
            {
                // The junction boxes burn at twice the load. The Legat's two engines are 10,000 kW between them: the helm lets go of them, and the grid has two and a
                // half times what it takes before the game's own control stirs. Down at once when it comes near that, fast before it.
                var wild = output > load * 1.6f;
                var fit = MathHelper.Clamp(load * 1.02f / reactor.MaxPowerOutput * 100, 0, 100);
                if (reactor.TurbineOutput > fit + 1)
                {
                    reactor.TurbineOutput = wild ? fit : Math.Max(fit, reactor.TurbineOutput - 100 * Interval);
                    reactor.TargetTurbineOutput = Math.Min(reactor.TargetTurbineOutput, reactor.TurbineOutput);
                    changed = true;
                    if (wild) Report(item, print, $"реактор: перенапряжение — даёт {output:0} кВт при нагрузке {load:0} — сбавляю турбину до {reactor.TurbineOutput:0}%");
                }
            }
            if (changed) Sync(item, reactor);
        }
    }

    /// <summary>Called as the engineer carries a fresh rod in: the fission set for the fuel there will be once it is in.</summary>
    internal static void BeforeRefuel(Item item, Reactor reactor, float fuelAfter)
    {
        if (fuelAfter <= 0 || !reactor.AutoTemp || Character.CharacterList.Any(c => !c.IsBot && !c.IsDead && c.SelectedItem == item)) return;
        var safe = MathHelper.Clamp(HeatAfterRefuel * 100 / (fuelAfter * 2), 5, 100);
        if (reactor.FissionRate <= safe) return;
        reactor.FissionRate = Math.Min(reactor.FissionRate, Math.Max(safe, reactor.FissionRate * 0.6f));
        reactor.TargetFissionRate = Math.Min(reactor.TargetFissionRate, reactor.FissionRate);
        Sync(item, reactor);
    }

    private static void Report(Item item, Action<string, Color?> print, string line)
    {
        if (lastReport.TryGetValue(item, out var at) && Timing.TotalTime - at < 20) return;
        lastReport[item] = Timing.TotalTime;
        print(line, Color.Orange);
    }

    private static void Sync(Item item, Reactor reactor)
    {
#if SERVER
        if (lastEvent.TryGetValue(item, out var at) && Timing.TotalTime - at < 1) return;
        lastEvent[item] = Timing.TotalTime;
        item.CreateServerEvent(reactor);
#endif
    }
}
