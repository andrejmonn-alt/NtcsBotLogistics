using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The RKKF's «Profsoyuz-19-N-1», a trade-union ship. Each time it sails it is, with equal chance, one of four:
///   the union shop — docks, sells us two kits of supplies and buys the ore lying in our sub, at the union price;
///   the repair base — docks, its mechanics and engineers weld our holes and fix what is broken, for a union fee;
///   the agitation ship — two agitators come aboard with political talks; our sailors may come over to the RKKF side, the crew
///   pulls together, and one sailor unhappy aboard may leave with them as a volunteer;
///   in transit — passes along the main passage with a greeting.
/// It lands on our top hatch with its bottom one, the way the Komarik does. Union price: −30% on excellent terms, −15% on normal
/// ones, none otherwise; on bad terms it only passes by; at war it attacks.
/// </summary>
internal sealed class ProfsoyuzVisit : RkkfVisit
{
    private enum Mode { Shop, Repair, Agitation, Transit }
    private enum Phase { Approach, Hail, Align, Descend, Docked, Leave, Transit, Attack }

    private static readonly Random random = new();
    private Mode mode;
    private Phase phase;
    private double phaseStart;
    private DockingPort? theirs, ours;
    private bool started, hailedTransit;
    private float discount;

    internal ProfsoyuzVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => $"{ModeName}, {phase}";
    internal override bool HoldsUs => phase is Phase.Hail or Phase.Align or Phase.Descend or Phase.Docked;
    protected override bool CanHunt => phase is Phase.Approach or Phase.Leave or Phase.Transit;

