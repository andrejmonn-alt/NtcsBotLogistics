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
    /// <summary>Sent for a wanted man (−50): no talks, no search of the hold — docks, takes him, leaves.</summary>
    internal bool Hunter => Mission.Prefab.Tags.Contains(Rkkf.ArrestTag);
    private List<Character> Quarry => Wanted.WantedAboard(Faction, Wanted.Hunted).ToList();

    private enum Phase { Approach, Hail, Align, Descend, Docked, Hover, Redock, Pickup, Leave, Attack }

    private Phase phase;
    private double phaseStart;
    private double nextReport;
    private DockingPort? theirs, ours;
    private readonly List<InspectObjective> search = new();
    private readonly List<AbductObjective> raids = new();
    /// <summary>The patrol's walls watched for our fire, with the handler on each (taken off at round end and unload).</summary>
    private static readonly Dictionary<Structure, Structure.OnHealthChangedHandler> watchedWalls = new();

    /// <summary>Whose patrol: the Coalition's (its patrol sub) or the separatists' (the Kapsul-56B), from the mission's faction.</summary>
    internal override string Faction { get; }
    /// <summary>"Коалиции" / "сепаратистов": whose patrol, in the genitive.</summary>
    internal string Of => Faction == "separatists" ? "сепаратистов" : "Коалиции";
    /// <summary>Its name at the head of a console line.</summary>
    private string Side => Faction == "separatists" ? "Сепаратисты" : "Коалиция";

    internal PatrolVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print)
    {
        Faction = mission.Prefab.ConfigElement.GetAttributeIdentifier("faction", Faction.ToIdentifier()).Value.ToLowerInvariant();
    }

    protected override bool Rkkfish => false;
    protected override bool SkipsRock => false;
    internal override string Who => $"патруль {Of} «{Name}»";
    internal override string State => phase switch
    {
        Phase.Approach => "идёт к нам",
        Phase.Hail => "требует остановиться",
        Phase.Align or Phase.Descend => "заходит на стыковку",
        Phase.Docked => "досматривает нас",
        Phase.Hover or Phase.Redock or Phase.Pickup => "ждёт своих людей",
        Phase.Attack => "атакует нас",
        _ => "уходит",
    };
    internal override bool HoldsUs => phase is Phase.Hail or Phase.Align or Phase.Descend or Phase.Docked or Phase.Hover or Phase.Redock or Phase.Pickup;

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    /// <summary>A line from their commander on channel 1, also as a notice on every screen.</summary>
    private void Tell(string text, string key)
    {
        if (Commander is not { } cmd) return;
        var rank = cmd.HasJob("captain") ? "капитан" : "патрульный";
        if (Ustav.Radio(cmd, $"[К1] Патруль {Of} «{Name}», {rank} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.patrol.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"Патруль {Of} «{Name}»: {text}");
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
        // The arrest shuttle: the nearest spot out of sight.
        var spot = spots.Count == 0 ? Rkkf.StartPoint()
            : Hunter ? spots.OrderBy(p => Vector2.DistanceSquared(p, us.WorldPosition)).First() : spots[new Random().Next(spots.Count)];
        Sub.SetPosition(spot);
        CrewOrdersOff();
        // Its hull hit by one of ours (a turret, a gun, a charge): that is an attack too.
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == Sub && !w.Removed && !watchedWalls.ContainsKey(w)).ToList())
        {
            Structure.OnHealthChangedHandler handler = (attacker, damage) =>
            {
                if (damage > 0 && attacker is not null && attacker.IsOurCrew() && !Done) Provoke(attacker, "обстрел патруля");
            };
            watchedWalls[wall] = handler;
            wall.OnHealthChanged += handler;
        }
        Go(Phase.Approach);
        Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition));
        if (Hunter) Hideout.Call(us, Quarry, Of);
        Print($"{Side}: {(Hunter ? "арестный челнок" : "патруль")} «{Name}» вышел на главный проход в {(int)(Vector2.Distance(spot, us.WorldPosition) / 100)} м от нас", Color.LightBlue);
        return true;
    }

    /// <summary>Takes the fire handlers off the patrol's walls (round end and unload: a handler left on a wall keeps the plugin in memory).</summary>
    internal static void ClearWalls()
    {
        CultVisit.ClearWalls();
        PasserVisit.ClearWalls();
        foreach (var (wall, handler) in watchedWalls)
        {
            try { wall.OnHealthChanged -= handler; }
            catch { /* closing */ }
        }
        watchedWalls.Clear();
    }

    protected override void OnCrewHurt(Character attacker, Character victim)
    {
        if (!victim.IsDead) Provoke(attacker, $"нападение на {victim.Name}");   // a blow to a body is not an attack
    }

    /// <summary>Fired upon: off our hatch, crew hostile, guns on us.</summary>
    private void Provoke(Character attacker, string why)
    {
        if (phase == Phase.Attack || Done) return;
        if (theirs is { Docked: true }) Off();
        Tell("По нам открыт огонь! Отвечаем огнём!", "fire");
        TurnHostile();
        Go(Phase.Attack);
        Print($"{Side}: патруль «{Name}» открывает огонь — {why} ({attacker.Name})", Color.OrangeRed);
    }

    /// <summary>
    /// A bot of ours commands: the Coalition is fired upon on sight. Its patrol within 60 m, a loaded gun of ours that bears on it, and our own sub
    /// sound; not while people of ours are out saving somebody. A living captain decides for himself.
    /// </summary>
    private Character? WeOpenFire(Submarine us)
    {
        if (Faction != "coalition" || Rkkf.Other(this)?.HoldsUs == true || SunkenRescue.Active || phase is not (Phase.Approach or Phase.Hail)) return null;
        if (Captain.Bot() is not { IsBot: true } boss || Outpost.Docked() || Flooding(us) > 0.3f) return null;
        if (Mechanic.DistanceToHull(us, Sub.WorldPosition) - Math.Min(Sub.Borders.Width, Sub.Borders.Height) / 2f > 6000) return null;
        return SubCache.GetTurrets(us).Any(t => Navigator.Gun(t.Item) && !Guard.Explosive(t.Item) && Navigator.Ready(t.Turret)
            && t.Turret.IsWithinAimingRadius(Sub.WorldPosition)) ? boss : null;
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (WeOpenFire(us) is { } boss)
        {
            boss.Report($"Судно Коалиции «{Name}» в секторе. Расчётам — огонь!", channel: Channel.Command, identifier: "ntcslogistics.redfire".ToIdentifier(), minDurationBetweenSimilar: 30);
            Provoke(boss, "наш капитан приказал стрелять по Коалиции");
        }
        if (Crew.All(c => c.IsDead || c.Removed))
        {
            Print($"{Side}: экипаж патруля «{Name}» погиб", Color.OrangeRed);
            if (theirs is { Docked: true }) Off();
            Done = true;
            return;
        }
        if (phase != Phase.Attack)
        {
            CrewOrdersOff();
            ArmTurrets();
            if (Hunter)
            {
                Hideout.Update(Quarry, Crew, phase is Phase.Align or Phase.Descend or Phase.Docked || Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 6000, Print);
                if (phase == Phase.Leave) Hideout.Release(Print);
                // The RKKF attacks the Coalition on sight: it answers, without turning off its course.
                if (Faction == "coalition" && Rkkf.Other(this) is { Faction: "rkkf", Done: false } red && Vector2.Distance(red.Position, Sub.WorldPosition) < 6000) Gunnery(red.Sub);
            }
        }

        switch (phase)
        {
            case Phase.Approach:
                if (Elapsed > 0 && (int)Elapsed % 20 == 0) Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 2000)));
                // Every 30 s: how far, how fast, whether the helm has power (to see why it does not come).
                if (Timing.TotalTime >= nextReport)
                {
                    nextReport = Timing.TotalTime + 30;
                    Print($"{Side}: патруль идёт к нам — {(int)(Vector2.Distance(Sub.WorldPosition, us.WorldPosition) / 100)} м, скорость {Sub.Velocity.Length():0.0}, балласт {ShipCare.BallastFill(Sub) * 100:0}%, воды всего {Flooding(Sub) * 100:0}%, глубина {(int)Sub.RealWorldDepth} м, штурвал {(Helm?.HasPower == true ? "под током" : "без тока")}, автопилот {(Helm?.AutoPilot == true ? "вкл" : "выкл")}", null);
                }
                var near = Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 6000;
                var arrived = near || Travel();
                // Rock over our hatch: nowhere to come down. It keeps by us and hails once we are in open water.
                if (arrived && KomarikVisit.OurTopPort(us) is { } hatch && !RoomAbove(hatch))
                {
                    if (Elapsed > 600) { Leave("над нашим люком всё время скала"); break; }
                    if (near) Stay();
                    if (Timing.TotalTime - crampedAt is < 0 or > 90)
                    {
                        crampedAt = Timing.TotalTime;
                        Tell("Над вашим верхним люком скала, пристыковаться негде. Выходите на открытую воду, следуем за вами.", "cramped");
                        Print($"{Side}: над нашим люком скала — патруль ждёт, пока выйдем на открытую воду", Color.Orange);
                    }
                }
                else if (arrived)
                {
                    Stay();
                    if (Hunter) Demand(); else Hail(us);
                    Go(Phase.Hail);
                }
                else if (Elapsed > 600) Leave("не догнали подлодку");
                break;

            case Phase.Hail:
                Stay();
                if (Hunter) { StraightIn(us); break; }
                Protocol(us);
                if (Elapsed > 34)
                {
                    ours = KomarikVisit.OurTopPort(us);
                    theirs = KomarikVisit.LowerPortOf(Sub);
                    if (ours is null || theirs is null)
                    {
                        Tell("Стыковка невозможна. Досмотр отменяется, следуйте своим курсом.", "nodock");
                        Leave($"нет подходящих узлов ({(ours is null ? "у нас нет свободного верхнего люка" : "")}{(ours is null && theirs is null ? ", " : "")}{(theirs is null ? "у них нет свободного нижнего" : "")})");
                        break;
                    }
                    Tell($"Заходим на стыковку к верхнему узлу. Держите позицию, ход не давать до команды «отстыковка».", "approach");
                    ResetDetour();
                    Go(Phase.Align);
                }
                break;

            case Phase.Align:
            {
                var target = DockedPosition() + new Vector2(0, LineUp);
                var over = AlignAbove(us, target);
                if (over) Glide(us, target, 2);
                KeepStill(us);
                var off = Sub.WorldPosition - target;
                if (Vector2.Distance(Sub.WorldPosition, target) < 3000) PostOurGuards();
                if (over && Math.Abs(off.X) < 60 && Math.Abs(off.Y) < 200 && (Sub.Velocity - us.Velocity).Length() < 1.2f)
                {
                    Tell("Над узлом. Начинаем спуск, контакт через несколько секунд.", "descend");
                    OurCommander?.Report("Патруль, вижу вас над узлом. Спуск разрешаю, люк открыт.", delay: 4,
                        identifier: "ntcslogistics.patroldescend".ToIdentifier(), minDurationBetweenSimilar: 30);
                    Go(Phase.Descend);
                }
                else if (Elapsed > 360) Leave("не смогли встать над узлом");
                break;
            }

            case Phase.Descend:
            {
                var target = DockedPosition();
                HoldAt(target);
                Glide(us, target, 0.8f);
                KeepStill(us);
                var gap = theirs!.Item.WorldPosition - ours!.Item.WorldPosition;
                if (Math.Abs(Sub.WorldPosition.X - target.X) > 250) { ResetDetour(); Go(Phase.Align); break; }
                if (Math.Abs(gap.X) < 60 && Math.Abs(gap.Y) < 150 + ours.DockedDistance)
                {
                    theirs.Dock(ours);
                    Boarding.Bridge(ours, Print);
                    Print($"{Side}: «{Name}» пристыковался — {(Hunter ? "группа ареста идёт на борт" : "сначала наш осмотр челнока")}", Color.Orange);
                    step = Step.OurCheck;
                    stepStart = Timing.TotalTime;
                    Go(Phase.Docked);
                }
                else if (Elapsed > 180) Leave("стыковка не удалась");
                break;
            }

            case Phase.Docked:
                if (Hunter) Seize(us); else Docked(us);
                break;

            case Phase.Hover:
                Hover(us);
                break;

            case Phase.Redock:
                Redock(us);
                break;

            case Phase.Pickup:
                Pickup(us);
                break;

            case Phase.Leave:
                if (Travel() || Elapsed > 600) Depart();
                break;

            case Phase.Attack:
                // The captain's ship orders fire the guns; the rest dock and come down to us. The search party aboard fights where it stands. Over when the crew is gone.
                if (Hunter) Hideout.Release(Print);
                Assault(us);
                if (Elapsed > 900 && raid != Raid.Aboard && !Crew.Any(c => !c.IsDead && c.Submarine == us) && Character.CharacterList.Where(c => c.IsPlayer && !c.IsDead).All(c => Vector2.Distance(c.WorldPosition, Sub.WorldPosition) > 20000))
                    Hide();
                break;
        }
    }

    private enum Raid { Chase, Align, Descend, Aboard }
    private Raid raid;
    private double raidSince = -1, nextArms;
    private readonly HashSet<Character> boarders = new();

    private void Next(Raid r) { raid = r; raidSince = Timing.TotalTime; }

    /// <summary>
    /// Attacked, the patrol does not stand off and wait: it runs after us, comes down on our top hatch whether we stop or not, and everybody but the
    /// commander and the medic goes down to us with a submachine gun. On 30 Dec it hung 120–260 m off for a quarter of an hour, and two of its men went
    /// out in their shirts to weld the hull at 1700 m: the boarding party wears combat suits now.
    /// </summary>
    private void Assault(Submarine us)
    {
        if (raidSince < 0)
        {
            Next(Raid.Chase);
            Rkkf.GrantAccess(Crew);
            Tell("Берём вас на абордаж. Сложить оружие!", "assault");
        }
        if (Timing.TotalTime >= nextArms) { nextArms = Timing.TotalTime + 5; foreach (var c in Crew) ArmBoarder(c); }
        var time = Timing.TotalTime - raidSince;
        switch (raid)
        {
            case Raid.Chase:
                theirs = KomarikVisit.LowerPortOf(Sub);
                ours = KomarikVisit.OurTopPort(us);
                var far = Vector2.Distance(Sub.WorldPosition, us.WorldPosition);
                if (theirs is not null && ours is { } hatch && far < 8000 && RoomAbove(hatch))
                {
                    ResetDetour();
                    Next(Raid.Align);
                    Print($"{Side}: «{Name}» идёт на абордаж", Color.OrangeRed);
                    break;
                }
                if (far < 3500) { Stay(); break; }
                if (Timing.TotalTime >= nextReport) { nextReport = Timing.TotalTime + 15; Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 2000))); }
                else Travel();
                break;

            case Raid.Align:
            {
                if (ours is not { Docked: false } || theirs is null) { Next(Raid.Chase); break; }
                var target = DockedPosition() + new Vector2(0, LineUp);
                var over = AlignAbove(us, target);
                if (over) Glide(us, target, 3, 4000);
                var off = Sub.WorldPosition - target;
                if (over && Math.Abs(off.X) < 80 && Math.Abs(off.Y) < 250) Next(Raid.Descend);
                else if (time > 150) Next(Raid.Chase);
                break;
            }

            case Raid.Descend:
            {
                if (ours is not { Docked: false } || theirs is null) { Next(Raid.Chase); break; }
                var target = DockedPosition();
                HoldAt(target);
                Glide(us, target, 1.5f);
                var gap = theirs.Item.WorldPosition - ours.Item.WorldPosition;
                if (Math.Abs(gap.X) < 60 && Math.Abs(gap.Y) < 150 + ours.DockedDistance)
                {
                    theirs.Dock(ours);
                    Boarding.Bridge(ours, Print);
                    Ustav.Banner($"Абордаж! Патруль {Of} «{Name}» на верхнем узле!");
                    Print($"{Side}: «{Name}» пристыковался силой — десант пошёл вниз", Color.OrangeRed);
                    Next(Raid.Aboard);
                }
                else if (Math.Abs(Sub.WorldPosition.X - target.X) > 350 || time > 60) { ResetDetour(); Next(Raid.Align); }
                break;
            }

            case Raid.Aboard:
                if (theirs is not { Docked: true }) { Next(Raid.Chase); break; }
                if (!Crew.Any(c => !c.IsDead && !c.IsIncapacitated && c != Commander && !c.HasJob("medicaldoctor"))) { Leave("десант перебит"); break; }
                foreach (var c in Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && !c.HasJob("medicaldoctor") && c.AIController is HumanAIController))
                {
                    var manager = ((HumanAIController)c.AIController).ObjectiveManager;
                    if (manager.Objectives.Any(o => o is BoardObjective { IsCompleted: false, Abandon: false })) continue;
                    if (boarders.Add(c))
                    {
                        // From the guns and the machines: down the hatch.
                        foreach (var o in c.CurrentOrders?.Where(o => o.Identifier != "dismissed").ToList() ?? []) c.SetOrder(o.GetDismissal(), isNewOrder: true, speak: false, force: true);
                        c.SelectedItem = null;
                    }
                    manager.AddObjective(new BoardObjective(c, manager, us));
                }
                break;
        }
    }

    private readonly HashSet<Character> dressed = new();

    /// <summary>A submachine gun with four magazines and a combat suit with a full tank, once each.</summary>
    private void ArmBoarder(Character c)
    {
        if (c.IsDead || c.Removed || c.Inventory is not { } inv || !dressed.Add(c)) return;
        ItemPrefab.Prefabs.TryGet("smgmagazine".ToIdentifier(), out var magazine);
        if (c != Commander && inv.FindItemByIdentifier("smg".ToIdentifier(), recursive: true) is null && ItemPrefab.Prefabs.TryGet("smg".ToIdentifier(), out var smg))
            Entity.Spawner?.AddItemToSpawnQueue(smg, inv, onSpawned: gun => { if (magazine is not null && gun.OwnInventory is { } slot) Entity.Spawner?.AddItemToSpawnQueue(magazine, slot); });
        if (c != Commander && magazine is not null) for (var i = 0; i < 3; i++) Entity.Spawner?.AddItemToSpawnQueue(magazine, inv);
        if (HumanAIController.HasDivingSuit(c) || !ItemPrefab.Prefabs.TryGet("combatdivingsuit".ToIdentifier(), out var suit)) return;
        Entity.Spawner?.AddItemToSpawnQueue(suit, c.WorldPosition, c.Submarine, onSpawned: worn =>
        {
            if (c.IsDead || c.Removed) return;
            inv.GetItemInLimbSlot(InvSlotType.OuterClothes)?.Drop(c);
            inv.TryPutItem(worn, c, [InvSlotType.OuterClothes]);
            if (worn.OwnInventory is { } box && ItemPrefab.Prefabs.TryGet("oxygentank".ToIdentifier(), out var tank)) Entity.Spawner?.AddItemToSpawnQueue(tank, box);
        });
    }

    private double crampedAt = -1000;

    /// <summary>Lining up or coming down: tells us to stop if a player drives on, and every 30 s logs how it stands (to see why it cannot dock).</summary>
    private void KeepStill(Submarine us)
    {
        if (us.Velocity.Length() > 1)
            Tell("Вы не стоите на месте! Застопорить ход, иначе стыковка невозможна.", "stop");
        if (Timing.TotalTime < nextReport) return;
        nextReport = Timing.TotalTime + 30;
        var off = theirs!.Item.WorldPosition - ours!.Item.WorldPosition;
        Print($"{Side}: стыковка ({(phase == Phase.Align ? "встаёт над узлом" : "спускается")}) — до узла {off.X / 100:0.0} м вбок, {off.Y / 100:0.0} м вверх; скорость {Sub.Velocity.Length():0.0}, наша {us.Velocity.Length():0.0}; в пути ещё {DetourLeft} точек", null);
    }

    /// <summary>The patrol's hull number: КП- and four digits, steady for the same sub.</summary>
    private string Number => $"КП-{Math.Abs((Sub.Info?.Name ?? Name).Aggregate(23, (h, ch) => unchecked(h * 37 + ch)) % 9000) + 1000}";

    private void Hail(Submarine us)
    {
        protocolStep = 0;
        Tell($"Подлодка «{Ustav.CallSign(us)}», говорит патрульное судно {Of} «{Name}», бортовой {Number}. "
            + "По уставу патрульной службы: застопорить ход, лечь в дрейф, назвать себя, порт выхода и порт назначения.", "hail");
        Print($"{Side}: патруль «{Name}» требует остановиться для досмотра", Color.Orange);
    }

    private int protocolStep;

    /// <summary>
    /// The formal exchange before docking (≈35 s): they hail; our commander answers (name, crew, ports); they state the reason
    /// (routine inspection or a warrant) and the order of docking; we confirm the top hatch ready; they come in.
    /// </summary>
    private void Protocol(Submarine us)
    {
        var map = GameMain.GameSession?.Campaign?.Map;
        var from = map?.CurrentLocation?.DisplayName.Value ?? "неизвестно";
        var to = map?.SelectedLocation is { } dest && dest != map.CurrentLocation ? dest.DisplayName.Value : "не определён";
        var crew = Character.CharacterList.Count(c => !c.IsDead && c.IsHuman && c.IsOurCrew());
        var cmd = OurCommander;
        switch (protocolStep)
        {
            case 0 when Elapsed > 6:
                protocolStep = 1;
                cmd?.Report($"Патруль {Of} «{Name}», говорит «{Ustav.CallSign(us)}», {cmd.Name}. Ход застопорен, лежим в дрейфе. "
                    + $"На борту {crew} человек. Вышли из «{from}», следуем в «{to}».",
                    identifier: "ntcslogistics.patrolp1".ToIdentifier(), minDurationBetweenSimilar: 30);
                break;
            case 1 when Elapsed > 14:
            {
                protocolStep = 2;
                var hunted = Wanted.WantedAboard(Faction, Wanted.Inspected).Select(c => c.Name).ToList();
                Tell(hunted.Count > 0
                    ? $"Принято, «{Ustav.CallSign(us)}». Основание: ордер на арест — {string.Join(", ", hunted)}. Разыскиваемым оставаться на месте. "
                      + "Открыть верхний стыковочный узел, экипажу собраться, оружие убрать. Сопротивление будет пресечено."
                    : $"Принято, «{Ustav.CallSign(us)}». Основание: плановый досмотр — краденое. "
                      + "Открыть верхний стыковочный узел, экипажу собраться, оружие убрать.", "reason");
                break;
            }
            case 2 when Elapsed > 23:
                protocolStep = 3;
                cmd?.Report($"«{Name}», вас понял. Верхний узел свободен, люк открыт, экипаж предупреждён. Стыковку разрешаю.",
                    identifier: "ntcslogistics.patrolp3".ToIdentifier(), minDurationBetweenSimilar: 30);
                break;
            case 3 when Elapsed > 30:
                protocolStep = 4;
                Tell("Подтверждаю. Внимание экипажу: досмотровая группа поднимается после стыковки. Выполнять её требования.", "confirm");
                break;
        }
    }

    // ---------------------------------------------------------------- the boarding protocol
    //
    //  Align/Descend: our security takes post at our top hatch, guns in hand.
    //  Docked:  1) our security (bots) walks the shuttle's rooms — the shuttle is searched first;
    //           2) everyone on the shuttle comes down to us;
    //  Hover:   3) the shuttle undocks and hangs right over our hatch; its guards search our rooms (and arrest the wanted);
    //           4) when done, the whole party gathers at our hatch;
    //  Redock:  5) only then it docks again;
    //  Pickup:  6) the party (with whoever they arrested) goes up; it undocks and leaves.
    //  Docking again impossible (3 min): the party stays with us to the end of the round.

    private enum Step { OurCheck, Disembark }
    private Step step;
    private double stepStart;
    private readonly List<InspectObjective> ourCheck = new();
    private readonly List<Character> party = new();
    private readonly List<Character> stranded = new();
    private Hull? ourHatch, theirHatch;

    private double StepTime => Timing.TotalTime - stepStart;

    /// <summary>The visit still needs our hatch watched.</summary>
    private bool Watching => !Done && phase is Phase.Align or Phase.Descend or Phase.Docked or Phase.Hover or Phase.Redock or Phase.Pickup;

    /// <summary>
    /// Three officers at the hatch, the nearest; the rest stay at the guns. All eight went there at 22:32 (Legat-3) while crawlers
    /// were at the hull — nobody was left at the turrets.
    /// </summary>
    private static List<Character> HatchWatch(Hull hatch) => Security.Bots().Where(b => !b.IsDead && !b.IsIncapacitated && !Hydrophone.IsOperator(b))
        .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, hatch.WorldPosition)).Take(3).ToList();

    /// <summary>Our security bots to the hatch, armed (once, when the shuttle comes over us).</summary>
    private void PostOurGuards()
    {
        if (ourHatch is not null || ours is null) return;
        ourHatch = Boarding.HullAt(ours, below: true);
        if (ourHatch is null) return;
        var posted = HatchWatch(ourHatch);
        foreach (var b in posted) Boarding.Post(b, ourHatch, armed: true, () => Watching);
        if (posted.Count > 0)
            OurCommander?.Report($"СБ — к верхнему люку, с оружием: {string.Join(", ", posted.Select(p => p.Name))}.", channel: Channel.Command,
                identifier: "ntcslogistics.hatchwatch".ToIdentifier(), minDurationBetweenSimilar: 60);
        Print($"{Side}: наша СБ у люка ({ourHatch.DisplayName.Value}) — {posted.Count} чел.", null);
    }

    private void Docked(Submarine us)
    {
        theirHatch ??= Boarding.HullAt(theirs!, below: false);
        ourHatch ??= Boarding.HullAt(ours!, below: true);
        if (ourHatch is null || theirHatch is null) { Undock("Досмотр невозможен. Следуйте своим курсом."); return; }
        switch (step)
        {
            case Step.OurCheck:
            {
                if (StepTime < 1) break;
                if (ourCheck.Count == 0 && StepTime < 3)
                {
                    // Up to two of our security bots go through the shuttle; nothing is taken there.
                    var rooms = Hull.HullList.Where(h => h.Submarine == Sub && !h.IsWetRoom).ToList();
                    var checkers = Security.Bots().Where(b => !b.IsDead && !b.IsIncapacitated).Take(2).ToList();
                    Rkkf.GrantAccess(checkers, Sub);
                    // Off their post while they go through the shuttle (back on it when the party comes down).
                    foreach (var c in checkers)
                        if (c.AIController is HumanAIController hai)
                            foreach (var p in hai.ObjectiveManager.Objectives.OfType<PostObjective>()) p.Abandon = true;
                    for (var i = 0; i < checkers.Count; i++)
                    {
                        if (checkers[i].AIController is not HumanAIController ai) continue;
                        var job = new InspectObjective(checkers[i], ai.ObjectiveManager, rooms.Where((_, k) => k % checkers.Count == i), Print,
                            () => phase == Phase.Docked, $"Осмотр челнока {Of}", seize: false, home: ourHatch);
                        ourCheck.Add(job);
                        ai.ObjectiveManager.AddObjective(job);
                    }
                    Tell(checkers.Count > 0 ? "Стыковка выполнена. Ваша служба безопасности может осмотреть челнок. Ждём." : "Стыковка выполнена. Осмотрите челнок, мы ждём.", "docked");
                    stepStart = Timing.TotalTime - 3;
                    break;
                }
                // Our bots done (or 2 minutes for players without bots: 40 s).
                var limit = ourCheck.Count > 0 ? 150 : 40;
                if (ourCheck.All(j => j.Finished) && (ourCheck.Count > 0 || StepTime > limit) || StepTime > limit)
                {
                    party.Clear();
                    party.AddRange(Crew.Where(c => !c.IsDead && !c.IsIncapacitated));
                    foreach (var c in party) Boarding.Post(c, ourHatch, armed: c.HasJob("securityofficer"), () => phase == Phase.Docked && step == Step.Disembark);
                    // Our security back at the hatch, guns in hand, for as long as they are aboard.
                    foreach (var b in HatchWatch(ourHatch)) Boarding.Post(b, ourHatch, armed: true, () => Watching);
                    Tell("Осмотр окончен. Группа досмотра спускается к вам.", "down");
                    Print($"{Side}: наш осмотр челнока окончен, спускаются {party.Count} чел.", Color.Orange);
                    step = Step.Disembark;
                    stepStart = Timing.TotalTime;
                }
                break;
            }
            case Step.Disembark:
                if (party.All(c => c.IsDead || c.Submarine == us) || StepTime > 75)
                {
                    foreach (var c in party.Where(c => c.Submarine != us)) Print($"{Side}: {c.Name} остался на челноке", null);
                    Off();
                    Tell("Группа на борту. Челнок отходит и держится над люком до окончания досмотра.", "hover");
                    Go(Phase.Hover);
                    StartSearch(us);
                }
                break;
        }
    }

    // ---------------------------------------------------------------- the arrest shuttle

    private void Demand()
    {
        var names = string.Join(", ", Quarry.Select(c => c.Name));
        Tell(names.Length > 0 ? $"Ордер на арест: {names}. Стыкуемся немедленно. Застопорить ход, люк открыть, не препятствовать." : "Ордер на арест отозван. Следуйте своим курсом.", "warrant");
    }

    private bool queued;

    /// <summary>Straight to our top hatch; if another shuttle sits on it, waits for it to go (10 minutes).</summary>
    private void StraightIn(Submarine us)
    {
        if (Quarry.Count == 0) { Leave("арестовывать некого"); return; }
        ours = KomarikVisit.OurTopPort(us);
        theirs = KomarikVisit.LowerPortOf(Sub);
        if (theirs is null) { Leave("нет своего узла"); return; }
        if (ours is null)
        {
            if (!queued) Tell("Верхний узел занят. Ждём, пока освободится.", "queue");
            queued = true;
            if (Elapsed > 600) Leave("узел так и не освободился");
            return;
        }
        ResetDetour();
        Go(Phase.Align);
    }

    private readonly List<Character> squad = new();
    private double nextLook;

    /// <summary>
    /// Docked: the guards walk our rooms and take the wanted man where they see him, straight up to the shuttle. They do not know where he
    /// is: behind the welded doors of the hideout they do not find him. Off after 4 minutes, or once everyone wanted is taken.
    /// </summary>
    private void Seize(Submarine us)
    {
        theirHatch ??= Boarding.HullAt(theirs!, below: false);
        ourHatch ??= Boarding.HullAt(ours!, below: true);
        if (ourHatch is null || theirHatch is null) { Undock("Проход закрыт. Мы ещё вернёмся."); return; }
        bool On() => !Done && phase == Phase.Docked;
        if (squad.Count == 0)
        {
            party.Clear();
            // Those who keep the shuttle afloat stay with it.
            party.AddRange(Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && !c.HasJob("mechanic") && !c.HasJob("engineer")));
            squad.AddRange(party);
            if (squad.Count == 0) { Undock("Арест невозможен. Отходим."); return; }
            Tell("Группа ареста поднимается на борт. Всем оставаться на местах.", "seize");
            var rooms = Inspection.Rooms(us).Where(r => r != Hideout.Room).ToList();
            for (var i = 0; i < squad.Count; i++)
                if (squad[i].AIController is HumanAIController ai)
                {
                    var walk = new InspectObjective(squad[i], ai.ObjectiveManager, Inspection.Share(rooms, i, squad.Count), Print, On, "", seize: false, home: theirHatch);
                    search.Add(walk);
                    ai.ObjectiveManager.AddObjective(walk);
                }
        }
        if (Timing.TotalTime >= nextLook)
        {
            nextLook = Timing.TotalTime + 1;
            // Never the last player alive in the game.
            var alive = Character.CharacterList.Count(c => !c.IsBot && !c.IsDead && c.IsHuman && c.IsOurCrew());
            foreach (var target in Quarry.Where(c => c.Submarine == us && !Hideout.Hides(c) && !Wanted.BeingArrested(c)))
            {
                if (raids.Select(r => r.Target).Where(t => t != target && !t.IsDead).Distinct().Count() >= alive - 1) break;
                var g = squad.Where(g => !g.IsDead && !g.IsIncapacitated && g.Submarine == us && !raids.Any(r => r.Arrester == g && r.Live)
                        && (g.CurrentHull == target.CurrentHull || Vector2.Distance(g.WorldPosition, target.WorldPosition) < 700 && g.CanSeeTarget(target)))
                    .OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, target.WorldPosition)).FirstOrDefault();
                if (g is null || Wanted.Arrest(g, target, theirHatch, paralyse: true, () => !Done && phase is Phase.Docked or Phase.Pickup, onDone: null) is not { } raid) continue;
                raids.Add(raid);
                Esteem.Deed(target, -5, "wantedtrouble", $"навлёк на нас патруль {Of}", everyone: true, cap: 10);
                Print($"{Side}: {g.Name} нашёл разыскиваемого {target.Name}", Color.OrangeRed);
            }
        }
        var busy = raids.Any(r => r.Live);
        var taken = Quarry.All(q => q.Submarine == Sub);
        if (squad.All(g => g.IsDead || g.IsIncapacitated) || taken && !busy || !busy && Elapsed > 15 && search.All(s => s.Finished) || !busy && Elapsed > 240 || Elapsed > 420)
        {
            foreach (var c in party.Where(c => !c.IsDead && !c.IsIncapacitated && !raids.Any(r => r.Arrester == c && r.Live)))
                Boarding.Post(c, theirHatch, armed: false, () => phase == Phase.Pickup);
            Go(Phase.Pickup);
        }
    }

    private bool searchStarted, gathering;

    /// <summary>Their guards search our rooms (and arrest the wanted); everyone else of them waits at the hatch.</summary>
    private void StartSearch(Submarine us)
    {
        if (searchStarted) return;
        searchStarted = true;
        Inspection.Seized.Clear();
        var down = party.Where(c => !c.IsDead && !c.IsIncapacitated && c.Submarine == us).ToList();
        var guards = down.Where(c => c.HasJob("securityofficer")).ToList();
        if (guards.Count == 0) guards = down.Where(c => c != Commander).Take(2).ToList();
        // The wanted (−30 and worse) first: one guard for each; −50 and worse paralysed, else put to sleep. Carried to the hatch.
        // Never the last player alive in the game.
        var alive = Character.CharacterList.Count(c => !c.IsBot && !c.IsDead && c.IsHuman);
        var wanted = Wanted.WantedAboard(Faction, Wanted.Inspected).Where(c => c.Submarine == us && !Wanted.BeingArrested(c))
            .Take(Math.Max(0, alive - 1)).ToList();
        foreach (var target in wanted)
        {
            if (guards.FirstOrDefault() is not { } g) break;
            var hunted = Wanted.Standing(target.Name, Faction) <= Wanted.Hunted;
            if (Wanted.Arrest(g, target, ourHatch!, paralyse: hunted, () => !Done && phase is Phase.Hover or Phase.Redock or Phase.Pickup, onDone: null) is not { } raid) continue;
            guards.Remove(g);
            raids.Add(raid);
            Esteem.Deed(target, -5, "wantedtrouble", $"навлёк на нас патруль {Of}", everyone: true, cap: 10);
            Print($"{Side}: {g.Name} идёт за разыскиваемым {target.Name}{(hunted ? " (парализатор)" : "")}", Color.OrangeRed);
        }
        if (raids.Count > 0)
            Ustav.Banner($"Патруль {Of}: ордер на арест — {string.Join(", ", raids.Select(r => r.Target.Name))}. Не препятствовать!");
        var rooms = Inspection.Rooms(us);
        for (var i = 0; i < guards.Count; i++)
        {
            if (guards[i].AIController is not HumanAIController ai) continue;
            var job = new InspectObjective(guards[i], ai.ObjectiveManager, Inspection.Share(rooms, i, guards.Count), Print,
                () => phase == Phase.Hover && !gathering, $"Досмотр патруля {Of}", home: ourHatch);
            search.Add(job);
            ai.ObjectiveManager.AddObjective(job);
        }
        Ustav.Banner($"Досмотр патруля {Of}: {guards.Count} чел. осматривают отсеки. Ищут только краденое.");
        Print($"{Side}: досмотр — {string.Join(", ", guards.Select(g => g.Name))}, отсеков {rooms.Count}", Color.Orange);
    }

    /// <summary>Hanging over our hatch while its people search; then gathering them at the hatch.</summary>
    private void Hover(Submarine us)
    {
        HoldAt(DockedPosition() + new Vector2(0, 160));
        Glide(us, DockedPosition() + new Vector2(0, 160), 1);
        var done = search.All(j => j.Finished) && raids.All(r => !r.Live);
        if (!gathering && (done || Elapsed > 300 && raids.Count == 0 || Elapsed > 420))
        {
            gathering = true;
            foreach (var c in party.Where(c => !c.IsDead && c.Submarine == us))
                Boarding.Post(c, ourHatch!, armed: false, () => phase is Phase.Hover or Phase.Redock);
            Tell(Inspection.Seized.Count == 0 ? "Досмотр окончен, нарушений нет. Группе — к люку." : "Досмотр окончен, запрещённое изъято. Группе — к люку.", "gather");
            stepStart = Timing.TotalTime;
        }
        if (!gathering) return;
        var waiting = party.Where(c => !c.IsDead && !c.IsIncapacitated && c.Submarine == us).ToList();
        // Everyone at the hatch (the arrested lie there too), or 2 minutes: down again.
        if (waiting.All(c => Boarding.AtHatch(c, ours!, ourHatch)) || StepTime > 120)
        {
            Tell("Группа у люка. Захожу на стыковку.", "redock");
            Go(Phase.Redock);
        }
    }

    private void Redock(Submarine us)
    {
        var target = DockedPosition();
        HoldAt(target);
        Glide(us, target, 0.8f);
        var gap = theirs!.Item.WorldPosition - ours!.Item.WorldPosition;
        if (Math.Abs(gap.X) < 60 && Math.Abs(gap.Y) < 150 + ours.DockedDistance)
        {
            theirs.Dock(ours);
            Boarding.Bridge(ours, Print);
            // Up they go; whoever they arrested is carried up too.
            foreach (var c in party.Where(c => !c.IsDead && !c.IsIncapacitated && c.Submarine == us && !raids.Any(r => r.Arrester == c && r.Target.Submarine == us)))
                Boarding.Post(c, theirHatch!, armed: false, () => phase == Phase.Pickup);
            foreach (var r in raids.Where(r => !r.Target.IsDead && !r.Target.Removed && r.Target.Submarine == us && !r.Arrester.IsDead).ToList())
                if (Wanted.Arrest(r.Arrester, r.Target, theirHatch!, paralyse: false, () => phase == Phase.Pickup, onDone: null, sedated: true) is { } carry)
                    raids.Add(carry);
            Tell("Стыковка. Группа поднимается на борт.", "pickup");
            Go(Phase.Pickup);
        }
        else if (Elapsed > 180)
        {
            // Cannot dock again: the party stays aboard to the end of the round.
            stranded.AddRange(party.Where(c => !c.IsDead && c.Submarine == us));
            Tell($"Повторная стыковка невозможна. Группа досмотра ({stranded.Count} чел.) остаётся у вас на борту до конца рейса.", "stranded");
            Print($"{Side}: не смогли пристыковаться снова — {stranded.Count} чел. остаются у нас до конца раунда", Color.Orange);
            Leave("повторная стыковка не удалась");
        }
    }

    private void Pickup(Submarine us)
    {
        var aboard = party.Where(c => !c.IsDead && !c.IsIncapacitated).All(c => c.Submarine == Sub);
        var carried = raids.Where(r => r.Target.Submarine == us && !r.Target.IsDead && !r.Target.Removed).All(r => !r.Live);
        if (aboard && carried || Elapsed > 120)
        {
            stranded.AddRange(party.Where(c => !c.IsDead && c.Submarine == us));
            if (stranded.Count > 0) Print($"{Side}: не поднялись на челнок — {string.Join(", ", stranded.Select(c => c.Name))}; остаются у нас до конца раунда", Color.Orange);
            if (Hunter)
            {
                var taken = raids.Select(r => r.Target).Distinct().Where(t => !t.Removed && !t.IsDead && t.Submarine == Sub).Select(t => t.Name).ToList();
                Undock(taken.Count > 0 ? $"Арестованы: {string.Join(", ", taken)}. Отходим." : "Разыскиваемого не нашли. Мы ещё вернёмся.");
            }
            else Undock(Inspection.Seized.Count == 0 ? "Все на борту. Досмотр окончен, нарушений нет. Счастливого пути." : "Все на борту. Досмотр окончен, запрещённое изъято. Следуйте своим курсом.");
        }
    }

    private void Undock(string line)
    {
        // Whoever they arrested and carried aboard goes with them.
        foreach (var t in raids.Select(r => r.Target).Distinct().Where(t => !t.Removed && !t.IsDead && t.Submarine == Sub).ToList())
            Prison.Take(t, Faction, Print);
        Off();
        Tell(line, "undock");
        Leave(Hunter ? "арест окончен" : "досмотр окончен");
    }

    /// <summary>Undock — our hatch shut first if the mod had opened it for the crossing.</summary>
    private void Off()
    {
        if (ours is not null) Boarding.Seal(ours);
        if (theirs is { Docked: true }) theirs.Undock();
    }

    /// <summary>Off along the main passage to the far end of the level, where it disappears.</summary>
    private void Leave(string why)
    {
        if (theirs is { Docked: true }) Off();
        if (Rkkf.MainPath().Count == 0) { Hide(); return; }
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Print($"{Side}: патруль «{Name}» уходит — {why}", Color.LightBlue);
        Go(Phase.Leave);
    }

    /// <summary>Where the shuttle has to be for its bottom hatch to sit right on our top one.</summary>
    private Vector2 DockedPosition()
    {
        var offset = theirs!.Item.WorldPosition - Sub.WorldPosition;
        return ours!.Item.WorldPosition + new Vector2(0, ours.DockedDistance) - offset;
    }
}
