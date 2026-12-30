using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The automatic part: every few seconds, gives an idle crew medic bot the first fabrication job it can start
/// (ingredients on board, a powered fabricator of the right kind). Runs only where the game runs the bots' AI:
/// single player, or the server in multiplayer.
/// </summary>
internal sealed class Logistics
{
    private const float Interval = 8;
    private const string MedicJob = "medicaldoctor";

    // Tester's fixes: the stock policy is built once a round; the twelve heavy periodic systems take turns, two per frame, each
    // getting the time that passed since its own last turn (instead of all of them every frame).
    private StockPolicy? cachedPolicy;
    /// <summary>For how many people the policy was made: somebody came or died — made anew.</summary>
    private int policyCrew;
    private int rrCursor;
    private const int PeriodicSlots = 12;
    private readonly float[] slotDt = new float[PeriodicSlots];

    private readonly Action<string, Color?> print;
    private float timer = Interval;
    private float dutyTimer;
    private double clock;

    /// <summary>What the medic buys from crewmates now: medicines below their cap and what the plans miss. Refreshed every check.</summary>
    private HashSet<string> wantedFromCrew = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Share of the item's price the medic pays a crewmate for it, from the medical fund.</summary>
    internal const double CrewSaleShare = 0.25;
    private readonly Dictionary<string, double> examinedAt = new();

    /// <summary>The running instance (for the other roles: security hands confiscated ID cards to the medic through it).</summary>
    internal static Logistics? Instance { get; private set; }

    internal Logistics(Action<string, Color?> print)
    {
        Instance = this;
        this.print = print;
        Visit = new OutpostVisit(print, DrawBlood);
        Ledger.Handover = OnHandover;
        Ledger.RequestHeard = id =>
        {
            FabricateObjective.FailedOutputs.Forgive(id);
            print($"медик просит: {Census.DisplayName(id)} — сделаю, если есть из чего; нет — куплю первым на ближайшей стоянке", Color.LightBlue);
        };
    }

    internal OutpostVisit Visit { get; }

    internal void Tell(string line, Color color) => print(line, color);

    internal bool Enabled { get; set; } = true;

    /// <summary>Trading and blood donation happen once per stop at an outpost (= once per round).</summary>
    internal void OnRoundStarted()
    {
        Beds.Reset();
        if (RunsAi) Barter.NewRound();
        if (RunsAi && Ledger.CheckCampaign())
            print(GameMain.GameSession?.Campaign is null ? "режим миссий — экипаж новый, память чистая" : "новая кампания — память экипажа о прошлой кампании стёрта", Color.LightGreen);
        MissionKit.Reset();
        if (RunsAi) MissionKit.Stock(print);
        if (RunsAi) ShipLog.OnRoundStarted(print);
        Shore.Reset();
        if (GameMain.GameSession?.Campaign is null) Tales.Reset();   // a mission crew is new every round; a campaign crew keeps its tales
        MedicChore.GivenUp.Clear();
        Justice.GivenToMedicine.Clear();
        WarmersObjective.Failed.Clear();
        UniformObjective.Done.Clear();
        AutoPulse.Reset();
        Donors.Reset();
        MedicChoice.Reset();
        PlayerSurgery.Reset();
        MiningObjective.Unreachable.Clear();
        SalvageObjective.FailedInputs.Clear();
        FabricateObjective.FailedOutputs.Clear();
        MedicChore.Bagged.RemoveWhere(c => c.Removed);
        timer = 8.3f;
        cachedPolicy = null;
        SubCache.Invalidate();
        Array.Clear(slotDt, 0, slotDt.Length);
        rrCursor = 0;
        Visit.OnRoundStarted();
        Navigator.Reset();
        Security.Reset();
        Captain.Reset();
        Psychosis.Reset();
        Readiness.Reset();
        ReactorGuard.Reset();
        Ladders.Reset();
        Foes.Reset();
        Prisoners.Reset();
        Mechanic.NewRound();
        Engineer.NewRound();
        Grid.Reset();
        Hydrophone.Reset();
        SteamPipes.Reset();
        EngineerGear.Reset();
        BotWipe.Reset();
        BotArrival.Reset();
        Blasts.Reset();
        Bearers.Reset();
        AbyssWatch.Reset();
        DepthCharges.Reset();
        Rkkf.OnRoundStarted();
        Treasury.Reset();
        Staffing.Reset();
        Storm.Reset();
        Sweep.Reset();
        Sobering.Reset();
        Brig.Reset();
        Guard.Reset();
        RailNuke.Reset();
        Cargo.Reset();
        Quarters.Reset();
        Sleep.Reset();
        Outfit.Reset();
        Leisure.Reset();
        Executions.Reset();
        Morale.Reset();
        Esteem.Reset();
        Wanted.OnRoundStarted();
        Inspection.Reset();
        GameRecipes.Invalidate();
        GameSalvage.Invalidate();
    }

    /// <summary>False on a multiplayer client: there the server moves the bots.</summary>
    internal static bool RunsAi => GameMain.NetworkMember is not { IsClient: true };

    internal void Update(float deltaTime)
    {
        UpdateCore(deltaTime);
        if (RunsAi) Perf.EndFrame(print);
    }

