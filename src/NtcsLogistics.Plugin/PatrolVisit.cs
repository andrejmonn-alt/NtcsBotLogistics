using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The Coalition's patrol shuttle («Патрульное судно коалиции»). Comes out somewhere on the main passage, out of sight, closes in and
/// orders our sub to stop for a search; our captain stops, and it docks on top of us the way the Komarik does (its bottom hatch on
/// our top one). Its guards come aboard and walk our rooms for a couple of minutes — stolen goods and calyx extract are confiscated,
/// as at an outpost — then go back; it undocks and leaves along the passage, where it disappears.
/// Fired upon — its people hurt or its hull hit by one of ours — it undocks and fights: the crew turns hostile and the captain's
/// ship orders put the gunner on the chaingun against us.
/// </summary>
internal sealed class PatrolVisit : RkkfVisit
{
    private enum Phase { Approach, Hail, Align, Descend, Docked, Leave, Attack }

    private Phase phase;
    private double phaseStart;
    private double nextReport;
    private DockingPort? theirs, ours;
    private readonly List<InspectObjective> search = new();
    private readonly List<AbductObjective> raids = new();

    /// <summary>Docked with an arrest on: our security leaves its guards alone.</summary>
    internal bool Raiding => phase == Phase.Docked && raids.Any(r => !r.IsCompleted && !r.Abandon);

