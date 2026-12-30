using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The mechanic bot: always has the order to fix leaks (the game's own "fix leaks" behaviour; with no leaks it costs him nothing),
/// and, when the submarine stands still with no monsters around, swims out with a plasma cutter, cuts minerals off the level walls
/// (30 s each) and brings them aboard. He does not process them. Bots only; runs where the game runs the bots' AI.
/// </summary>
internal static class Mechanic
{
    private static readonly Dictionary<ushort, double> SortieCut = new();
    private const string Job = "mechanic";
    private const float Interval = 5;

    /// <summary>
    /// How far from the submarine's hull (its outer edge, not its centre, any side) minerals are collected: 50 m. Farther ones are
    /// left — nobody is sent out on a long swim for them.
    /// </summary>
    internal const float Range = 5000;
    /// <summary>
    /// The ore a mission was taken for is fetched from 150 m: the sub cannot always come nearer (the uranium of 28 Dec lay 134 m off, she
    /// held there for a quarter of an hour, twice, nobody went and the captain gave the task up).
    /// </summary>
    internal const float MissionRange = 15000;

    private static List<Vector2> MissionPoints() => (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
        .Where(m => m.GetType().Name == "MineralMission" && !m.Completed).SelectMany(m => m.SonarLabels.Select(l => l.Position)).ToList();

    private static string whyNot = "";
    private static double whyNotAt = -1000;

    /// <summary>While a mining task is open and the sub stands at it: once a minute in the log, why nobody goes for the ore.</summary>
    private static void SayWhyNot(string line)
    {
        if (line.Length == 0 || Timing.TotalTime - whyNotAt is >= 0 and < 60 && line == whyNot || Timing.TotalTime - whyNotAt is >= 0 and < 20) return;
        if (Submarine.MainSub is not { } sub || sub.Velocity.Length() > 1 || MissionPoints() is not { Count: > 0 } points
            || points.All(p => DistanceToHull(sub, p) > MissionRange + 5000)) return;
        whyNot = line;
        whyNotAt = Timing.TotalTime;
        Log($"добыча по заданию: не идём — {line}", Color.Orange);
    }
    /// <summary>No going out with a hostile creature in open water within 100 m of the hull or of what he goes for; out there, he flees.</summary>
    internal const float DangerRange = 10000;
    /// <summary>One shut inside another vessel (a wreck, a station) counts only this near: it does not come out to him.</summary>
    private const float ShutInRange = 2500;

    /// <summary>The nearest danger to a diver at this point (or to the hull he starts from), with its distance.</summary>
    internal static (Character Foe, float Distance)? Threat(Submarine home, Vector2? diver, bool giantsOnly = false)
    {
        (Character, float)? nearest = null;
        foreach (var c in SubCache.GetHostiles())
        {
            // One aboard our own sub is the alarm's business (Readiness), no reason to swim to it faster.
            if (c.Removed || c.IsDead || c.IsIncapacitated || c.Submarine == home || giantsOnly && !Cover.Giant(c)) continue;
            var distance = DistanceToHull(home, c.WorldPosition);
            if (diver is { } at) distance = Math.Min(distance, Vector2.Distance(at, c.WorldPosition));
            if (distance < (c.Submarine is null ? DangerRange : ShutInRange) && (nearest is not { } n || distance < n.Item2)) nearest = (c, distance);
        }
        return nearest;
    }

    /// <summary>Nothing hostile in open water within 100 m of the thing, nor inside the wreck it lies in.</summary>
    private static bool Quiet(Entity target) => !SubCache.GetHostiles().Any(c => !c.Removed && !c.IsDead && !c.IsIncapacitated
        && (c.Submarine is null ? Vector2.Distance(c.WorldPosition, target.WorldPosition) < DangerRange : c.Submarine == target.Submarine));

    /// <summary>He fled from a monster: not out again for two minutes (and then only if it is gone).</summary>
    internal static void Fled(Character mechanic) => SortieCut[mechanic.ID] = Timing.TotalTime;

    private static float timer;

    internal static IEnumerable<Character> Bots() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(Job));

    /// <summary>Just above the game's own "get back to safety" while outside (emergency − 10 = 80).</summary>
    internal const float OutsidePriority = AIObjectiveManager.EmergencyObjectivePriority - 9;

    /// <summary>
    /// Before going out: a diving suit with air that holds this depth (the game's own search for diving gear). True when he has one;
    /// otherwise the search runs as a sub-objective, and <paramref name="none"/> is called when there is no such suit aboard.
    /// Nobody of ours leaves the sub without one any more (before, some swam out in their uniforms and the pressure killed them).
    /// </summary>
    internal static bool Suited(Character c, Func<AIObjective, bool> runSearch)
    {
        if (c.Submarine is null || HumanAIController.HasDivingSuit(c)) return true;
        runSearch(new AIObjectiveFindDivingGear(c, needsDivingSuit: true, ((HumanAIController)c.AIController).ObjectiveManager));
        return false;
    }

    /// <summary>Safe in open water: a suit with air that holds the depth here.</summary>
    internal static bool SafeOutside(Character c) =>
        c.IsProtectedFromPressure && HumanAIController.HasDivingSuit(c);

    /// <summary>The console output, for the mining trip's messages (set on every update).</summary>
    internal static Action<string, Color?> Log { get; private set; } = (_, _) => { };

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        Log = print;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        foreach (var mechanic in Bots())
        {
            ReportOutsideWelding(mechanic);
            ReportInterruption(mechanic);
            // Ballast flora: he burns it out, his other work waits.
            if (Submarine.MainSub is { } main && Flora.Duty(mechanic, main, print)) continue;
            Duty(mechanic);
            if (TryStartMining(mechanic, force: false, out var line)) print(line, Color.LightBlue);
            else
            {
                if (mechanic == Bots().FirstOrDefault()) SayWhyNot(line);
                if (TryStartWreck(mechanic, force: false, out var wreckLine)) print(wreckLine, Color.LightBlue);
            }
        }
    }

    /// <summary>
    /// On a mining trip but something more urgent has taken over (the game's own safety, combat, gear search…): says what, once a
    /// minute, so the players can see why he turns back at the airlock.
    /// </summary>
    private static void ReportInterruption(Character mechanic)
    {
        if (mechanic.AIController is not HumanAIController ai || !ai.ObjectiveManager.Objectives.Any(o => o is MiningObjective)) return;
        var current = ai.ObjectiveManager.CurrentObjective;
        if (current is null or MiningObjective or LadderObjective) return;
        var what = current switch
        {
            AIObjectiveFindSafety => "ищу безопасное место (вода, давление или кислород)",
            AIObjectiveCombat => "бой",
            AIObjectiveFindDivingGear => "ищу водолазное снаряжение",
            AIObjectiveFixLeaks => "заделываю пробоину",
            AIObjectiveExtinguishFires => "тушу пожар",
            _ => current.GetType().Name.Replace("AIObjective", ""),
        };
        mechanic.Report($"Вылазка прервана: {what}.", identifier: "ntcslogistics.interrupted".ToIdentifier(), minDurationBetweenSimilar: 300);
        if (!SortieCut.TryGetValue(mechanic.ID, out var cut) || Timing.TotalTime - cut > 60)
            Log($"{mechanic.Name}: вылазка прервана — {current.GetType().Name}", Color.Orange);
        SortieCut[mechanic.ID] = Timing.TotalTime;
    }

    /// <summary>
    /// The game's own leak fixing sends a mechanic outside to weld a hole from the hull's outer side: said on the radio, so nobody
    /// wonders why he went out (it is not a mining trip).
    /// </summary>
    private static void ReportOutsideWelding(Character mechanic)
    {
        if (mechanic.Submarine is not null || mechanic.AIController is not HumanAIController ai) return;
        if (ai.ObjectiveManager.CurrentObjective is not (AIObjectiveFixLeaks or AIObjectiveFixLeak)) return;
        mechanic.Report("За бортом: заделываю пробоину снаружи корпуса.", identifier: "ntcslogistics.weldoutside".ToIdentifier(), minDurationBetweenSimilar: 90);
    }

    /// <summary>
    /// The mechanic's work by what the sub needs, first to last: leaks (the order to fix leaks); a broken ballast pump (repaired at
    /// once, before anything else — the ballast keeps the sub afloat); other mechanical devices below their repair threshold (the
    /// order to repair mechanical systems); nothing — no order, so he is free for mining.
    /// Before, the order to fix leaks stood always: with no leak to fix, the game's bot under that order just stood and repaired
    /// nothing.
    /// </summary>
    private static void Duty(Character mechanic)
    {
        if (Submarine.MainSub is not { } sub || mechanic.AIController is not HumanAIController ai) return;
        var manager = ai.ObjectiveManager;
        if (manager.Objectives.Any(o => o is MiningObjective or SalvageObjective) || mechanic.Submarine != sub && mechanic.Submarine is not null) return;

        // Outer gaps and repairables from the shared cache (tester's fix).
        var outerGaps = SubCache.GetOuterGaps(sub);
        for (int i = 0; i < outerGaps.Count; i++)
            if (Leaks.Real(outerGaps[i], sub))
            {
                // In distress every second one of the mechanics is at the pumps and the grid, the others at the holes.
                if (Grid.Crisis && Hands(sub) is { Count: >= 2 } hands && hands.IndexOf(mechanic) % 2 == 0 && Engineer.Distress(mechanic, sub, Log)) return;
                if (Machinist(mechanic, manager, sub)) return;
                Order(mechanic, "fixleaks");
                return;
            }

        if (Engineer.Distress(mechanic, sub, Log)) return;

        static bool Needs(Item i) => i.Repairables.Any(r => r.IsBelowRepairThreshold);
        var mine = new List<Item>();
        var repairables = SubCache.GetRepairables(sub);
        for (int i = 0; i < repairables.Count; i++)
        {
            var (item, rep) = repairables[i];
            if (!item.Removed && item.Submarine == sub && Payroll.Kind(rep) == "mechanical" && Needs(item)) mine.Add(item);
        }
        var ballast = mine.Where(i => i.GetComponent<Pump>() is not null && i.CurrentHull is { } h
                && (h.IsWetRoom || h.RoomName.Contains("ballast", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i.ConditionPercentage).FirstOrDefault();
        // One man at the pump: three mechanics were sent to the same one and jammed the ladder of the ballast with the medics who came
        // after them (Legat-3, 16:19). The others take the next job.
        if (ballast is not null && Bots().Any(o => o != mechanic && (o.SelectedItem == ballast
                || o.AIController is HumanAIController oa && oa.ObjectiveManager.Objectives.Any(x => x is AIObjectiveRepairItem { IsCompleted: false } r && r.Item == ballast))))
        {
            mine.RemoveAll(i => i == ballast);
            ballast = null;
        }
        if (ballast is not null)
        {
            if (!manager.Objectives.Any(o => o is AIObjectiveRepairItem r && r.Item == ballast) && mechanic.SelectedItem != ballast)
            {
                manager.AddObjective(new AIObjectiveRepairItem(mechanic, ballast, manager, priorityModifier: 2, isPriority: true));
                mechanic.Report($"Чиню балластный насос ({ballast.ConditionPercentage:0}%).", identifier: $"ntcslogistics.ballast.{ballast.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
            return;
        }
        if (mine.Count > 0) { Order(mechanic, "repairmechanical"); return; }
        // Nothing to do: off duty (free for mining).
        if (mechanic.CurrentOrders?.FirstOrDefault(o => o.Identifier is { } id && (id == "fixleaks" || id == "repairmechanical")) is { } standing)
            mechanic.SetOrder(standing.GetDismissal(), isNewOrder: true, speak: false, force: true);
    }

    /// <summary>
    /// While there are leaks: of three mechanics and more one sees to the machines the sub cannot do without — the ballast pumps, the other
    /// pumps, the engine. All four went after the leaks, one of which nobody could get to, and for nine minutes the Legat lay flooded and
    /// without way: not one pump, nor the engine, was touched (25 Dec, 19:51–20:00). True while he has such work.
    /// </summary>
    private static bool Machinist(Character mechanic, AIObjectiveManager manager, Submarine sub)
    {
        var crew = Hands(sub);
        if (crew.Count < 3 || crew[0] != mechanic) return false;
        var now = Timing.TotalTime;
        var broken = SubCache.GetRepairables(sub).Select(r => r.Item)
            .Where(i => !i.Removed && i.Submarine == sub && (i.GetComponent<Pump>() is not null || i.GetComponent<Engine>() is not null && !Grid.Drowned(i))
                && i.Repairables.Any(r => r.IsBelowRepairThreshold) && !(machineTried.TryGetValue(i.ID, out var at) && now - at.Since > 45 && now - at.Since < 120))
            .OrderBy(i => i.GetComponent<Pump>() is not null && i.CurrentHull is { IsWetRoom: true } ? 0 : i.GetComponent<Engine>() is not null ? 1 : 2)
            .ThenBy(i => i.ConditionPercentage).FirstOrDefault();
        if (broken is null) return false;
        // 45 s for one and no better: the next, and back to it in two minutes.
        if (!machineTried.TryGetValue(broken.ID, out var t) || now - t.Since >= 120 || broken.ConditionPercentage > t.Condition + 5) machineTried[broken.ID] = (now, broken.ConditionPercentage);
        if (mechanic.CurrentOrders?.FirstOrDefault(o => o.OrderGiver is null && o.Identifier is { } id && (id == "fixleaks" || id == "repairmechanical")) is { } standing)
            mechanic.SetOrder(standing.GetDismissal(), isNewOrder: true, speak: false, force: true);
        if (manager.Objectives.Any(o => o is AIObjectiveRepairItem r && r.Item == broken) || mechanic.SelectedItem == broken) return true;
        manager.Objectives.RemoveAll(o => o is AIObjectiveRepairItem r && r.Item != broken && machineTried.ContainsKey(r.Item.ID));
        manager.AddObjective(new AIObjectiveRepairItem(mechanic, broken, manager, priorityModifier: 2, isPriority: true));
        mechanic.Report($"Течи — на вас, я чиню: {broken.Name} ({broken.ConditionPercentage:0}%).", identifier: $"ntcslogistics.machine.{broken.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        Log($"механик {mechanic.Name}: при течах — чинит «{broken.Name}» ({broken.ConditionPercentage:0}%, {broken.CurrentHull?.DisplayName.Value ?? "?"})", Color.LightBlue);
        return true;
    }

    /// <summary>The mechanics aboard and free of errands outside, always in the same order.</summary>
    private static List<Character> Hands(Submarine sub) => Bots().Where(b => b.Submarine == sub && b.AIController is HumanAIController a
        && !a.ObjectiveManager.Objectives.Any(o => o is MiningObjective or SalvageObjective)).OrderBy(b => b.ID).ToList();

    private static readonly Dictionary<ushort, (double Since, float Condition)> machineTried = new();

    internal static void NewRound() => machineTried.Clear();

    private static void Order(Character mechanic, string id)
    {
        if (mechanic.CurrentOrders?.Any(o => o.Identifier == id) ?? true) return;
        if (!OrderPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab)) return;
        mechanic.SetOrder(new Order(prefab, (Entity?)null, (ItemComponent?)null, null).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
            isNewOrder: true, speak: false, force: true);
    }

    /// <summary>
    /// Sends the mechanic out for minerals when it makes sense. With <paramref name="force"/> (the console command) the
    /// "submarine stands still" and "mechanic is idle" checks are skipped. <paramref name="line"/> says what happened or why not.
    /// </summary>
    internal static bool TryStartMining(Character mechanic, bool force, out string line)
    {
        if (Engineer.LastRod && !force) { line = "остался один стержень — идём к станции"; return false; }
        // Under our own guns he works with monsters about; where no gun reaches, only in quiet water.
        var covered = CoveredOre();
        if (!CanGoOut(mechanic, force, out line, out var manager, out var sub, covered.Count > 0)) return false;
        if (mechanic.Inventory.FindItemByIdentifier(MiningObjective.Cutter, recursive: true) is null
            && !Census.FindOwnUnits([MiningObjective.Cutter.Value], mechanic).Any())
        {
            line = "на борту нет плазменного резака — добывать нечем";
            // In multiplayer the console is the server's: the reason he does not go goes on the radio (once in 5 minutes).
            mechanic.Report("Добыча невозможна: на борту нет плазменного резака. Заявка: плазменный резак — 1 — добыча — важно.",
                identifier: "ntcslogistics.nocutter".ToIdentifier(), minDurationBetweenSimilar: 300);
            return false;
        }

        // Never the minerals another mechanic is already going for: before, every idle mechanic was sent for the same ones and the
        // rest milled about at the airlock while the first swam off with them.
        var taken = Taken();
        var minerals = Minerals(sub).Where(m => !taken.Contains(m) && (covered.Contains(m) || Quiet(m)))
            .OrderBy(m => covered.Contains(m) ? 0 : 1).Take(MiningObjective.MaxPerTrip).ToList();
        if (minerals.Count == 0) { line = $"в радиусе {Range / 100:0} м минералов нет (по заданию — {MissionRange / 100:0} м) или рядом монстр, а орудия туда не достают"; return false; }

        // Asked only when there is something to go for: he used to say «не пойду» every minute, docked and with no ore about too.
        if (!force && !minerals.Any(covered.Contains) && Morale.AfraidOutside(mechanic)) { Morale.Refuse(mechanic); line = $"{mechanic.Name} боится выходить наружу"; return false; }
        manager.AddObjective(new MiningObjective(mechanic, manager, minerals, sub));
        mechanic.Report($"Выхожу за борт за минералами: {minerals.Count} шт., до {minerals.Max(m => DistanceToHull(sub, m.WorldPosition)) / 100:0} м. Шлюз — на выход.", identifier: "ntcslogistics.mining".ToIdentifier(), minDurationBetweenSimilar: 60);
        line = $"{mechanic.Name}: выхожу за минералами — {string.Join(", ", minerals.Select(m => m.Name).Distinct())} ({minerals.Count}{(minerals.Any(covered.Contains) ? ", под прикрытием орудий" : "")})";
        return true;
    }

    /// <summary>
    /// "Idle" includes his standing fix-leaks order with nothing to fix (leaks are checked separately): before, that order alone
    /// made him count as busy, so he never went out. The first mechanic is the crew's miner: going out comes before everything but
    /// emergencies (fire, flooding, combat — priority 80 and up, or a leak to weld). The others go only when they have nothing else to do.
    /// </summary>
    private static bool Idle(Character mechanic, AIObjectiveManager manager, bool force)
    {
        if (force) return true;
        var miner = Bots().FirstOrDefault() == mechanic;
        return miner
            ? !(manager.CurrentObjective is { } cur && (cur.Priority >= 80 || cur is AIObjectiveFixLeak))
            : manager.CurrentObjective is null or AIObjectiveIdle or AIObjectiveFixLeaks;
    }

    /// <summary>The checks for any trip outside (minerals or a wreck): a bot, not out already, idle, the sub still, no leaks, no monsters.</summary>
    private static bool CanGoOut(Character mechanic, bool force, out string line, out AIObjectiveManager manager, out Submarine sub, bool covered = false)
    {
        line = "";
        manager = null!;
        sub = null!;
        if (mechanic.AIController is not HumanAIController ai) { line = "механик не бот"; return false; }
        manager = ai.ObjectiveManager;
        if (manager.Objectives.Any(o => o is MiningObjective)) { line = $"{mechanic.Name} уже на вылазке"; return false; }
        if (Submarine.MainSub is not { } main) { line = "нет подлодки"; return false; }
        sub = main;
        if (!Idle(mechanic, manager, force)) { line = $"{mechanic.Name} занят"; return false; }
        if (Outpost.Docked()) { line = "у аванпоста наружу не выходим"; return false; }
        // Battle alert, or turned back by danger within the last two minutes: no going out for minerals. The miner went out a third
        // time, saying «мне нужен кислород», thirty seconds before the Charybdis came.
        if (!force && !covered && Readiness.Current >= Readiness.Grade.Повышенная) { line = "боевая тревога — наружу не выходим"; return false; }
        if (!force && SortieCut.TryGetValue(mechanic.ID, out var cutAt) && Timing.TotalTime - cutAt < (covered ? 20 : 120)) { line = $"{mechanic.Name} только что вернулся из-за опасности"; return false; }
        if (mechanic.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear)?.OwnInventory?.AllItems
                .FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier())) is { } ownTank && ownTank.Condition < 50
            && !SubCache.GetOxygenSources(main).Any(i => !i.Removed && i.Condition > 90 && i.ParentInventory?.Owner is not Character))
        { line = $"{mechanic.Name}: в баллоне мало кислорода, запасных нет"; return false; }
        if (!force && sub.Velocity.Length() > 1f) { line = "подлодка движется — наружу не выходим"; return false; }
        if (!force && Navigator.Approaching) { line = "навигатор ещё подводит лодку к точке задания — ждём"; return false; }
        // A leak is a hole in a wall; an open hatch or door to the outside (an airlock, the docking hatch) is not.
        if (SubCache.GetOuterGaps(main).Any(g => Leaks.Real(g, main))) { line = "есть пробоины — сначала их"; return false; }
        if (SubCache.GetHostiles().Any(c => c.Submarine == main && !c.IsDead)) { line = "враг на борту — наружу не выходим"; return false; }
        if (Threat(main, null, giantsOnly: covered) is { } threat)
        { line = $"рядом {Ustav.ContactName(threat.Foe)}, {threat.Distance / 100:0} м — наружу не выходим"; return false; }
        // Deeper than the best suit aboard can take: the pressure would crush him (and the game turns him back at the hatch anyway).
        var depth = Level.Loaded?.GetRealWorldDepth(main.WorldPosition.Y) ?? 0;
        var bestSuit = Item.ItemList
            .Where(i => !i.Removed && (i.Submarine == main || i.GetRootInventoryOwner() == mechanic))
            .Select(i => i.GetComponent<Wearable>()?.PressureProtection ?? 0)
            .DefaultIfEmpty(0).Max();
        if (bestSuit > 0 && bestSuit < depth)
        {
            line = $"слишком глубоко: лучший скафандр на борту держит {bestSuit:0} м, здесь {depth:0} м";
            mechanic.Report($"Выход за борт невозможен: глубина {depth:0} м, скафандры держат {bestSuit:0} м.",
                identifier: "ntcslogistics.toodeep".ToIdentifier(), minDurationBetweenSimilar: 300);
            return false;
        }
        return true;
    }

    /// <summary>Marks loot brought from a wreck (kept with the item in the save): the captain sells it at the next outpost.</summary>
    internal static readonly Identifier SalvageTag = "ntcs_salvage".ToIdentifier();

    /// <summary>How far from our hull a wreck's loot and dead are fetched: 300 m.</summary>
    internal const float WreckRange = 30000;
    /// <summary>Loot worth less than this (base price, mk) stays in the wreck: no swimming for a bandage.</summary>
    internal const int MinLootPrice = 40;

    /// <summary>
    /// A trip to a sunken sub (a wreck whose guardian brain is dead or absent): its valuables — minerals, and anything worth
    /// <see cref="MinLootPrice"/> mk or more that fits in a pocket — and one of its dead per trip, dragged aboard for the medic.
    /// </summary>
    internal static bool TryStartWreck(Character mechanic, bool force, out string line)
    {
        if (!CanGoOut(mechanic, force, out line, out var manager, out var sub)) return false;
        var loot = Loot(sub).Where(Quiet).Take(MiningObjective.MaxPerTrip).ToList();
        var bodies = WreckBodies(sub).Where(Quiet).Take(1).ToList();
        if (loot.Count == 0 && bodies.Count == 0) { line = $"в радиусе {WreckRange / 100:0} м с затонувших подлодок брать нечего (или там враги)"; return false; }
        if (!force && Morale.AfraidOutside(mechanic)) { Morale.Refuse(mechanic); line = $"{mechanic.Name} боится выходить наружу"; return false; }
        manager.AddObjective(new MiningObjective(mechanic, manager, loot, sub, bodies));
        var parts = new List<string>();
        if (loot.Count > 0) parts.Add($"добыча: {loot.Count} шт.");
        if (bodies.Count > 0) parts.Add($"тело: {bodies[0].Name}");
        var what = string.Join(", ", parts);
        mechanic.Report($"Выхожу за борт к затонувшей подлодке — {what}. Шлюз — на выход.", identifier: "ntcslogistics.wreck".ToIdentifier(), minDurationBetweenSimilar: 60);
        line = $"{mechanic.Name}: к затонувшей подлодке — {what}" + (loot.Count > 0 ? $" ({string.Join(", ", loot.Select(i => i.Name).Distinct())})" : "");
        return true;
    }

    /// <summary>A wreck we may enter: no living guardian brain (Thalamus) in it.</summary>
    internal static bool SafeWreck(Submarine? s) => s is { Info.Type: SubmarineType.Wreck } && s.WreckAI is not { IsAlive: true };

    /// <summary>Things worth taking from the wrecks in range: not fixed, not on anyone, in good enough shape; nearest first.</summary>
    internal static IEnumerable<Item> Loot(Submarine sub)
    {
        var taken = Taken();
        return Item.ItemList
            .Where(i => !i.Removed && SafeWreck(i.Submarine) && i.Condition > 0
                && i.GetComponent<Pickable>() is not null && i.GetComponent<Holdable>() is not { Attached: true }
                && i.GetRootInventoryOwner() is not Character
                && !i.HasTag("crate".ToIdentifier()) && !taken.Contains(i) && !MiningObjective.Unreachable.Contains(i)
                && (SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value) || (i.Prefab.DefaultPrice?.Price ?? 0) >= MinLootPrice)
                && DistanceToHull(sub, i.WorldPosition) < WreckRange)
            .OrderBy(i => DistanceToHull(sub, i.WorldPosition));
    }

    /// <summary>The dead in the wrecks in range that nobody holds, nearest first.</summary>
    internal static IEnumerable<Character> WreckBodies(Submarine sub)
    {
        var taken = Taken();
        return Character.CharacterList
            .Where(c => c.IsDead && c.IsHuman && !c.Removed && c.SelectedBy is null && SafeWreck(c.Submarine) && !taken.Contains(c)
                && !MiningObjective.Unreachable.Contains(c)
                && DistanceToHull(sub, c.WorldPosition) < WreckRange)
            .OrderBy(c => DistanceToHull(sub, c.WorldPosition));
    }

    /// <summary>What a mechanic is already going for: two never swim for the same thing.</summary>
    private static HashSet<Entity> Taken() => Bots()
        .Select(b => b.AIController as HumanAIController)
        .SelectMany(ai => ai?.ObjectiveManager.Objectives.OfType<MiningObjective>() ?? Enumerable.Empty<MiningObjective>())
        .SelectMany(m => m.Targets)
        .ToHashSet();

    private static HashSet<Item> coveredOre = [];
    private static double coveredAt = -1000;

    /// <summary>The ore in reach that our guns hold, looked over every four seconds while the sub stands.</summary>
    private static HashSet<Item> CoveredOre()
    {
        if (Timing.TotalTime - coveredAt is >= 0 and < 4) return coveredOre;
        coveredAt = Timing.TotalTime;
        coveredOre = Submarine.MainSub is not { } sub || sub.Velocity.Length() > 1 || Outpost.Docked() ? []
            : Minerals(sub).Take(20).Where(m => Cover.Covers(sub, m.WorldPosition)).ToHashSet();
        return coveredOre;
    }

    /// <summary>The ore of the mission by this point, not yet taken.</summary>
    internal static List<Item> MissionOre(Vector2 point) => !MissionPoints().Any(p => Vector2.Distance(p, point) < 1500) ? []
        : Item.ItemList.Where(i => !i.Removed && i.Submarine is null && i.ParentInventory is null
            && SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value) && Vector2.Distance(i.WorldPosition, point) < 3000).ToList();

    /// <summary>Minerals lying in the level (not in a submarine, not carried) within range of the hull, nearest first.</summary>
    internal static IEnumerable<Item> Minerals(Submarine sub)
    {
        var wanted = MissionPoints();
        return Item.ItemList
        .Where(i => !i.Removed && i.Submarine is null && i.ParentInventory is null
            && SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value) && !MiningObjective.Unreachable.Contains(i)
            && DistanceToHull(sub, i.WorldPosition) is var away
            && (away < Range || away < MissionRange && wanted.Any(p => Vector2.DistanceSquared(p, i.WorldPosition) < 3000f * 3000f)))
        .OrderBy(i => wanted.Any(p => Vector2.DistanceSquared(p, i.WorldPosition) < 3000f * 3000f) ? 0 : 1)
        .ThenBy(i => DistanceToHull(sub, i.WorldPosition));
    }

    /// <summary>Distance from a point to the submarine's outer edge (0 inside it).</summary>
    internal static float DistanceToHull(Submarine sub, Vector2 point)
    {
        var b = sub.Borders;
        if (b.Width == 0) return Vector2.Distance(point, sub.WorldPosition);
        float left = sub.WorldPosition.X + b.X, right = left + b.Width;
        float top = sub.WorldPosition.Y + b.Y, bottom = top - b.Height;
        var dx = Math.Max(Math.Max(left - point.X, 0), point.X - right);
        var dy = Math.Max(Math.Max(bottom - point.Y, 0), point.Y - top);
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>
/// Takes a plasma cutter, swims to each mineral, cuts it off the wall for 30 seconds, puts it in a pocket, then returns aboard and
/// leaves the haul on the floor.
/// </summary>
internal sealed class MiningObjective : AIObjective
{
    internal const int MaxPerTrip = 6;

    /// <summary>
    /// Things he could not swim to this round (no path — inside a wall, behind rock): never sent for again until the next round.
    /// Before, he came back empty-handed and went straight out for the same unreachable ore, over and over.
    /// </summary>
    internal static readonly Beyond Unreachable = new();
    internal static readonly Identifier Cutter = "plasmacutter".ToIdentifier();
    /// <summary>Seconds of cutting with the plasma cutter to free one mineral.</summary>
    internal const float CutSeconds = 30;
    /// <summary>A long trip at 200 m: up to 8 minutes, but the oxygen check below usually decides first.</summary>
    private const float MaxSeconds = 480;

    public override Identifier Identifier { get; set; } = "ntcs logistics mining".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    private readonly Queue<Item> targets;
    /// <summary>Dead to drag aboard from a wreck, after the loot (one per trip: both hands on the body).</summary>
    private readonly Queue<Character> bodies;
    private Character? dragging;
    private readonly bool needsCutter;
    private int pocketFails;
    private readonly Submarine home;

    /// <summary>Everything this trip is going for (so another mechanic does not swim for the same).</summary>
    internal IEnumerable<Entity> Targets => targets.Cast<Entity>().Concat(bodies).Concat(dragging is null ? Enumerable.Empty<Entity>() : new Entity[] { dragging });
    private readonly List<Item> haul = new();
    private AIObjectiveGoTo? gotoObjective;
    private AIObjectiveGetItem? getCutter;
    private AIObjectiveFindDivingGear? getSuit;
    private float cut;
    private float elapsed;
    private bool returning;
    /// <summary>A monster near: everything dropped, back to the sub at full speed.</summary>
    private bool fleeing;
    private float watch;
    private int returnFails;
    private PassExitObjective? pass;
    private AIObjectiveContainItem? loadCutter;
    public override bool ForceRun => fleeing;
    /// <summary>Leaving the sub: the outdoor point just past the exit hatch, then a few seconds of swimming straight away from it.</summary>
    private WayPoint? exitPoint;
    private Vector2 outward;
    private float clearTimer;
    private bool cleared;

    internal MiningObjective(Character character, AIObjectiveManager manager, IEnumerable<Item> minerals, Submarine home,
        IEnumerable<Character>? bodies = null)
        : base(character, manager, priorityModifier: 1)
    {
        targets = new Queue<Item>(minerals);
        this.bodies = new Queue<Character>(bodies ?? Enumerable.Empty<Character>());
        // Only minerals on the level walls need cutting; a wreck's loot is just picked up.
        needsCutter = targets.Any(t => t.Submarine is null);
        this.home = home;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // The crew's miner (first mechanic) puts mining above orders and chores; the others outside a little higher than inside,
        // so a diver does not drift off to small chores in open water.
        var miner = home == Submarine.MainSub && Mechanic.Bots().FirstOrDefault() == character;
        var basePriority = miner ? 72 : character.Submarine is null ? 30 : FabricateObjective.JobPriority;
        // Outside, the game's own safety check pulls back at priority 80 anyone whose task it does not know (it knows only its own
        // go-to orders, rescue, combat and exploring). That was the dance at the airlock: out, pulled back in, out again. While he
        // is safe out there (suit, air, the suit holds the depth) the trip outranks it; when he is not, it does not, and he goes in.
        if (character.CurrentHull is null && Mechanic.SafeOutside(character)) basePriority = Mechanic.OutsidePriority;
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.Sticky(this, objectiveManager, basePriority);
        // Fleeing, he does not turn round to fight (the game's own fights are 91–100).
        if (Priority > 0 && fleeing && character.Submarine != home) Priority = AIObjectiveManager.MaxObjectivePriority + 1;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;
    public override bool KeepDivingGearOn => !IsCompleted;

    /// <summary>
    /// The watch runs all the time, twice a second. Before, danger, air and the leaving sub were looked at only while he stood and
    /// cut: the work step does not run while he swims somewhere, so he swam on right into a monster's jaws.
    /// </summary>
    public override void Update(float deltaTime)
    {
        if ((watch -= deltaTime) <= 0 && !IsCompleted && !Abandon)
        {
            watch = 0.5f;
            Watch();
        }
        base.Update(deltaTime);
    }

    private void Watch()
    {
        // Under the guns he works on, whatever swims about: only a giant, or a bad wound, sends him home.
        var underGuns = targets.Count > 0 && targets.Peek() is { Submarine: null } ore && Cover.Covers(home, ore.WorldPosition)
            || character.Submarine is null && Cover.Covers(home, character.WorldPosition);
        if (!fleeing && Mechanic.Threat(home, character.WorldPosition, giantsOnly: underGuns && character.Vitality > character.MaxVitality * 0.5f) is { } threat)
        {
            fleeing = true;
            Mechanic.Fled(character);
            StopSwimming();
            var foe = Ustav.ContactName(threat.Foe);
            if (character.Submarine == home)
            {
                // Not out yet: he stays.
                character.Report($"Рядом {foe}, {threat.Distance / 100:0} м. За борт не иду.", identifier: "ntcslogistics.miningstay".ToIdentifier(), minDurationBetweenSimilar: 300);
                Mechanic.Log($"{character.Name}: выход отменён — {foe}, {threat.Distance / 100:0} м", Color.Orange);
                if (haul.Count == 0) { IsCompleted = true; return; }
            }
            else
            {
                // A body in tow would slow him down: left behind.
                if (dragging is not null)
                {
                    if (character.SelectedCharacter == dragging) character.DeselectCharacter();
                    dragging = null;
                }
                character.Report($"{foe}, {threat.Distance / 100:0} м! Бегу на лодку!", identifier: "ntcslogistics.miningflee".ToIdentifier(), minDurationBetweenSimilar: 20);
                Mechanic.Log($"{character.Name}: убегает на лодку — {foe}, {threat.Distance / 100:0} м", Color.Orange);
            }
            returning = true;
            cut = 0;
            return;
        }
        if (returning) return;
        if (OxygenLow() is { } o2) { StopSwimming(); Return($"кислород в баллоне {o2}%"); }
        else if (cleared && character.CurrentHull is null && !character.IsProtectedFromPressure) { StopSwimming(); Return("скафандр не держит давление на этой глубине"); }
        else if (SubLeaving() is { } why)
        {
            StopSwimming();
            returning = true;
            cut = 0;
            character.Report($"Лодка уходит ({why})! Возвращаюсь!", identifier: "ntcslogistics.subleaving".ToIdentifier(), minDurationBetweenSimilar: 30);
            Mechanic.Log($"{character.Name}: лодка уходит — {why}, возвращается", Color.Orange);
        }
        else Near();
    }

    private Item? nearing;
    private float best;
    private double bestAt;
    private bool straight;
    private float reach = Arm;
    /// <summary>At arm's length he cuts; pressed against the rock and no nearer — from as far as the cutter burns.</summary>
    private const float Arm = 150, FullReach = 300;

    /// <summary>
    /// The last metres to the ore. The game's walk ends 80 cm from it, and ore in a cleft of the rock lets nobody that near: it neither
    /// arrived nor gave up, and three men hung by the pyromorphite for four minutes without lighting the cutter (29 Dec, 18:31–18:35).
    /// In open water he swims straight at it; no nearer for some seconds — cuts from where he is, or leaves it.
    /// </summary>
    private void Near()
    {
        if (!cleared || character.CurrentHull is not null || targets.Count == 0 || targets.Peek() is not { Removed: false, Submarine: null, ParentInventory: null } ore) return;
        var now = Timing.TotalTime;
        var far = Vector2.Distance(character.WorldPosition, ore.WorldPosition);
        if (nearing != ore) { nearing = ore; best = far; bestAt = now; straight = nudged = false; reach = Arm; }
        if (far <= reach)
        {
            if (gotoObjective is not null) RemoveSubObjective(ref gotoObjective);
            bestAt = now;
            return;
        }
        if (far < best - 40) { best = far; bestAt = now; }
        var open = far < 3000 && Cover.Open(character.WorldPosition, ore.WorldPosition, 150);
        if (open && !straight && !nudged && gotoObjective is not null && now - bestAt < 6) { straight = true; RemoveSubObjective(ref gotoObjective); bestAt = now; }
        if (now - bestAt < (straight ? 5 : 15)) return;
        if (far <= FullReach && open) { reach = FullReach; RemoveSubObjective(ref gotoObjective); return; }
        if (straight) { straight = false; bestAt = now; nudged = true; return; }   // something in the way: round it by the game's path
        RemoveSubObjective(ref gotoObjective);
        Skip(ore, far);
    }

    private bool nudged;

    private void Skip(Item ore, float far)
    {
        character.Report($"До «{ore.Name}» не доплыть, следующий.", identifier: "ntcslogistics.unreachable".ToIdentifier(), minDurationBetweenSimilar: 20);
        Mechanic.Log($"{character.Name}: до «{ore.Name}» не доплыть, осталось {far / 100:0.#} м — берёт следующий", Color.Orange);
        Unreachable.Add(ore);
        if (targets.Count > 0 && targets.Peek() == ore) targets.Dequeue();
        nudged = false;
        cut = 0;
    }

    /// <summary>Whatever he was swimming for, he lets it be (the way home is set anew).</summary>
    private void StopSwimming()
    {
        RemoveSubObjective(ref gotoObjective);
        RemoveSubObjective(ref getCutter);
        RemoveSubObjective(ref getSuit);
        RemoveSubObjective(ref pass);
        RemoveSubObjective(ref loadCutter);
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;

        // Danger, air and the leaving sub: Watch. Back when done or out of time.
        if (!returning)
        {
            if (elapsed > MaxSeconds) Return("вышло время вылазки");
            else if (targets.Count == 0 && bodies.Count == 0) Return(haul.Count > 0 ? "добыча собрана" : "до добычи не добраться");
        }

        if (returning)
        {
            if (character.Submarine == home)
            {
                // Aboard: the haul goes on the floor, where the census counts it and the crew can store it.
                foreach (var item in haul.Where(i => !i.Removed && i.GetRootInventoryOwner() == character)) item.Drop(character);
                // The body stays where he let go of it, aboard: the medic takes it from there (bag or taken apart).
                var body = dragging is not null && character.SelectedCharacter == dragging ? dragging : null;
                if (body is not null) character.DeselectCharacter();
                character.Report($"Вернулся, принёс: {haul.Count} шт.{(body is not null ? $", тело {body.Name}" : "")}.",
                    identifier: "ntcslogistics.mined".ToIdentifier(), minDurationBetweenSimilar: 30);
                IsCompleted = true;
                return;
            }
            // Through an airlock, trying every one (Олег Ильин hung at the hull for six minutes, 26 Dec, 16:20–16:26).
            TryAddSubObjective(ref pass,
                constructor: () => new PassExitObjective(character, objectiveManager, home, home: true),
                onCompleted: () => RemoveSubObjective(ref pass),
                onAbandon: () => { RemoveSubObjective(ref pass); if (++returnFails >= 3) Abandon = true; });
            return;
        }

        // The plasma cutter first, from the submarine's stock (the game's own "get item" behaviour) — for minerals only.
        var cutter = character.Inventory.FindItemByIdentifier(Cutter, recursive: true);
        if (cutter is null && needsCutter)
        {
            TryAddSubObjective(ref getCutter,
                constructor: () => new AIObjectiveGetItem(character, Cutter, objectiveManager, equip: false),
                onCompleted: () => RemoveSubObjective(ref getCutter),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref getCutter);
                    character.Report("Не нашёл плазменный резак.", identifier: "ntcslogistics.nocutter".ToIdentifier(), minDurationBetweenSimilar: 60);
                    Abandon = true;
                });
            return;
        }

        if (!Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                onCompleted: () => RemoveSubObjective(ref getSuit),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref getSuit);
                    character.Report("Скафандра на эту глубину нет — за борт не иду.", identifier: "ntcslogistics.nosuit".ToIdentifier(), minDurationBetweenSimilar: 600);
                    Abandon = true;
                }))) return;
        // A tank in the cutter before going out: Радим swam to the ore, found the cutter empty and turned back (26 Dec, 18:29:38).
        if (!cleared && cutter is not null && needsCutter && character.Submarine is not null && !(cutter.OwnInventory?.AllItems.Any(i => i.Condition > 20) ?? false)
            && cutter.GetComponent<ItemContainer>() is { } fuel)
        {
            TryAddSubObjective(ref loadCutter,
                constructor: () => new AIObjectiveContainItem(character, "oxygentank".ToIdentifier(), fuel, objectiveManager) { ConditionLevel = 50, RemoveExisting = true },
                onCompleted: () => RemoveSubObjective(ref loadCutter),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref loadCutter);
                    character.Report("Резак пустой, баллона для него нет — за борт не иду.", identifier: "ntcslogistics.cutternone".ToIdentifier(), minDurationBetweenSimilar: 600);
                    Mechanic.Log($"{character.Name}: вылазки нет — резак пустой, заправить нечем", Color.Orange);
                    Mechanic.Fled(character);
                    Abandon = true;
                });
            return;
        }
        if (!cleared && !LeaveSub(deltaTime)) return;

        if (targets.Count == 0)
        {
            DragBody();
            return;
        }
        var target = targets.Peek();
        // A mineral is gone once anything holds it; a wreck's loot sits in its cabinets, gone once someone carries it.
        if (target.Removed || (target.Submarine is null ? target.ParentInventory is not null : target.GetRootInventoryOwner() is Character))
        {
            targets.Dequeue();
            cut = 0;
            return;
        }
        if (Vector2.Distance(character.WorldPosition, target.WorldPosition) > (target.Submarine is null && nearing == target ? reach : Arm))
        {
            if (straight && target.Submarine is null && nearing == target)
            {
                SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(target.WorldPosition - character.WorldPosition) * 2);
                return;
            }
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref gotoObjective);
                    var left = Vector2.Distance(character.WorldPosition, target.WorldPosition);
                    // The game knows no way there, but the water between is open: straight at it.
                    if (!nudged && target.Submarine is null && character.CurrentHull is null && left < 3000 && Cover.Open(character.WorldPosition, target.WorldPosition, 150))
                    {
                        nudged = straight = true;
                        nearing = target;
                        reach = Arm;
                        best = left;
                        bestAt = Timing.TotalTime;
                        return;
                    }
                    Skip(target, left);
                });
            return;
        }

        // A wreck's loot: into a pocket. Something that does not fit is left; three misfits in a row — pockets full, back.
        if (target.Submarine is not null)
        {
            targets.Dequeue();
            if (character.Inventory.TryPutItem(target, character, CharacterInventory.AnySlot))
            {
                haul.Add(target);
                if (!target.HasTag(Mechanic.SalvageTag)) target.AddTag(Mechanic.SalvageTag);
                pocketFails = 0;
            }
            else if (++pocketFails >= 3) Return("карманы полны");
            return;
        }
        if (cutter is null) { targets.Dequeue(); return; }

        // Cutting: the cutter in both hands, aimed at the mineral, fired for 30 seconds (it burns its own fuel).
        if (!character.HeldItems.Contains(cutter)
            && !character.Inventory.TryPutItem(cutter, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }))
            character.Inventory.TryPutItem(cutter, character, new List<InvSlotType> { InvSlotType.RightHand });
        if (!(cutter.OwnInventory?.AllItems.Any(i => i.Condition > 0) ?? false))
        {
            character.Report("Резак пуст, возвращаюсь.", identifier: "ntcslogistics.cutterempty".ToIdentifier(), minDurationBetweenSimilar: 60);
            returning = true;
            return;
        }
        character.CursorPosition = target.WorldPosition;
        if (character.Submarine is not null) character.CursorPosition -= character.Submarine.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        cut += deltaTime;
        if (cut < CutSeconds) return;

        cut = 0;
        var holdable = target.GetComponent<Holdable>();
        if (holdable is { Attached: true }) holdable.DeattachFromWall();
        if (character.Inventory.TryPutItem(target, character, CharacterInventory.AnySlot)) haul.Add(target);
        else returning = true; // pockets full
        nudged = false;
        Mechanic.Log($"{character.Name}: вырезал «{target.Name}»{(returning ? ", карманы полны" : "")}", Color.LightGreen);
        targets.Dequeue();
    }

    /// <summary>The next dead of the wreck: swims to him, takes hold, and heads back dragging him (the game drags whoever is selected).</summary>
    private void DragBody()
    {
        if (bodies.Count == 0) return;
        var body = bodies.Peek();
        if (body.Removed || body.SelectedBy is { } by && by != character)
        {
            bodies.Dequeue();
            return;
        }
        if (Vector2.Distance(character.WorldPosition, body.WorldPosition) > 150)
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(body, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () =>
                {
                    RemoveSubObjective(ref gotoObjective);
                    character.Report($"До тела {body.Name} не добраться.", identifier: "ntcslogistics.unreachable".ToIdentifier(), minDurationBetweenSimilar: 20);
                    Unreachable.Add(body);
                    bodies.Dequeue();
                });
            return;
        }
        bodies.Dequeue();
        character.SelectCharacter(body);
        dragging = body;
        Return($"тащу на борт тело {body.Name}");
    }

    /// <summary>
    /// Getting out without hanging at the hatch: first to the outdoor waypoint just past the nearest exit hatch (the game's own
    /// pathing, which opens the airlock doors), then straight away from the hull — up for a hatch on the roof — for a few seconds,
    /// and only then towards the mineral. True once clear of the sub.
    /// </summary>
    private bool LeaveSub(float deltaTime)
    {
        if (character.CurrentHull is not null)
        {
            // The nearest airlock; if it does not open, the next one, until all have been tried.
            TryAddSubObjective(ref pass,
                constructor: () => new PassExitObjective(character, objectiveManager, home, home: false),
                onCompleted: () =>
                {
                    if (pass?.Current is { } way)
                    {
                        exitPoint = way.Out;
                        outward = way.Out.WorldPosition - way.Door.WorldPosition;
                        outward = outward.LengthSquared() > 1 ? Vector2.Normalize(outward) : Vector2.UnitY;
                    }
                    RemoveSubObjective(ref pass);
                },
                onAbandon: () =>
                {
                    RemoveSubObjective(ref pass);
                    Mechanic.Fled(character);   // not again at once: he went round the same three airlocks four times in five minutes
                    character.Report("Через шлюзы не выйти — вылазку откладываю.", identifier: "ntcslogistics.exitfail".ToIdentifier(), minDurationBetweenSimilar: 300);
                    Abandon = true;
                });
            return false;
        }
        if (exitPoint is null) { cleared = true; return true; } // already outside

        // Outside: swim straight out (up from a roof hatch) for up to 4 s, until 3 m from the hatch.
        clearTimer += deltaTime;
        if (clearTimer < 4 && Vector2.Distance(character.WorldPosition, exitPoint.WorldPosition) < 300)
        {
            character.AIController.SteeringManager.SteeringManual(deltaTime, outward);
            return false;
        }
        cleared = true;
        return true;
    }

    /// <summary>Speed in km/h as the game shows it (sim units/s × 3.6); 500 m = 50 000 display units (100 per metre).</summary>
    internal const float LeaveSpeedKmh = 20, LeaveDistance = 50000;

    private string? SubLeaving()
    {
        var kmh = home.Velocity.Length() * 3.6f;
        if (kmh > LeaveSpeedKmh) return $"{(int)kmh} км/ч";
        var dist = Mechanic.DistanceToHull(home, character.WorldPosition);
        return character.Submarine is null && dist > LeaveDistance ? $"{(int)(dist / 100)} м от меня" : null;
    }

    /// <summary>Heads back, saying why on the radio (in multiplayer the console is the server's).</summary>
    private void Return(string why)
    {
        returning = true;
        cut = 0;
        character.Report($"Возвращаюсь на борт. Причина: {why}.", identifier: "ntcslogistics.miningback".ToIdentifier(), minDurationBetweenSimilar: 20);
        Mechanic.Log($"{character.Name}: возвращается — {why}", Color.Orange);
    }

    /// <summary>The suit's oxygen tank below 25%, in percent: time to head back. Null while there is enough (or aboard).</summary>
    private int? OxygenLow()
    {
        if (character.Submarine is not null) return null;
        var suit = character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) ?? character.Inventory.GetItemInLimbSlot(InvSlotType.Head);
        var tank = suit?.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier()));
        return tank is not null && tank.ConditionPercentage < 25 ? (int)tank.ConditionPercentage : null;
    }

    public override void Reset()
    {
        base.Reset();
        gotoObjective = null;
        getCutter = null;
        getSuit = null;
        exitPoint = null;
        pass = null;
        loadCutter = null;
        clearTimer = 0;
        cleared = false;
    }
}