    private void UpdateCore(float deltaTime)
    {
#if CLIENT
        Ustav.Alarm.Update();
#endif
        Beds.Update(deltaTime);
        Beds.SurgeryDoors(deltaTime);
        if (!RunsAi) return;
        clock += deltaTime;
        { var t = Perf.Start(); Ustav.Pump(); Perf.Stop("устав", t); }
        { var t = Perf.Start(); Barter.Update(print); Perf.Stop("мена", t); }
        { var t = Perf.Start(); Ledger.Update(deltaTime); Perf.Stop("учёт", t); }
        AutoPulse.Update(deltaTime, print);
        Donors.Update(deltaTime, print);
        MedicChoice.Update(deltaTime, print);
        { var t = Perf.Start(); ShipLog.Update(deltaTime, print); Perf.Stop("журнал", t); }
        if (!Enabled) return;
        BotWipe.Update(deltaTime, print);
        BotArrival.Update(deltaTime, print);
        { var t = Perf.Start(); ReactorGuard.Update(deltaTime, print); Blasts.Update(deltaTime, print); Cargo.Update(deltaTime, print); Quarters.Update(deltaTime, print); Bearers.Update(deltaTime, print); AbyssWatch.Update(deltaTime, print); DepthCharges.Update(deltaTime, print); Ladders.Update(deltaTime, print); Exits.Update(deltaTime, print); SteamPipes.Update(deltaTime, print); Perf.Stop("реактор, трапы, пар", t); }
        {
            var t = Perf.Start();
            for (int i = 0; i < PeriodicSlots; i++) slotDt[i] += deltaTime;
            for (int j = 0; j < 2; j++)
            {
                var slot = rrCursor;
                rrCursor = (rrCursor + 1) % PeriodicSlots;
                var dt = slotDt[slot];
                slotDt[slot] = 0f;
                switch (slot)
                {
                    case 0: Mechanic.Update(dt, print); break;
                    case 1: Engineer.Update(dt, print); break;
                    case 2: Security.Update(dt, print); break;
                    case 3: Guard.Update(dt, print); break;
                    case 4: Esteem.Update(dt, print); break;
                    case 5: Morale.Update(dt, print); break;
                    case 6: Brig.Update(dt, print); Prisoners.Update(dt, print); Sleep.Update(dt); break;
                    case 7: Suits.Update(dt, print); Outfit.Update(dt); break;
                    case 8: Sickbay.Update(dt); Sobering.Update(dt, print); break;
                    case 9: Readiness.Update(dt, print); Psychosis.Update(dt, print); break;
                    case 10: Payroll.Update(dt, print); Treasury.Update(dt, print); Staffing.Update(dt, print); break;
                    case 11: Music.Update(dt); Leisure.Update(dt, print); Shore.Update(dt, print); Tales.Update(dt, print); break;
                }
            }
            Perf.Stop("периодика", t);
        }
        { var t = Perf.Start(); Navigator.Update(deltaTime, print); Hydrophone.Update(deltaTime, print); Perf.Stop("штурман, гидроакустик", t); }
        { var t = Perf.Start(); Captain.Update(deltaTime, print); Cabin.Update(deltaTime, print); Perf.Stop("капитан", t); }
        { var t = Perf.Start(); Wanted.Update(deltaTime, print); Perf.Stop("розыск", t); }
        { var t = Perf.Start(); Rkkf.Update(deltaTime, print); Perf.Stop("РККФ", t); }
        { var t = Perf.Start(); Storm.Update(deltaTime, print); Sweep.Update(deltaTime, print); Perf.Stop("штурм", t); }
        { var t = Perf.Start(); Inspection.Update(deltaTime, print); Perf.Stop("досмотр", t); }
        { var t = Perf.Start(); Visit.Update(deltaTime, VisitContext); Perf.Stop("стоянка", t); }
        { var t = Perf.Start(); Duty(deltaTime); Perf.Stop("дежурство", t); }

        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        var tick = Perf.Start();
        var result = Tick();
        Perf.Stop("снабжение медика", tick);
        if (result.Assigned) print(result.Message, Color.LightGreen);
    }

