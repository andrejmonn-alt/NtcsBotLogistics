using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The RKKF's «Profsoyuz-19-N-1», a trade-union ship. It never docks. Each time it sails, with equal chance, it:
///   agitates by radio on its way past — three broadcasts of RKKF theses; some of our sailors come over, the crew pulls together;
///   escorts us for five minutes — alongside, every gun manned, shooting what comes at us;
///   sends a diving brigade — two of its mechanics swim over and weld our holes from outside, then swim back (no holes: it agitates);
///   calls the Komarik — announces that on our next crossing the Komarik will come to us with union people (traders or agitators).
/// It greets us in any case; on bad terms it only passes by curtly; at war it attacks. Its traders and agitators come on the Komarik.
/// </summary>
internal sealed class ProfsoyuzVisit : RkkfVisit
{
    private enum Mode { Radio, Convoy, Divers, CallKomarik, Pass }
    private enum Phase { Transit, Approach, Escort, Diving, Leave, Attack }
    private static readonly Random random = new();
    private Mode mode;
    private Phase phase;
    private double phaseStart;
    private bool hailed;
    private int broadcasts;
    private double lastBroadcast;
    private readonly List<Character> divers = new();

    internal ProfsoyuzVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => $"{ModeName}, {phase}";
    internal override bool HoldsUs => false;
    protected override bool CanHunt => phase is Phase.Transit or Phase.Leave or Phase.Escort;