    /// <summary>A stun gun with darts and handcuffs for the guard who makes the arrest.</summary>
    private static void ArrestGear(Character g)
    {
        if (g.Inventory is not { } inv) return;
        if (inv.FindItem(i => i.HasTag(Tags.StunnerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("stungun".ToIdentifier(), out var gun))
            Entity.Spawner?.AddItemToSpawnQueue(gun, inv, onSpawned: s =>
            {
                if (!ItemPrefab.Prefabs.TryGet("stungundart".ToIdentifier(), out var dart)) return;
                if (s.OwnInventory is { } mag) Entity.Spawner?.AddItemToSpawnQueue(dart, mag);
                for (var i = 0; i < 3; i++) Entity.Spawner?.AddItemToSpawnQueue(dart, inv);
            });
        if (inv.FindItem(i => i.HasTag(Tags.HandLockerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var cuffs))
            Entity.Spawner?.AddItemToSpawnQueue(cuffs, inv);
    }
    private bool searchStarted;
    private static readonly HashSet<Structure> watchedWalls = new();
    private static PatrolVisit? current;

    internal PatrolVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    protected override bool Rkkfish => false;
    internal override string Who => $"патруль Коалиции «{Name}»";
    internal override string State => phase.ToString();
    internal override bool HoldsUs => phase is Phase.Hail or Phase.Align or Phase.Descend or Phase.Docked;

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    /// <summary>A line from their commander on channel 1, also as a notice on every screen.</summary>
    private void Tell(string text, string key)
    {
        if (Commander is not { } cmd) return;
        var rank = cmd.HasJob("captain") ? "капитан" : "патрульный";
        if (Ustav.Radio(cmd, $"[К1] Патруль Коалиции «{Name}», {rank} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.patrol.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"Патруль Коалиции «{Name}»: {text}");
    }

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us) return false;
        var path = Rkkf.MainPath();
        if (path.Count == 0) return false;
        // Somewhere on the passage, out of sight of us (120 m+) and away from both outposts.
        var start = Rkkf.StartOfLevel();
        var end = Rkkf.EndOfLevel();
        var spots = path.Where(p => Vector2.Distance(p, us.WorldPosition) > 12000
            && Vector2.Distance(p, start) > 6000 && Vector2.Distance(p, end) > 6000).ToList();
        var spot = spots.Count > 0 ? spots[new Random().Next(spots.Count)] : Rkkf.StartPoint();
        Sub.SetPosition(spot);
        current = this;
        CrewOrdersOff();
        // Its hull hit by one of ours (a turret, a gun, a charge): that is an attack too.
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == Sub && watchedWalls.Add(w)))
            wall.OnHealthChanged += (attacker, damage) =>
            {
                if (damage > 0 && attacker is not null && attacker.IsOurCrew() && current?.Sub == wall.Submarine) current.Provoke(attacker, "обстрел патруля");
            };
        Go(Phase.Approach);
        Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition));
        Print($"Коалиция: патруль «{Name}» вышел на главный проход в {(int)(Vector2.Distance(spot, us.WorldPosition) / 100)} м от нас", Color.LightBlue);
        return true;
    }

    internal override void CrewHurt(Character attacker, Character victim) => Provoke(attacker, $"нападение на {victim.Name}");

    /// <summary>Fired upon: off our hatch, crew hostile, guns on us.</summary>
    private void Provoke(Character attacker, string why)
    {
        if (phase == Phase.Attack || Done) return;
        if (theirs is { Docked: true }) theirs.Undock();
        Tell("По нам открыт огонь! Отвечаем огнём!", "fire");
        TurnHostile();
        Go(Phase.Attack);
        Print($"Коалиция: патруль «{Name}» открывает огонь — {why} ({attacker.Name})", Color.OrangeRed);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed))
        {
            Print($"Коалиция: экипаж патруля «{Name}» погиб", Color.OrangeRed);
            Done = true;
            return;
        }
        if (phase != Phase.Attack)
        {
            CrewOrdersOff();
            ArmTurrets();
        }

        switch (phase)
        {
            case Phase.Approach:
                if (Elapsed > 0 && (int)Elapsed % 20 == 0) Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 2000)));
                // Every 30 s: how far, how fast, whether the helm has power (to see why it does not come).
                if (Timing.TotalTime >= nextReport)
                {
                    nextReport = Timing.TotalTime + 30;
                    Print($"Коалиция: патруль идёт к нам — {(int)(Vector2.Distance(Sub.WorldPosition, us.WorldPosition) / 100)} м, скорость {Sub.Velocity.Length():0.0}, штурвал {(Helm?.HasPower == true ? "под током" : "без тока")}, автопилот {(Helm?.AutoPilot == true ? "вкл" : "выкл")}", null);
                }
                if (Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 6000 || Travel())
                {
                    HoldAt(Sub.WorldPosition);
                    Hail(us);
                    Go(Phase.Hail);
                }
                else if (Elapsed > 600) Leave("не догнали подлодку");
                break;

            case Phase.Hail:
                HoldAt(Sub.WorldPosition);
                if (Elapsed > 10)
                {
                    ours = KomarikVisit.OurTopPort(us);
                    theirs = KomarikVisit.LowerPortOf(Sub);
                    if (ours is null || theirs is null)
                    {
                        Tell("Стыковка невозможна. Досмотр отменяется, следуйте своим курсом.", "nodock");
                        Leave("нет подходящих узлов");
                        break;
                    }
                    Tell("Заходим на стыковку сверху. Держите позицию.", "approach");
                    ResetDetour();
                    Go(Phase.Align);
                }
                break;

            case Phase.Align:
            {
                var target = DockedPosition() + new Vector2(0, 1000);
                var over = AlignAbove(us, target);
                var off = Sub.WorldPosition - target;
                if (over && Math.Abs(off.X) < 40 && Math.Abs(off.Y) < 150 && Sub.Velocity.Length() < 0.5f) Go(Phase.Descend);
                else if (Elapsed > 360) Leave("не смогли встать над узлом");
                break;
            }

            case Phase.Descend:
            {
                var target = DockedPosition();
                HoldAt(target);
                var gap = theirs!.Item.WorldPosition - ours!.Item.WorldPosition;
                if (Math.Abs(Sub.WorldPosition.X - target.X) > 120) { ResetDetour(); Go(Phase.Align); break; }
                if (Math.Abs(gap.X) < 40 && Math.Abs(gap.Y) < 150 + ours.DockedDistance)
                {
                    theirs.Dock(ours);
                    Tell("Стыковка выполнена. Досмотровая группа поднимается на борт. Оружие не применять.", "docked");
                    Print($"Коалиция: патруль «{Name}» пристыковался — досмотр", Color.Orange);
                    Go(Phase.Docked);
                }
                else if (Elapsed > 180) Leave("стыковка не удалась");
                break;
            }

            case Phase.Docked:
                Docked(us);
                break;

            case Phase.Leave:
                if (Travel() || Elapsed > 600) Depart();
                break;

            case Phase.Attack:
                // The captain's ship orders fight; the search party aboard fights where it stands. Over when the crew is gone.
                if (Elapsed > 900 && Character.CharacterList.Where(c => c.IsPlayer && !c.IsDead).All(c => Vector2.Distance(c.WorldPosition, Sub.WorldPosition) > 20000))
                    Hide();
                break;
        }
    }

    private void Hail(Submarine us)
    {
        var wanted = Wanted.WantedAboard("coalition").Select(c => c.Name).ToList();
        Tell(wanted.Count > 0
            ? $"Подлодка «{Ustav.CallSign(us)}», говорит патруль Коалиции «{Name}». У вас на борту разыскиваемый: {string.Join(", ", wanted)}. Застопорить ход! Принять группу задержания."
            : $"Подлодка «{Ustav.CallSign(us)}», говорит патруль Коалиции «{Name}». Застопорить ход! Приготовиться к досмотру.", "hail");
        if (OurCommander is { } cmd)
            cmd.Report($"Патруль Коалиции, вас понял. Стопорим ход, стыковку сверху разрешаю. Экипажу — оружие не применять.",
                delay: 5, identifier: "ntcslogistics.patrolok".ToIdentifier(), minDurationBetweenSimilar: 30);
        Print($"Коалиция: патруль «{Name}» требует остановиться для досмотра", Color.Orange);
    }

    /// <summary>The guards walk our rooms (split between them), searching each; when all are back aboard, it undocks.</summary>
    private void Docked(Submarine us)
    {
        var party = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander).ToList();
        if (!searchStarted)
        {
            searchStarted = true;
            Inspection.Seized.Clear();
            var guards = party.Where(c => c.HasJob("securityofficer")).ToList();
            if (guards.Count == 0) guards = party.Take(2).ToList();
            // The wanted first: one guard for each (the rest search). Never the last player alive in the game.
            var alive = Character.CharacterList.Count(c => !c.IsBot && !c.IsDead && c.IsHuman);
            var wanted = Wanted.WantedAboard("coalition").Where(c => c.Submarine == us).Take(Math.Max(0, alive - 1)).ToList();
            foreach (var target in wanted)
            {
                if (guards.FirstOrDefault() is not { } g || g.AIController is not HumanAIController gai) break;
                guards.Remove(g);
                ArrestGear(g);
                var raid = new AbductObjective(g, gai.ObjectiveManager, target, Sub, Print);
                raids.Add(raid);
                gai.ObjectiveManager.AddObjective(raid);
                Print($"Коалиция: {g.Name} идёт за разыскиваемым {target.Name}", Color.OrangeRed);
            }
            if (raids.Count > 0)
                Ustav.Banner($"Патруль Коалиции: ордер на арест — {string.Join(", ", raids.Select(r => r.Target.Name))}. Не препятствовать!");
            var rooms = Hull.HullList.Where(h => h.Submarine == us).OrderBy(h => h.WorldPosition.X).ToList();
            for (var i = 0; i < guards.Count; i++)
            {
                var mine = rooms.Where((_, k) => k % guards.Count == i).ToList();
                if (guards[i].AIController is not HumanAIController ai) continue;
                var job = new InspectObjective(guards[i], ai.ObjectiveManager, mine, Print, () => phase == Phase.Docked, "Досмотр патруля Коалиции");
                search.Add(job);
                ai.ObjectiveManager.AddObjective(job);
            }
            Ustav.Banner($"Досмотр патруля Коалиции: на борт поднимаются {guards.Count} чел. Ищут краденое и экстракт каликса.");
            Print($"Коалиция: досмотр — {string.Join(", ", guards.Select(g => g.Name))}, отсеков {rooms.Count}", Color.Orange);
            if (guards.Count == 0) { Undock("Досмотр не проводится. Следуйте своим курсом."); return; }
        }
        // All of them done and back aboard their shuttle (or 5 minutes gone; 7 with an arrest): off.
        var done = search.All(j => j.Finished) && raids.All(r => r.IsCompleted || r.Abandon) && party.All(c => c.Submarine == Sub);
        if (!done && raids.Count > 0 && Elapsed < 420 && Elapsed >= 300) return;
        if (!done && Elapsed < 300)
        {
            // Done searching but still on our side: back home.
            var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
            if (home is not null)
                foreach (var c in party.Where(c => c.Submarine != Sub && search.Any(j => j.Finished)
                             && c.AIController is HumanAIController a && !a.ObjectiveManager.Objectives.OfType<InspectObjective>().Any(o => !o.Finished)
                             && !a.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home)))
                    if (c.AIController is HumanAIController ai) ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, c, ai.ObjectiveManager) { CloseEnough = 100 });
            return;
        }
        Undock(Inspection.Seized.Count == 0 ? "Досмотр окончен, нарушений нет. Счастливого пути." : "Досмотр окончен, запрещённое изъято. Следуйте своим курсом.");
    }

    private void Undock(string line)
    {
        // Whoever they arrested and carried aboard goes with them.
        foreach (var r in raids.Where(r => r.Aboard)) Prison.Take(r.Target, "coalition", Print);
        theirs?.Undock();
        Tell(line, "undock");
        Leave("досмотр окончен");
    }

    /// <summary>Off along the main passage to the far end of the level, where it disappears.</summary>
    private void Leave(string why)
    {
        if (theirs is { Docked: true }) theirs.Undock();
        if (Rkkf.MainPath().Count == 0) { Hide(); return; }
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Print($"Коалиция: патруль «{Name}» уходит — {why}", Color.LightBlue);
        Go(Phase.Leave);
    }

    /// <summary>Where the shuttle has to be for its bottom hatch to sit right on our top one.</summary>
    private Vector2 DockedPosition()
    {
        var offset = theirs!.Item.WorldPosition - Sub.WorldPosition;
        return ours!.Item.WorldPosition + new Vector2(0, ours.DockedDistance) - offset;
    }
}