    internal (bool Assigned, string Message) Tick()
    {
        if (Submarine.MainSub is null) return (false, "нет подлодки: сначала начни раунд");

        var medics = Medics();
        if (medics.Count == 0) return (false, "в экипаже нет бота-медика");

        var stock = Census.CountOwnSub();
        if (stock is null) return (false, "нет подлодки");
        var recipes = GameRecipes.Load();
        var allSalvage = GameSalvage.Load();
        var crewNow = GamePolicy.CrewCount();
        if (cachedPolicy is null || crewNow != policyCrew)
        {
            cachedPolicy = GamePolicy.Load(recipes, allSalvage);
            policyCrew = crewNow;
            print($"нормы лекарств: на борту {crewNow} чел., из них расчёт на {CrewNorms.WorstCases(crewNow)} тяжёлых — "
                + string.Join(", ", CrewNorms.For(crewNow).Where(n => cachedPolicy.Minimums.ContainsKey(n.Key)).Select(n => $"{Census.DisplayName(n.Key)} {n.Value}")), Color.LightBlue);
        }
        var policy = cachedPolicy;
        // What failed this round is left alone until the next one.
        var salvage = new SalvageBook(allSalvage.Sources.Where(src => !SalvageObjective.FailedInputs.Contains(src.InputId)));
        var spare = policy.Spare(stock);
        var lines = CrewNorms.ByNeed(StockReport.Build(policy.Norms, stock));
        // What a medic asked for beside a patient is made first.
        var plans = new Planner(recipes, salvage: salvage).PlanShortages(lines, spare).OrderBy(p => Ledger.Requested.Contains(p.ItemId) ? 0 : 1).ToList();
        var pressing = plans.Where(p => Ledger.Requested.Contains(p.ItemId)).ToList();
        wantedFromCrew = policy.Caps.Where(c => stock.Count(c.Key) < c.Value).Select(c => c.Key)
            .Concat(Trade.Wanted(plans).Select(w => w.ItemId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var busyOutputs = medics.SelectMany(Jobs).Select(j => j.ForItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        busyOutputs.UnionWith(FabricateObjective.FailedOutputs.Now);
        // What an engineer is already making for the medics (the batteries).
        busyOutputs.UnionWith(Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.IsOurCrew() && c.HasJob("engineer")).SelectMany(Jobs).Select(j => j.ForItemId));

        var notes = new List<string>();
        foreach (var medic in medics)
        {
            if (medic.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            // On duty in the medical bay counts as free: the duty is dropped when a job turns up.
            var onDuty = manager.Objectives.OfType<StayInMedbayObjective>().ToList();

            // A body comes before crafting and salvage: those are dropped for it (they are picked up again afterwards).
            if (!manager.Objectives.Any(o => o is MedicChore and not StayInMedbayObjective)
                && manager.CurrentObjective is null or AIObjectiveIdle or StayInMedbayObjective or FabricateObjective or SalvageObjective
                && CorpseJob(medic, manager, stock) is { } corpseLine)
            {
                manager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective or StayInMedbayObjective);
                return (true, corpseLine);
            }
            // Making something for the shelf (three medics held such jobs for 14 minutes, begun before the fight) while a patient lies there
            // for want of a medicine that can be made: the shelf waits.
            if (pressing.Count > 0 && manager.Objectives.Any(o => o is FabricateObjective or SalvageObjective)
                && !manager.Objectives.Any(o => o is FabricateObjective f && Ledger.Requested.Contains(f.Job.Recipe.OutputId) || o is SalvageObjective s && Ledger.Requested.Contains(s.Job.ForItemId))
                && manager.CurrentObjective is null or AIObjectiveIdle or StayInMedbayObjective or FabricateObjective or SalvageObjective
                && BotJobs.FirstReady(pressing.Where(p => !busyOutputs.Contains(p.ItemId)), spare,
                    r => !FabricateObjective.FailedOutputs.Contains(r.OutputId) && FindFabricator(r, medic) is not null, !Census.DeconstructorBusy() && Census.HasDeconstructor(medic)) is not null)
            {
                manager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective);
                print($"{medic.Name}: откладываю работу на склад — больному нужно: {string.Join(", ", pressing.Select(p => Census.DisplayName(p.ItemId)))}", Color.LightBlue);
            }
            if (Jobs(medic).FirstOrDefault(j => j.ForItemId != "дежурство в медотсеке") is { } running)
            {
                notes.Add($"{medic.Name} уже занят: {Census.DisplayName(running.ForItemId)}");
                continue;
            }
            if (manager.CurrentObjective is not (null or AIObjectiveIdle or StayInMedbayObjective))
            {
                notes.Add($"{medic.Name} занят ({manager.CurrentObjective.DebugTag})");
                continue;
            }
            // Under arrest or sobering up in cuffs: no work (Денис, drunk, was sent for the diamond every 8 seconds from the guardhouse, 15:38).
            if (medic.LockHands || Sobering.IsHeld(medic))
            {
                notes.Add($"{medic.Name} под стражей");
                continue;
            }
            // Not aboard (in the outpost at a stop): the game will not let him carry our things from there — every craft and salvage
            // he started was dropped a second later ("не смог донести"), one after another, and struck off for the round.
            if (medic.Submarine != Submarine.MainSub)
            {
                notes.Add($"{medic.Name} не на борту — крафт и разбор подождут");
                continue;
            }

            void EndDuty() { foreach (var duty in onDuty) manager.Objectives.Remove(duty); }

            if (Chore(medic, manager, stock, policy, plans) is { } chore)
            {
                EndDuty();
                return (true, chore);
            }

            // While a deconstructor works its products are not out yet: planning more salvage now would take apart too much.
            var canSalvage = !Census.DeconstructorBusy() && Census.HasDeconstructor(medic);
            // A recipe that failed this round (an ingredient he could not carry) is not started again — the medic tried the same
            // circuit board every 5 s for two minutes, «не смог донести: Пластик», when it was only a step towards a defibrillator.
            bool StationFree(Recipe recipe) => !FabricateObjective.FailedOutputs.Contains(recipe.OutputId) && FindFabricator(recipe, medic) is not null;

            // First the minimums; when none can be reached now, use up loot and semi-finished goods.
            var job = BotJobs.FirstReady(plans.Where(p => !busyOutputs.Contains(p.ItemId)), spare, StationFree, canSalvage)
                ?? SurplusJobs.Next(policy, recipes, salvage, stock, r => !busyOutputs.Contains(r.OutputId) && StationFree(r), canSalvage);
            switch (job)
            {
                case null:
                    notes.Add("нечего начать: минимумы не из чего добрать, излишков нет (или нет свободного фабрикатора с питанием / деконструктора)");
                    if (onDuty.Count == 0 && FindMedbay(medic) is { } medbay)
                    {
                        manager.AddObjective(new StayInMedbayObjective(medic, manager, StayInMedbayObjective.PostOf(medic, medbay), m => print(m, Color.LightBlue)));
                        notes.Add($"{medic.Name} идёт дежурить в медотсек");
                    }
                    return (false, string.Join("; ", notes));

                case SalvageJob salvageJob:
                    EndDuty();
                    manager.AddObjective(new SalvageObjective(medic, manager, salvageJob, m => print(m, Color.LightBlue)));
                    return (true, $"{medic.Name}: иду разбирать {Census.DisplayName(salvageJob.Source.InputId)} ×{salvageJob.Count} (нужно: {Census.DisplayName(salvageJob.ForItemId)})");

                case CraftJob craft when Batteries.Contains(craft.Recipe.OutputId) && IdleEngineer() is { AIController: HumanAIController eai } engineer
                                         && FindFabricator(craft.Recipe, engineer) is { } efab && FindGameRecipe(craft.Recipe, efab) is { } eRecipe:
                    // Batteries are the engineer's trade: an idle engineer makes them, the medic stays with his patients.
                    eai.ObjectiveManager.AddObjective(new FabricateObjective(engineer, eai.ObjectiveManager, craft, efab, eRecipe, m => print(m, Color.LightBlue)));
                    return (true, $"{engineer.Name} (инженер): иду делать {Census.DisplayName(craft.Recipe.OutputId)} ×{craft.Produced} в {efab.Item.Name} — для медиков");

                case CraftJob craft:
                    var fabricator = FindFabricator(craft.Recipe, medic)!;
                    if (FindGameRecipe(craft.Recipe, fabricator) is not { } gameRecipe)
                    {
                        notes.Add($"не нашёл рецепт {Census.DisplayName(craft.Recipe.OutputId)} в игре");
                        continue;
                    }
                    EndDuty();
                    manager.AddObjective(new FabricateObjective(medic, manager, craft, fabricator, gameRecipe, m => print(m, Color.LightBlue)));
                    return (true, $"{medic.Name}: иду делать {Census.DisplayName(craft.Recipe.OutputId)} ×{craft.Produced} в {fabricator.Item.Name}");
            }
        }
        return (false, string.Join("; ", notes));
    }

    /// <summary>
    /// Medicine and medical tools the medic carries off duty, when they should go back: something in his hands, or fewer than
    /// <c>ReservedSlots + 1</c> pockets free. Worn things, the ID card and what keeps him breathing stay.
    /// </summary>
    private static List<Item> Tidy(Character medic)
    {
        if (medic.Inventory is not { } inv) return [];
        var handsBusy = medic.HeldItems.Any(i => Medical(i));
        if (!handsBusy && NtcsBotAi.ItemFinder.FreeSlots(medic) > NtcsBotAi.ItemFinder.ReservedSlots) return [];
        return inv.AllItems.Distinct()
            .Where(i => !i.Removed && i.ParentInventory == inv && Medical(i) && Donors.OriginOf(i) is null && !i.HasTag("identitycard".ToIdentifier())
                && !(medic.HasEquippedItem(i) && !medic.HeldItems.Contains(i)))
            .ToList();
    }

    private static bool Medical(Item i) => i.Prefab.Category.HasFlag(MapEntityCategory.Medical) || i.HasTag("medical".ToIdentifier());

    /// <summary>
    /// The medic's other chores, before crafting: bodies to the medical bay, blood donation at an outpost,
    /// blood tests of the crew. (Trading is the outpost visit's business: <see cref="OutpostVisit"/>.) Returns the console line when a chore was given, else null.
    /// </summary>
    private string? Chore(Character medic, AIObjectiveManager manager, Stock stock, StockPolicy policy, IReadOnlyList<SupplyPlan> plans)
    {
        void Report(string m) => print(m, Color.LightBlue);
        var taken = Character.CharacterList.SelectMany(TakenTargets).ToHashSet();
        taken.UnionWith(MedicChore.GivenUp);
        var sub = Submarine.MainSub!;

        if (UniformJob(medic, manager) is { } uniformLine) return uniformLine;
        if (CorpseJob(medic, manager, stock) is { } corpseLine) return corpseLine;

        // Bought from crewmates: into the cabinets.
        if (Ledger.ToStash.Any(i => !i.Removed && i.GetRootInventoryOwner() == medic))
        {
            manager.AddObjective(new StashObjective(medic, manager, Report));
            return $"{medic.Name}: раскладываю скупленное по медшкафам";
        }

        // Off duty with medicine in hand or the pockets nearly full: everything medical goes back into the cabinets (taken again when
        // a patient needs it). Before, the medic walked about with an AED and a BVM in his hands and pockets full of bandages, and
        // at the next emergency could not pick up the one thing that mattered.
        if (Tidy(medic) is { Count: > 0 } back)
        {
            foreach (var i in back) Ledger.ToStash.Add(i);
            manager.AddObjective(new StashObjective(medic, manager, Report));
            return $"{medic.Name}: кладу лекарства обратно в шкафы ({back.Count}), руки и карманы — для следующего вызова";
        }

        // The addon «NTCS Thermal»: cold rags and drips into the heating container, or they are no use to the frozen.
        if (Readiness.Current < Readiness.Grade.Повышенная && NtcsBotAi.MedicTeam.Has(medic.ID, NtcsBotAi.MedicRole.Trauma)
            && !taken.Contains(medic) && WarmersObjective.Next(medic) is not null)
        {
            manager.AddObjective(new WarmersObjective(medic, manager, Report));
            return $"{medic.Name}: кладу грелки в термоконтейнер — должны быть тёплыми";
        }

        var crew = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && !c.Removed).ToList();
        // 2. Blood types of the crew, once the analyzer is on board.
        // Not under an alert: the medic walked the sub taking blood samples through the full alert and the flooding (round 6).
        if (Blood.GameHasBloodTypes && stock.Count("bloodanalyzer") > 0 && Readiness.Current < Readiness.Grade.Повышенная)
        {
            var patient = crew
                // Only to the players: the bots come to him themselves, at the start of every stop (Checkup).
                .Where(c => (c == medic ? !Blood.IsKnown(c) : c.IsPlayer && !c.IsIncapacitated && c.Submarine == sub && !Checkup.Seen(c)
                    && (!Blood.IsKnown(c) || Level.IsLoadedOutpost && Outpost.Docked())) && !taken.Contains(c))
                .OrderBy(c => c == medic ? 0 : 1)
                .ThenBy(c => Vector2.DistanceSquared(c.WorldPosition, medic.WorldPosition))
                .FirstOrDefault();
            if (patient is not null)
            {
                if (patient == medic)
                {
                    // His own blood: no walking needed.
                    if (Blood.TypeOf(medic) is { } own)
                    {
                        Blood.Known[medic.Name] = own;
                        print($"{medic.Name}: своя группа крови {Blood.Label(own)}", Color.LightBlue);
                    }
                    return null;
                }
                manager.AddObjective(new BloodTestObjective(medic, manager, patient, Report));
                return $"{medic.Name}: иду взять анализ крови у {patient.Name}";
            }
        }
        return null;
    }