    private string ModeName => mode switch
    {
        Mode.Shop => "профсоюзная лавка",
        Mode.Repair => "ремонтная база",
        Mode.Agitation => "агитсудно",
        _ => "транзит",
    };

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    /// <summary>A line from its captain on channel 1, also as a notice on every screen.</summary>
    private void Tell(string text, string key)
    {
        if (Commander is not { } cmd) return;
        if (Ustav.Radio(cmd, $"[К1] «{Name}», {Rank(cmd)} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.profsoyuz.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"«{Name}»: {text}");
    }

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us || Rkkf.MainPath().Count < 2) return false;
        Sub.SetPosition(Rkkf.StartPoint());
        CrewOrdersOff();
        if (StartWar()) { Go(Phase.Attack); return true; }
        mode = (Mode)random.Next(4);
        var stance = Rkkf.Current;
        discount = stance switch { Rkkf.Stance.Excellent => 0.30f, Rkkf.Stance.Normal => 0.15f, _ => 0 };
        // On bad terms the union keeps its distance.
        if (stance == Rkkf.Stance.Bad) mode = Mode.Transit;
        if (mode == Mode.Transit)
        {
            Travel(Rkkf.ExitRoad(Sub.WorldPosition));
            Go(Phase.Transit);
        }
        else
        {
            Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition));
            Go(Phase.Approach);
        }
        Print($"РККФ: «{Name}» — {ModeName}{(discount > 0 ? $", профсоюзная скидка {discount:P0}" : "")}", Color.LightBlue);
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        if (theirs is { Docked: true }) theirs.Undock();
        Say("attacked");
        TurnHostile();
        Go(Phase.Attack);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase != Phase.Attack)
        {
            CrewOrdersOff();
            ArmTurrets();
            if (Emergency(us) || Hunt()) return;
        }
        switch (phase)
        {
            case Phase.Transit:
                if (!hailedTransit && Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 8000)
                {
                    hailedTransit = true;
                    Tell(Rkkf.Current == Rkkf.Stance.Bad
                        ? $"«{Ustav.CallSign(us)}», идём своим курсом. Дистанцию держите."
                        : $"«{Ustav.CallSign(us)}», «{Name}» идёт транзитом. Привет экипажу от профсоюза, товарищи! Держитесь там.", "transit");
                }
                if (Travel() || Elapsed > 900) Depart();
                break;

            case Phase.Approach:
                if (Elapsed > 0 && (int)Elapsed % 20 == 0) Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 2000)));
                if (Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 6000 || Travel())
                {
                    HoldAt(Sub.WorldPosition);
                    Hail(us);
                    Go(Phase.Hail);
                }
                else if (Elapsed > 600) Leave("не дошли до подлодки");
                break;

            case Phase.Hail:
                HoldAt(Sub.WorldPosition);
                if (Elapsed > 10)
                {
                    ours = KomarikVisit.OurTopPort(us);
                    theirs = KomarikVisit.LowerPortOf(Sub);
                    if (ours is null || theirs is null) { Tell("Подходящего узла нет — пройдём мимо. Удачи, товарищи.", "nodock"); Leave("нет подходящих узлов"); break; }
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
                else if (Elapsed > 420) Leave("не смогли встать над узлом");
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
                    Boarding.Bridge(ours, Print);
                    Print($"РККФ: «{Name}» пристыковался — {ModeName}", Color.LightBlue);
                    Go(Phase.Docked);
                }
                else if (Elapsed > 180) Leave("стыковка не удалась");
                break;
            }

            case Phase.Docked:
                switch (mode)
                {
                    case Mode.Shop: RunShop(us); break;
                    case Mode.Repair: Repair(us); break;
                    case Mode.Agitation: Agitate(us); break;
                }
                break;

            case Phase.Leave:
                if (Travel() || Elapsed > 600) Depart();
                break;

            case Phase.Attack:
                War(us);
                break;
        }
    }

    private void Hail(Submarine us)
    {
        var price = discount > 0 ? $" Для вас — профсоюзная цена, минус {discount:P0}." : "";
        Tell(mode switch
        {
            Mode.Shop => $"«{Ustav.CallSign(us)}», говорит «{Name}». Профсоюзная лавка: снабжение и скупка руды.{price} Прошу стыковку к верхнему узлу.",
            Mode.Repair => $"«{Ustav.CallSign(us)}», говорит «{Name}». Ремонтная бригада профсоюза: заварим пробоины, починим приборы.{price} Прошу стыковку.",
            _ => $"«{Ustav.CallSign(us)}», говорит «{Name}». Агитационное судно профсоюза. Разрешите подняться к вам с политинформацией, товарищи.",
        }, "hail");
        OurCommander?.Report($"«{Name}», стыковку к верхнему узлу разрешаю. Ждём.", delay: 5,
            identifier: "ntcslogistics.profsoyuzok".ToIdentifier(), minDurationBetweenSimilar: 30);
    }

    // ---------------------------------------------------------------- the union shop

    private static readonly (string Name, (string Id, int Count)[] Items)[] Kits =
    [
        ("медицинский набор", [("antibleeding1", 6), ("antidama1", 4), ("suture", 6), ("tourniquet", 4), ("antibloodloss2", 3)]),
        ("ремонтный набор", [("weldingfueltank", 3), ("fixfoamgrenade", 2), ("fpgacircuit", 1), ("wire", 4)]),
        ("кислородный набор", [("oxygentank", 6), ("oxygeniteshard", 2)]),
        ("топливный набор", [("fuelrod", 1)]),
    ];

    private void RunShop(Submarine us)
    {
        if (started) { if (Elapsed > 60) Undock("Торговля окончена. Спасибо, товарищи, до встречи!"); return; }
        started = true;
        if (GameMain.GameSession?.Campaign is not { } campaign) return;
        var lines = new List<string>();
        // Two kits we can afford, delivered in a crate under the hatch.
        foreach (var (name, items) in Kits.OrderBy(_ => random.Next()).Take(2))
        {
            var list = items.Where(i => ItemPrefab.Prefabs.ContainsKey(i.Id.ToIdentifier())).ToList();
            var cost = (int)Math.Round(list.Sum(i => (ItemPrefab.Prefabs[i.Id.ToIdentifier()].DefaultPrice?.Price ?? 0) * i.Count) * (1 - discount));
            if (list.Count == 0 || cost <= 0 || !campaign.Bank.TryDeduct(cost)) continue;
            Crate(list);
            lines.Add($"{name} за {cost} мк");
        }
        // Ore lying in our sub (not in anyone's hands): bought at 70% of the price, plus the union discount.
        var ore = Item.ItemList.Where(i => !i.Removed && SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value) && Shop.Aboard(i, us)
            && i.GetRootInventoryOwner() is not Character).Take(15).ToList();
        var paid = (int)Math.Round(ore.Sum(i => (i.Prefab.DefaultPrice?.Price ?? 0) * (0.7f + discount)));
        if (ore.Count > 0 && paid > 0)
        {
            foreach (var i in ore) Entity.Spawner?.AddItemToRemoveQueue(i);
            campaign.Bank.Give(paid);
            lines.Add($"скупили руду ({ore.Count} шт.) за {paid} мк");
        }
        var summary = lines.Count == 0 ? "сделок не было (не хватило денег или нечего продать)" : string.Join("; ", lines);
        Tell(lines.Count == 0 ? "Торговли не вышло — в другой раз." : $"Готово: {summary}. Ящик под люком.", "shop");
        Print($"РККФ: лавка «{Name}» — {summary}", Color.LightGreen);
    }

    private void Crate(List<(string Id, int Count)> contents)
    {
        if (ours is null || !ItemPrefab.Prefabs.TryGet("metalcrate".ToIdentifier(), out var cratePrefab)) return;
        Entity.Spawner?.AddItemToSpawnQueue(cratePrefab, ours.Item.WorldPosition - new Vector2(0, 150), onSpawned: crate =>
        {
            foreach (var (id, count) in contents)
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p))
                    for (var n = 0; n < count; n++) Entity.Spawner?.AddItemToSpawnQueue(p, crate.OwnInventory, onSpawned: Census.MarkOwned);
        });
    }

    // ---------------------------------------------------------------- the repair base

    private int startTotal;

    private static (List<Gap> Leaks, List<Item> Broken, int Total) Damage(Submarine us)
    {
        var leaks = Gap.GapList.Where(g => !g.IsRoomToRoom && g.Open > 0 && g.Submarine == us && g.ConnectedDoor is null).ToList();
        var broken = Item.ItemList.Where(i => i.Submarine == us && i.Repairables.Any() && i.Condition <= 0).ToList();
        return (leaks, broken, leaks.Count + broken.Count);
    }

    private void Repair(Submarine us)
    {
        var crew = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && (c.HasJob("mechanic") || c.HasJob("engineer"))).ToList();
        var (leaks, broken, total) = Damage(us);
        if (!started)
        {
            started = true;
            startTotal = total;
            if (crew.Count == 0 || total == 0) { Undock(total == 0 ? "У вас всё в порядке, чинить нечего. Хорошая работа, товарищи!" : "Бригады нет на борту — простите."); return; }
            foreach (var (id, who) in new[] { ("weldingtool", "mechanic"), ("weldingfueltank", "mechanic"), ("screwdriver", "engineer"), ("wrench", "mechanic") })
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var tool))
                    foreach (var c in crew.Where(c => c.HasJob(who) && c.Inventory?.FindItemByIdentifier(tool.Identifier, recursive: true) is null))
                        Entity.Spawner?.AddItemToSpawnQueue(tool, c.Inventory);
            Rkkf.GrantAccess(crew);
            Tell($"Бригада идёт к вам: пробоин {leaks.Count}, поломок {broken.Count}.", "repair");
            Print($"РККФ: «{Name}» ремонтирует — пробоин {leaks.Count}, поломок {broken.Count}", Color.LightGreen);
        }
        foreach (var c in crew)
        {
            if (c.AIController is not HumanAIController ai) continue;
            if (ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveFixLeak or AIObjectiveRepairItem)) continue;
            if (c.HasJob("mechanic") && leaks.FirstOrDefault(g => !Assigned(g)) is { } leak)
            {
                ai.ObjectiveManager.AddObjective(new AIObjectiveFixLeak(leak, c, ai.ObjectiveManager, isPriority: true));
                continue;
            }
            var item = broken.Where(i => !Assigned(i)).OrderByDescending(i => i.Repairables.Average(r => r.DegreeOfSuccess(c))).FirstOrDefault();
            if (item is not null) ai.ObjectiveManager.AddObjective(new AIObjectiveRepairItem(c, item, ai.ObjectiveManager, isPriority: true));
        }
        if (total > 0 && Elapsed < 300) return;
        if (!BackAboard(crew, 360)) return;
        // The fee: 20 mk a hole, 15 a device, minus the union discount; the union does not leave anyone unrepaired for want of money.
        var fixedCount = Math.Max(0, startTotal - total);
        var fee = (int)Math.Round(fixedCount * 17.5f * (1 - discount));
        var paid = fee > 0 && GameMain.GameSession?.Campaign?.Bank.TryDeduct(fee) == true;
        Undock(fixedCount == 0 ? "Не успели — простите, товарищи." : paid ? $"Ремонт окончен: исправлено {fixedCount}. С вас {fee} мк по профсоюзной цене." : $"Ремонт окончен: исправлено {fixedCount}. Денег у вас нет — считайте, что за счёт профсоюза.");
        Print($"РККФ: ремонт «{Name}» — исправлено {fixedCount} из {startTotal}, {(paid ? $"оплачено {fee} мк" : "бесплатно")}", Color.LightGreen);

        bool Assigned(object target) => Crew.Any(c => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o =>
            (o is AIObjectiveFixLeak f && f.Leak == target) || (o is AIObjectiveRepairItem r && r.Item == target)));
    }

    // ---------------------------------------------------------------- the agitation ship

    private readonly List<Character> agitators = new();
    private readonly HashSet<ushort> talkedTo = new();
    private double lastSpeech;
    private bool volunteerAsked;

    private static readonly string[] Won =
    [
        "А ведь верно говоришь, товарищ. Я с вами.", "Знаешь... Я давно так думал, только сказать боялся. Записывай меня.",
        "Убедил. С этого дня я за РККФ.",
    ];
    private static readonly string[] Kept =
    [
        "Красиво говоришь. Но я останусь при своём.", "Спасибо, не надо. У меня своя голова на плечах.", "Агитируй кого другого, товарищ.",
    ];

    private void Agitate(Submarine us)
    {
        if (!started)
        {
            started = true;
            agitators.AddRange(Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && !c.HasJob("mechanic") && !c.HasJob("engineer")).Take(2));
            if (agitators.Count == 0) { Undock("Агитаторов нет — в другой раз."); return; }
            Rkkf.GrantAccess(agitators);
            var rooms = Inspection.Rooms(us);
            var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
            for (var i = 0; i < agitators.Count; i++)
                if (agitators[i].AIController is HumanAIController ai)
                    ai.ObjectiveManager.AddObjective(new InspectObjective(agitators[i], ai.ObjectiveManager, rooms.Where((_, k) => k % agitators.Count == i), Print,
                        () => phase == Phase.Docked, "Политинформация", seize: false, home: home));
            Tell($"Агитаторы поднимаются к вам: {string.Join(", ", agitators.Select(a => a.Name))}. Послушайте их, товарищи.", "agit");
            Print($"РККФ: «{Name}» — агитаторы на борту: {string.Join(", ", agitators.Select(a => a.Name))}", Color.LightBlue);
        }
        // A speech now and then, and a word with each of our sailors met on the way.
        var alive = agitators.Where(a => !a.IsDead && !a.IsIncapacitated && a.Submarine == us).ToList();
        if (alive.Count > 0 && Timing.TotalTime - lastSpeech > 18)
        {
            lastSpeech = Timing.TotalTime;
            var a = alive[random.Next(alive.Count)];
            a.Speak(TalkDebate.Thesis(random, "rkkf"), identifier: $"ntcslogistics.agitspeech.{a.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
        }
        foreach (var a in alive)
            foreach (var bot in Character.CharacterList.Where(b => b.IsBot && !b.IsDead && b.IsOurCrew() && !talkedTo.Contains(b.ID)
                         && Vector2.Distance(b.WorldPosition, a.WorldPosition) < 400).ToList())
            {
                talkedTo.Add(bot.ID);
                var side = Morale.Of(bot).Side;
                if (side == "rkkf") { bot.Speak("Я и так ваш, товарищ!", delay: 2, identifier: $"ntcslogistics.agitreply.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 30); continue; }
                // Those already hardened in another side are harder to win.
                var chance = side == "none" ? 0.6 : side is "coalition" or "huskcult" ? 0.25 : 0.4;
                if (random.NextDouble() < chance)
                {
                    Morale.Of(bot).Side = "rkkf";
                    bot.Speak(Talk.Pick(random, Won), delay: 2, identifier: $"ntcslogistics.agitreply.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                    Print($"РККФ: {bot.Name} перешёл на сторону РККФ (был: {Talk.SideName(side)})", Color.LightGreen);
                }
                else bot.Speak(Talk.Pick(random, Kept), delay: 2, identifier: $"ntcslogistics.agitreply.{bot.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
        if (Elapsed < 150) return;
        // One sailor of ours on the RKKF's side who is unhappy aboard may sign on with them.
        if (!volunteerAsked)
        {
            volunteerAsked = true;
            var volunteer = Character.CharacterList.Where(b => b.IsBot && !b.IsDead && !b.IsIncapacitated && b.IsOurCrew() && Morale.Of(b).Side == "rkkf"
                    && !b.HasJob("captain")
                    && Character.CharacterList.Where(o => o != b && !o.IsDead && o.IsHuman && o.IsOurCrew()).Select(o => Esteem.Of(b.Name, o.Name)).DefaultIfEmpty(0).Average() < -10)
                .FirstOrDefault();
            if (volunteer is not null && random.NextDouble() < 0.5)
            {
                volunteer.Speak("Ухожу к ним, ребята. Здесь мне не жизнь. Не поминайте лихом.", identifier: "ntcslogistics.volunteer".ToIdentifier(), minDurationBetweenSimilar: 60);
                volunteer.SetOriginalTeamAndChangeTeam(CharacterTeamType.FriendlyNPC);
                Crew.Add(volunteer);
                agitators.Add(volunteer);
                Ustav.Banner($"{volunteer.Name} уходит добровольцем на «{Name}».");
                Print($"РККФ: {volunteer.Name} ушёл добровольцем на «{Name}» — недоволен экипажем", Color.Orange);
            }
        }
        if (!BackAboard(agitators.Where(a => !a.IsDead && !a.IsIncapacitated).ToList(), 240)) return;
        Esteem.Solidarity(3, "после политинформации");
        Undock("Спасибо, что выслушали, товарищи. Пролетарии Европы, соединяйтесь!");
    }

    // ---------------------------------------------------------------- shared

    /// <summary>Its people back aboard (true), or still walking home (false); after <paramref name="limit"/> s of the stay, true anyway.</summary>
    private bool BackAboard(List<Character> people, double limit)
    {
        var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
        var outside = people.Where(c => c.Submarine != Sub).ToList();
        if (outside.Count == 0 || home is null || Elapsed > limit) return true;
        foreach (var c in outside)
            if (c.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home))
            {
                ai.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveFixLeak or AIObjectiveRepairItem or InspectObjective);
                ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, c, ai.ObjectiveManager) { CloseEnough = 100 });
            }
        return false;
    }

    private void Undock(string line)
    {
        if (ours is not null) Boarding.Seal(ours);
        if (theirs is { Docked: true }) theirs.Undock();
        Tell(line, "undock");
        Leave("визит окончен");
    }

    private void Leave(string why)
    {
        if (theirs is { Docked: true }) theirs.Undock();
        if (Rkkf.MainPath().Count == 0) { Hide(); return; }
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Print($"РККФ: «{Name}» уходит — {why}", Color.LightBlue);
        Go(Phase.Leave);
    }

    private Vector2 DockedPosition()
    {
        var offset = theirs!.Item.WorldPosition - Sub.WorldPosition;
        return ours!.Item.WorldPosition + new Vector2(0, ours.DockedDistance) - offset;
    }
}