    private string ModeName => mode switch
    {
        Mode.Radio => "агитация по рации",
        Mode.Convoy => "конвой",
        Mode.Divers => "водолазная бригада",
        Mode.CallKomarik => "вызов Комарика",
        _ => "транзит",
    };

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    private void Tell(string text, string key)
    {
        if (Commander is not { } cmd) return;
        if (Ustav.Radio(cmd, $"[К1] «{Name}», {Rank(cmd)} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.profsoyuz.{key}".ToIdentifier(), minDurationBetweenSimilar: 15))
            Ustav.Banner($"«{Name}»: {text}");
    }

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us || Rkkf.MainPath().Count < 2) return false;
        var from = Rkkf.StartPoint();
        Sub.SetPosition(from);
        CrewOrdersOff();
        if (StartWar()) { Go(Phase.Attack); return true; }
        mode = Rkkf.Current == Rkkf.Stance.Bad ? Mode.Pass : (Mode)random.Next(4);
        if (mode is Mode.Convoy or Mode.Divers)
        {
            Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition));
            Go(Phase.Approach);
        }
        else
        {
            Travel(Rkkf.ExitRoad(from));
            Go(Phase.Transit);
        }
        Print($"РККФ: «{Name}» — {ModeName}", Color.LightBlue);
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        Say("attacked");
        TurnHostile();
        Go(Phase.Attack);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase == Phase.Attack) { War(us); return; }
        CrewOrdersOff();
        ArmTurrets();
        if (phase != Phase.Diving && (Emergency(us) || Hunt())) return;
        var near = Vector2.Distance(Sub.WorldPosition, us.WorldPosition);
        switch (phase)
        {
            case Phase.Transit:
                if (near < 8000) Greet(us);
                if (mode == Mode.Radio && hailed) Broadcast();
                if (Travel() || Elapsed > 900) Depart();
                break;

            case Phase.Approach:
                if (Elapsed > 0 && (int)Elapsed % 20 == 0) Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 1500)));
                if (near < 2500 || Travel())
                {
                    Greet(us);
                    if (mode == Mode.Divers && !SendDivers(us)) { mode = Mode.Radio; Travel(Rkkf.ExitRoad(Sub.WorldPosition)); Go(Phase.Transit); break; }
                    Go(mode == Mode.Convoy ? Phase.Escort : Phase.Diving);
                }
                else if (Elapsed > 600) Leave("не догнали подлодку");
                break;

            case Phase.Escort:
                // Alongside, guns manned, for five minutes.
                HoldAt(us.WorldPosition + new Vector2(us.Borders.Width / 2f + Sub.Borders.Width / 2f + 600, 300));
                ManGuns();
                if (Elapsed > 300)
                {
                    Tell("Сопровождение окончено. Дальше сами, товарищи. Удачи!", "escortdone");
                    Leave("сопровождение окончено");
                }
                break;

            case Phase.Diving:
                HoldAt(us.WorldPosition + new Vector2(0, us.Borders.Height / 2f + Sub.Borders.Height / 2f + 500));
                Dive(us);
                break;

            case Phase.Leave:
                if (Travel() || Elapsed > 600) Depart();
                break;
        }
    }

    private void Greet(Submarine us)
    {
        if (hailed) return;
        hailed = true;
        Tell(mode switch
        {
            Mode.Pass => $"«{Ustav.CallSign(us)}», идём своим курсом. Дистанцию держите.",
            Mode.Radio => $"«{Ustav.CallSign(us)}», «{Name}» идёт мимо. Включите приём — профсоюзная политинформация для экипажа.",
            Mode.Convoy => $"«{Ustav.CallSign(us)}», «{Name}» встаёт к вам в конвой. Орудия укомплектованы, прикроем.",
            Mode.Divers => $"«{Ustav.CallSign(us)}», вижу пробоины в вашем корпусе. Высылаю водолазную бригаду профсоюза.",
            _ => $"«{Ustav.CallSign(us)}», «{Name}» на связи. Сообщаю: следующим рейсом к вам придёт Комарик с людьми профсоюза. Ждите.",
        }, "hail");
        if (mode == Mode.CallKomarik) Rkkf.UnionCalled = true;
        Print($"РККФ: «{Name}» — {ModeName}", Color.LightBlue);
    }

    // ---------------------------------------------------------------- radio agitation

    private void Broadcast()
    {
        if (broadcasts >= 3 || Timing.TotalTime - lastBroadcast < 20) return;
        lastBroadcast = Timing.TotalTime;
        broadcasts++;
        Tell(TalkDebate.Thesis(random, "rkkf"), $"radio{broadcasts}");
        if (broadcasts < 3) return;
        // After the last broadcast: whoever listened may come over.
        var won = new List<string>();
        foreach (var bot in Character.CharacterList.Where(b => b.IsBot && !b.IsDead && b.IsOurCrew() && Morale.Of(b).Side != "rkkf"))
        {
            var side = Morale.Of(bot).Side;
            var chance = side == "none" ? 0.25 : side is "coalition" or "huskcult" ? 0.08 : 0.15;
            if (random.NextDouble() >= chance) continue;
            Morale.Of(bot).Side = "rkkf";
            won.Add(bot.Name);
            bot.Speak("А ведь по рации дело говорят...", delay: 3, identifier: $"ntcslogistics.radiowon.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        }
        Esteem.Solidarity(1, "после радиопередачи профсоюза");
        Print($"РККФ: радиопередача «{Name}» окончена{(won.Count > 0 ? $" — на сторону РККФ перешли: {string.Join(", ", won)}" : "")}", Color.LightBlue);
    }

    // ---------------------------------------------------------------- escort

    private void ManGuns()
    {
        if (!OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab)) return;
        var turrets = Item.ItemList.Where(i => i.Submarine == Sub && i.Condition > 0 && i.GetComponent<Turret>() is not null).ToList();
        var manned = Crew.SelectMany(c => c.CurrentOrders ?? new List<Order>()).Where(o => o.Identifier == "operateweapons")
            .Select(o => o.TargetItemComponent?.Item).ToHashSet();
        foreach (var g in Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && c.CurrentOrders?.Any(o => o.Identifier == "operateweapons") != true))
        {
            var turret = turrets.FirstOrDefault(t => !manned.Contains(t));
            if (turret is null) return;
            manned.Add(turret);
            g.SetOrder(new Order(prefab, turret, turret.GetComponent<Turret>()).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
        }
    }

    // ---------------------------------------------------------------- divers

    private static List<Gap> Holes(Submarine us) =>
        Gap.GapList.Where(g => !g.IsRoomToRoom && g.Open > 0 && g.Submarine == us && g.ConnectedDoor is null).ToList();

    private bool SendDivers(Submarine us)
    {
        if (Holes(us).Count == 0) return false;
        divers.AddRange(Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.HasJob("mechanic")).Take(2));
        if (divers.Count == 0) divers.AddRange(Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander).Take(2));
        if (divers.Count == 0) return false;
        foreach (var (id, _) in new[] { ("divingsuit", 0), ("weldingtool", 0), ("weldingfueltank", 0), ("oxygentank", 0) })
            if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p))
                foreach (var d in divers.Where(d => d.Inventory?.FindItemByIdentifier(p.Identifier, recursive: true) is null))
                    Entity.Spawner?.AddItemToSpawnQueue(p, d.Inventory);
        Print($"РККФ: водолазы «{Name}» плывут к нам — {string.Join(", ", divers.Select(d => d.Name))}", Color.LightGreen);
        return true;
    }

    private void Dive(Submarine us)
    {
        var holes = Holes(us);
        var working = Elapsed < 240 && holes.Count > 0;
        foreach (var d in divers.Where(d => !d.IsDead && !d.IsIncapacitated))
        {
            if (d.AIController is not HumanAIController ai) continue;
            if (working)
            {
                if (ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveFixLeak)) continue;
                var hole = holes.OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, d.WorldPosition))
                    .FirstOrDefault(g => !divers.Any(o => o.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(x => x is AIObjectiveFixLeak f && f.Leak == g)));
                if (hole is not null) ai.ObjectiveManager.AddObjective(new AIObjectiveFixLeak(hole, d, ai.ObjectiveManager, isPriority: true));
            }
            else if (d.Submarine != Sub && Hull.HullList.FirstOrDefault(h => h.Submarine == Sub) is { } home
                     && !ai.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home))
            {
                ai.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveFixLeak);
                ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, d, ai.ObjectiveManager, getDivingGearIfNeeded: false) { AllowGoingOutside = true, CloseEnough = 120 });
            }
        }
        if (working) return;
        var back = divers.All(d => d.IsDead || d.IsIncapacitated || d.Submarine == Sub);
        if (!back && Elapsed < 360) return;
        Tell(holes.Count == 0 ? "Пробоины заварены. Бригада на борту. Удачи, товарищи!" : $"Не успели все: осталось пробоин — {holes.Count}. Бригада возвращается.", "divedone");
        Leave("водолазы вернулись");
    }

    private void Leave(string why)
    {
        if (Rkkf.MainPath().Count == 0) { Hide(); return; }
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Print($"РККФ: «{Name}» уходит — {why}", Color.LightBlue);
        Go(Phase.Leave);
    }
}