    /// <summary>His role dealt and a uniform of it in a cabinet: he changes into it (<see cref="UniformObjective"/>).</summary>
    private string? UniformJob(Character medic, AIObjectiveManager manager)
    {
        var role = UniformObjective.Primary(NtcsBotAi.MedicTeam.Of(medic.ID));
        if (role == NtcsBotAi.MedicRole.None || UniformObjective.Done.Contains((medic.ID, role)) || CorpseObjective.HasLivePatient(medic)) return null;
        if (UniformObjective.Wears(medic, role)) { UniformObjective.Done.Add((medic.ID, role)); return null; }
        if (UniformObjective.Find(role) is not { } uniform) { UniformObjective.Done.Add((medic.ID, role)); return null; }
        manager.AddObjective(new UniformObjective(medic, manager, uniform, role, m => print(m, Color.LightBlue)));
        return $"{medic.Name}: иду переодеться в форму — {NtcsBotAi.MedicTeam.Name(role)} ({uniform.Name})";
    }

    /// <summary>The nearest body on the crew's subs that still needs the medic: carried to the medical bay, put in a bag.</summary>
    private string? CorpseJob(Character medic, AIObjectiveManager manager, Stock stock)
    {
        void Report(string m) => print(m, Color.LightBlue);
        var taken = Character.CharacterList.SelectMany(TakenTargets).ToHashSet();
        taken.UnionWith(MedicChore.GivenUp);
        var sub = Submarine.MainSub!;
        if (CorpseObjective.HasLivePatient(medic)) return null;   // the living first
        // Under an alert the bodies wait: at the end of Legat-3 three medics kept carrying the same bodies to a flooding morgue
        // («несу тело … в морг» five times each, 22:52–22:55) while the wounded lay in the water.
        if (Readiness.Current >= Readiness.Grade.Повышенная) return null;
        // The bodies go to the morgue (the guardhouse room), where the sub has one; else to the medical bay.
        if ((Brig.Room() ?? FindMedbay(medic)) is { } medbay && medbay.WaterPercentage < 30 && medbay.FireSources.Count == 0)
        {
            var bagAvailable = stock.Count("bodybag") > 0;
            var corpse = Character.CharacterList
                .Where(c => c.IsDead && c.IsHuman && !c.Removed && !taken.Contains(c) && c.SelectedBy is null
                    && c.Submarine is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where))
                    && CorpseObjective.NeedsCare(c, medbay, bagAvailable)
                    // At the stop, a stranger's things go to the deconstructor first — security's job; the medic takes the body after.
                    && !(Outpost.Docked() && !c.IsOurCrew() && Security.Bots().Count > 0))
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, medic.WorldPosition))
                .FirstOrDefault();
            if (corpse is not null)
            {
                manager.AddObjective(new CorpseObjective(medic, manager, corpse, medbay, Report));
                return $"{medic.Name}: несу тело {corpse.Name} в {(medbay == Brig.Room() ? "морг" : "медотсек")}";
            }
        }

        return null;
    }

    /// <summary>Characters a medic's chore is already about (a body, a patient, a donor).</summary>
    private static IEnumerable<Character> TakenTargets(Character character)
    {
        if (character.AIController is not HumanAIController ai) yield break;
        foreach (var objective in ai.ObjectiveManager.Objectives)
        {
            switch (objective)
            {
                case MedicChore { Abandon: false } chore when chore is not StayInMedbayObjective: yield return chore.Target; break;
            }
        }
    }

    /// <summary>
    /// The medical bay: a room whose name has "med" in it; else the room with the medical fabricator and the most medicine cabinets
    /// (the same room every time, wherever the medic stands). Custom subs often leave rooms unnamed.
    /// </summary>
    internal static Hull? FindMedbay(Character medic)
    {
        var sub = Submarine.MainSub;
        if (sub is null) return null;
        // A sub with a medical department (the Legat): the bodies and the medic's post are in the trauma room.
        if (NtcsBotAi.MedicTeam.TraumaRoomOf(sub) is { } trauma) return trauma;
        var named = Hull.HullList.FirstOrDefault(h => h.Submarine == sub
            && (h.RoomName?.Contains("med", StringComparison.OrdinalIgnoreCase) ?? false));
        if (named is not null) return named;
        return Item.ItemList
            .Where(i => i.Submarine == sub && i.CurrentHull is not null && i.Prefab.Identifier.Value is "medcabinet" or "medicalfabricator")
            .GroupBy(i => i.CurrentHull!)
            .OrderByDescending(g => g.Sum(i => i.Prefab.Identifier.Value == "medicalfabricator" ? 2 : 1))
            .Select(g => g.Key)
            .FirstOrDefault();
    }

    /// <summary>The donor is paid the blood's price from the crew's bank right after the blood is drawn.</summary>
    private void Pay(Character donor, int price)
    {
        if (price <= 0) return;
        Ledger.DonorsToPay.Add((donor, price));
        Visit.PayDonorsNow();
    }

    /// <summary>
    /// The last step of a stop: one O− pack from a known universal donor. The medic drops his other chores and jobs for it.
    /// Returns the console line.
    /// </summary>
    private string DrawBlood(Character medic)
    {
        if (!Blood.GameHasBloodTypes) return "в игре нет групп крови (нужен Neurotrauma)";
        if (medic.AIController is not HumanAIController ai) return "медик не бот";
        var donors = Character.CharacterList
            .Where(c => c != medic && c.IsHuman && c.IsOurCrew() && !c.Removed && Blood.IsUniversalDonor(c))
            .ToList();
        if (donors.Count == 0) return "доноров O− не известно (группы определяются анализатором, см. ntcslog blood)";
        if (Census.CountOwnSub(["emptybloodpack"])?.Count("emptybloodpack") is not > 0) return "нет пустого пакета для крови";
        var donor = donors.FirstOrDefault(BloodDonationObjective.CanDonate);
        if (donor is null) return $"доноры O− ({string.Join(", ", donors.Select(d => d.Name))}) сейчас не могут сдать кровь";

        var manager = ai.ObjectiveManager;
        manager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective or MedicChore);
        manager.AddObjective(new BloodDonationObjective(medic, manager, donor, Pay, m => print(m, Color.LightBlue)));
        // A respected medic: a second donor offers his blood himself.
        if (Esteem.Respected(medic) && donors.FirstOrDefault(d => d != donor && BloodDonationObjective.CanDonate(d)) is { } second)
        {
            if (second.IsBot) second.Speak($"Доктор {medic.Name}, возьмите и мою. Вам — не жалко.", delay: 3, identifier: $"ntcslogistics.volunteer.{second.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
            manager.AddObjective(new BloodDonationObjective(medic, manager, second, Pay, m => print(m, Color.LightBlue)));
            return $"{donor.Name} сдаёт O−; {second.Name} вызвался сам (врача уважают)";
        }
        return $"{medic.Name} идёт брать кровь у {donor.Name} (O−)";
    }

    /// <summary>For <c>ntcslog bodies</c>: every dead human, and why the medic does or does not carry them.</summary>
    internal IEnumerable<string> DescribeBodies()
    {
        var sub = Submarine.MainSub;
        if (sub is null) { yield return "нет подлодки"; yield break; }
        var medic = Medics().FirstOrDefault();
        var medbay = medic is null ? null : FindMedbay(medic);
        var bags = Census.CountOwnSub(["bodybag"])?.Count("bodybag") ?? 0;
        yield return $"медик: {medic?.Name ?? "нет"}; медотсек: {(medbay is null ? "не найден" : $"{medbay.DisplayName.Value} (ID {medbay.ID})")}; мешков на борту: {bags}";

        var taken = Character.CharacterList.SelectMany(TakenTargets).ToHashSet();
        var any = false;
        foreach (var c in Character.CharacterList.Where(c => c.IsDead && !c.Removed))
        {
            any = true;
            string why;
            if (!c.IsHuman) why = "не человек";
            else if (c.Submarine is not { Info.IsPlayer: true } where || !(where == sub || sub.IsConnectedTo(where))) why = $"не на нашей подлодке ({c.Submarine?.Info?.Name ?? "снаружи"})";
            else if (MedicChore.GivenUp.Contains(c)) why = "медик уже не смог в этом раунде (см. «бросил…»)";
            else if (taken.Contains(c)) why = "медик как раз этим занят";
            else if (c.SelectedBy is { } by) why = $"его держит {by.Name}";
            else if (medbay is null) why = "медотсек не найден";
            else if (!c.IsOurCrew()) why = c.CurrentHull == medbay ? "чужой, в медотсеке — медик разберёт" : "чужой: медик отнесёт в медотсек и разберёт";
            else if (c.CurrentHull == medbay && CorpseObjective.HasBag(c)) why = "в медотсеке, в мешке — всё сделано";
            else if (c.CurrentHull == medbay) why = bags > 0 ? "в медотсеке, мешок будет надет" : "в медотсеке, мешков нет";
            else why = "ждёт: медик понесёт, когда освободится";
            yield return $"  {c.Name} ({c.CurrentHull?.DisplayName.Value ?? "вне отсека"}): {why}";
        }
        if (!any) yield return "  тел нет";
    }


    /// <summary>
    /// An ID card handed to the medic — by its owner, by another player, or by security confiscating it: its owner goes to medicine
    /// (no consent asked): propofol, carried to the medical bay asleep, body parts taken there. False when the item is no ID card.
    /// </summary>
    internal bool SentenceByCard(Character giver, Character medic, Item item)
    {
        if (item.GetComponent<IdCard>() is not { } card || string.IsNullOrEmpty(card.OwnerName)) return false;
        item.Drop(medic);
        var owner = card.OwnerName.Trim();
        var own = string.Equals(owner, giver.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        var person = own ? giver : Character.CharacterList.FirstOrDefault(c => c.IsHuman && !c.Removed && c.IsOurCrew()
            && (string.Equals(c.Name.Trim(), owner, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Info?.Name?.Trim(), owner, StringComparison.OrdinalIgnoreCase)));
        if (person is null || person.IsDead)
        {
            medic.Report($"{card.OwnerName}? Его нет среди живых.", identifier: $"ntcslogistics.donor.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"{medic.Name}: ID-карта «{card.OwnerName}» — такого живого члена экипажа не нашёл", Color.Orange);
            return true;
        }
        // The once-per-10-stops limit is for giving oneself to medicine; a sentence (the card taken by security) is carried out anyway.
        if (!Security.IsSentenced(person) && Justice.CannotDonate(person.Name) is { } why)
        {
            medic.Report($"{person.Name}: {why}.", identifier: $"ntcslogistics.donor.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"{medic.Name}: ID-карта {person.Name} — {why}", Color.Orange);
            return true;
        }
        if (Harvest(person, medic, notify: !own))
            print(own ? $"{medic.Name}: {giver.Name} отдал себя медицине (ID-карта)"
                      : $"{medic.Name}: {giver.Name} сдал медицине {person.Name} (его ID-карта)", Color.LightBlue);
        return true;
    }

    /// <summary>A security sentence without a card: the medic takes the offender at once.</summary>
    internal void Sentence(Character person, Character medic)
    {
        if (person.IsDead || person.Removed) return;
        if (Harvest(person, medic, notify: true)) print($"{medic.Name}: приговор {person.Name} — на органы", Color.LightBlue);
    }

    private bool Harvest(Character person, Character medic, bool notify)
    {
        // A failure earlier this round must not block a fresh hand-over.
        MedicChore.GivenUp.Remove(person);
        Justice.GivenToMedicine.Add(person);
        if (medic.AIController is not HumanAIController { ObjectiveManager: var manager }) return false;
        if (manager.Objectives.OfType<HarvestObjective>().Any(h => h.Target == person)) return false;
        manager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective or StayInMedbayObjective);
        manager.AddObjective(new HarvestObjective(medic, manager, person, Brig.Room() ?? FindMedbay(medic), m => print(m, Color.LightBlue)));
        if (notify) Ustav.Notice(person, $"Медблок, {medic.Name}: по решению СБ вы будете разобраны на органы.");
        return true;
    }

    /// <summary>
    /// A player put an item into the medic's inventory: the medic buys what he needs (and any blood pack, which he resells) for
    /// 25% of its price, from the medical fund, quietly; anything else goes back on the floor.
    /// </summary>
    private void OnHandover(Character giver, Character medic, Item item)
    {
        // An ID card: its owner goes to medicine, his own or someone else's (no consent asked): propofol, carried to the medical
        // bay asleep, body parts taken there.
        if (SentenceByCard(giver, medic, item)) return;

        // Taken from the crew's own stock and brought back: no money, it goes back to the cabinet.
        if (item.HasTag(Census.OwnedTag))
        {
            Ledger.ToStash.Add(item);
            medic.Report("Это и так наше, из медшкафа. Спасибо, что вернул.", identifier: $"ntcslogistics.ours.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"{medic.Name}: {giver.Name} принёс {item.Name} из наших запасов — без оплаты, обратно в медшкаф", Color.Orange);
            return;
        }

        var id = item.Prefab.Identifier.Value;
        var isBlood = id.StartsWith("bloodpack", StringComparison.OrdinalIgnoreCase) || id.Equals("antibloodloss2", StringComparison.OrdinalIgnoreCase);
        if (!isBlood && !wantedFromCrew.Contains(id))
        {
            item.Drop(medic);
            medic.Report("Мне это не нужно.", identifier: $"ntcslogistics.refuse.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            return;
        }

        // The price at the outpost's cheapest store when docked, else the item's standard price.
        var stores = GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Stores?.Values;
        var storePrice = stores is null ? 0 : stores.Select(st => st.GetAdjustedItemBuyPrice(item.Prefab)).Where(p => p > 0).DefaultIfEmpty(0).Min();
        int basePrice = storePrice > 0 ? storePrice : item.Prefab.DefaultPrice?.Price ?? 0;
        var price = (int)Math.Round(basePrice * CrewSaleShare);

        switch (price > 0 ? Ledger.PayFromFund(giver, price) : true)
        {
            case false:
                item.Drop(medic);
                medic.Report("Сейчас не на что купить.", identifier: $"ntcslogistics.broke.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
                print($"{medic.Name}: не купил у {giver.Name} {item.Name} за {price} мк — в медфонде {Ledger.Fund} мк", Color.Orange);
                return;
            case null:
                print($"{medic.Name}: взял у {giver.Name} {item.Name} без оплаты (личного счёта нет — одиночная игра)", Color.LightBlue);
                break;
            default:
                print($"{medic.Name}: тихо купил у {giver.Name} {item.Name} за {price} мк из медфонда (осталось {Ledger.Fund} мк)", Color.LightBlue);
                break;
        }
        Ledger.ToStash.Add(item);
        medic.Report("Принял.", identifier: $"ntcslogistics.accept.{giver.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
    }

    internal static List<Character> Medics() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(MedicJob))
        .ToList();

    /// <summary>What the outpost visit needs: a medic and a fresh view of the stock.</summary>
    private (Character Medic, StockPolicy Policy, Stock Stock, IReadOnlyList<SupplyPlan> Plans)? VisitContext()
    {
        if (Medics().FirstOrDefault() is not { } medic || Census.CountOwnSub() is not { } stock) return null;
        var recipes = GameRecipes.Load();
        var salvage = GameSalvage.Load();
        var policy = GamePolicy.Load(recipes, salvage);
        var plans = new Planner(recipes, salvage: salvage).PlanShortages(CrewNorms.ByNeed(StockReport.Build(policy.Norms, stock)), policy.Spare(stock));
        return (medic, policy, stock, plans);
    }

    /// <summary>A medic on duty in the medical bay tells whoever comes in what is wrong with them (once every 2 minutes per person).</summary>
    private void Duty(float deltaTime)
    {
        dutyTimer -= deltaTime;
        if (dutyTimer > 0) return;
        dutyTimer = 2;
        var now = clock;
        foreach (var medic in Medics())
        {
            if (medic.AIController is not HumanAIController { ObjectiveManager.CurrentObjective: StayInMedbayObjective duty }) continue;
            if (medic.CurrentHull != duty.Medbay) continue;
            // Other medics work in the medbay too: they are not visitors to be examined.
            var visitor = Character.CharacterList.FirstOrDefault(c => c != medic && c.IsHuman && !c.IsDead && c.IsOurCrew() && !c.HasJob("medicaldoctor")
                && c.CurrentHull == duty.Medbay && Vector2.Distance(c.WorldPosition, medic.WorldPosition) < 250
                && (!examinedAt.TryGetValue(c.Name, out var at) || now - at > 120));
            if (visitor is null) continue;
            examinedAt[visitor.Name] = now;
            var text = Diagnosis.Of(visitor);
            medic.Report(text, identifier: $"ntcslogistics.diagnosis.{visitor.Name}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"{medic.Name}: {text}", Color.LightBlue);
        }
    }

    /// <summary>Removes our jobs from every medic. Returns how many were stopped.</summary>
    internal int StopAll()
    {
        var stopped = 0;
        foreach (var character in Character.CharacterList)
        {
            if (character.AIController is HumanAIController ai)
                stopped += ai.ObjectiveManager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective or MedicChore);
        }
        return stopped;
    }

    private static readonly HashSet<string> Batteries = new(StringComparer.OrdinalIgnoreCase) { "batterycell", "fulguriumbatterycell" };

    /// <summary>An engineer bot of ours aboard with nothing to do (idle, no fabrication of his own running).</summary>
    private static Character? IdleEngineer() => Character.CharacterList.FirstOrDefault(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew()
        && c.HasJob("engineer") && c.Submarine == Submarine.MainSub && c.AIController is HumanAIController ai
        && ai.ObjectiveManager.CurrentObjective is null or AIObjectiveIdle && !Jobs(c).Any());

    /// <summary>A running logistics job of a character, with the item it is for.</summary>
    private sealed record Running(string ForItemId);

    private static IEnumerable<Running> Jobs(Character character)
    {
        if (character.AIController is not HumanAIController ai) yield break;
        foreach (var objective in ai.ObjectiveManager.Objectives)
        {
            if (objective.Abandon || objective.IsCompleted) continue;
            if (objective is FabricateObjective fabricate) yield return new Running(fabricate.Job.Recipe.OutputId);
            else if (objective is SalvageObjective salvage) yield return new Running(salvage.Job.ForItemId);
            else if (objective is MedicChore chore) yield return new Running(chore.About);
        }
    }

    /// <summary>Another of ours is filling it right now (not one who left it half-way for a patient).</summary>
    private static bool Taken(Fabricator f, Character me) => Character.CharacterList.Any(c => c != me && c.IsBot && !c.IsDead && !c.Removed
        && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: FabricateObjective { Abandon: false, IsCompleted: false } job } && job.Machine == f);

    /// <summary>The nearest free, powered fabricator of the recipe's kind on the crew's own subs.</summary>
    internal static Fabricator? FindFabricator(Recipe recipe, Character character)
    {
        var id = recipe.Station == Station.MedicalFabricator ? "medicalfabricator" : "fabricator";
        var sub = Submarine.MainSub;
        if (sub is null) return null;
        return Item.ItemList
            .Where(i => i.Prefab.Identifier.Value.Equals(id, StringComparison.OrdinalIgnoreCase)
                && i.Submarine is { Info.IsPlayer: true } where && sub.IsConnectedTo(where)
                && i.HasAccess(character) && !i.IgnoreByAI(character))
            .Select(i => i.GetComponent<Fabricator>())
            .Where(f => f is not null && f.HasPower && !f.IsActive && !Taken(f, character))
            .OrderBy(f => Vector2.DistanceSquared(f!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
    }

    /// <summary>The game's recipe object behind our recipe: same product, made in this fabricator, same ingredients.</summary>
    internal static FabricationRecipe? FindGameRecipe(Recipe recipe, Fabricator fabricator)
    {
        if (!ItemPrefab.Prefabs.TryGet(recipe.OutputId.ToIdentifier(), out var prefab)) return null;
        return prefab.FabricationRecipes.Values.FirstOrDefault(r =>
            !r.RequiresRecipe
            && (r.SuitableFabricatorIdentifiers.IsDefaultOrEmpty || r.SuitableFabricatorIdentifiers.Contains(fabricator.Item.Prefab.Identifier))
            && r.RequiredItems.Length == recipe.Ingredients.Count
            && recipe.Ingredients.All(ing => r.RequiredItems.Any(req => req.ItemPrefabs.Any(p => p.Identifier.Value.Equals(ing.ItemId, StringComparison.OrdinalIgnoreCase)))));
    }
}
