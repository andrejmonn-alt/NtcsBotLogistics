using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The captain bot runs the campaign. At an outpost, after the medic's business: hires one of each profession the crew lacks,
/// buys submarine upgrades (up to 30% of the money above the bank's reserve per stop), picks the most profitable destination on
/// the campaign map and takes every mission to it the game allows. After 10 minutes at the outpost he leaves. On the way he docks at the destination's outpost, or leaves an empty location once its missions are done.
/// Never spends below the bank's 3000 mk reserve. Only when the captain is a bot.
/// </summary>
internal static class Captain
{
    private const string Job = "captain";
    internal const float StopSeconds = 600;
    // Repairs and sales first; the route before the upgrades and supplies (they depend on how deep the next route goes); the briefing last.
    // The route right after the manager's missions are collected (MissionDesk, first 50 s), so it can take them.
    private const float RepairAt = 120, SellAt = 135, HireAt = 150, RouteAt = 55, UpgradeAt = 170, SuppliesAt = 175, BriefAt = 190;
    private const double UpgradeShare = 0.3;

    private static float docked = -1;

    /// <summary>Seconds left before the stop's undocking (docked at an outpost in the campaign, with a captain bot), else <c>null</c>.</summary>
    internal static float? SecondsToDepart => GameMain.GameSession?.Campaign is not null && Level.IsLoadedOutpost && Outpost.Docked() && docked >= 0 && Bot() is not null
        ? StopSeconds - docked : null;
    private static float speed = 1;
    private static float timer;
    private static float waitTalk;
    private static bool hired, upgraded, routed, warned, departing, repaired, sold, supplied, briefed;
    /// <summary>What was done at this stop, for the briefing.</summary>
    private static readonly List<string> stopLog = new();
    private static int lastMinuteSaid = int.MaxValue;
    private static readonly int[] HornMarks = [60, 30, 10];
    private static readonly HashSet<int> hornsSounded = new();

    /// <summary>The captain bot, from the shared cache (tester's fix: the whole character list was sorted 60 times a second).</summary>
    internal static Character? Bot() => SubCache.CaptainBot() ?? Autonomy.Acting();

    // The captain's update runs twice a second, with the time gathered since (tester's fix).
    private static float capTick;

    internal static void Reset()
    {
        MissionDesk.Reset();
        hornsSounded.Clear();
        docked = -1;
        speed = 1;
        hired = upgraded = routed = warned = departing = repaired = sold = supplied = briefed = false;
        stopLog.Clear();
        lastMinuteSaid = int.MaxValue;
    }

    /// <summary>The whole stop at once, 10× faster (testing): hiring, upgrades and route within 20 s, departure in a minute.</summary>
    internal static string StartTest()
    {
        if (!Outpost.Docked()) return "капитан: проверка работает только у аванпоста";
        docked = 0;
        speed = 10;
        hired = upgraded = routed = warned = departing = repaired = sold = supplied = briefed = false;
        stopLog.Clear();
        lastMinuteSaid = int.MaxValue;
        hornsSounded.Clear();
        return "капитан: найм через 15 с, улучшения через 17 с, маршрут через 18 с, отход через 60 с";
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        capTick += deltaTime;
        if (capTick < 0.5f) return;
        deltaTime = capTick;
        capTick = 0f;
        if (GameMain.GameSession?.Campaign is not { } campaign || Submarine.MainSub is not { } sub || Bot() is not { } captain) return;

        if (Level.IsLoadedOutpost && Outpost.Docked())
        {
            if (docked < 0) docked = 0;
            var before = docked;
            docked += deltaTime * speed;
            MissionDesk.Update(deltaTime * speed, docked, print);
            // The captain's business waits for him to reach the outpost manager (Shore), at most two minutes; not in the fast test.
            var shift = speed > 1 ? 0 : Shore.CaptainShift;
            if (!repaired && docked >= RepairAt + shift) { repaired = true; foreach (var l in Repair(campaign, sub)) print(l, Color.LightBlue); }
            if (!sold && docked >= SellAt + shift) { sold = true; foreach (var l in SellLoot(campaign, sub)) print(l, Color.LightBlue); }
            if (!hired && docked >= HireAt + shift) { hired = true; foreach (var l in Hire(campaign, captain)) print(l, Color.LightBlue); }
            if (!routed && docked >= RouteAt) { routed = true; print(PlanRoute(campaign, sub, captain), Color.LightBlue); }
            if (!upgraded && docked >= UpgradeAt + shift) { upgraded = true; foreach (var l in Upgrade(campaign, sub, captain)) print(l, Color.LightBlue); }
            if (!supplied && docked >= SuppliesAt + shift) { supplied = true; foreach (var l in Supplies(campaign, sub, captain)) print(l, Color.LightBlue); }
            if (!briefed && docked >= BriefAt + shift) { briefed = true; Brief(campaign, captain, print); }
            // Every whole minute left before undocking, said aloud (9 … 1).
            var minutesLeft = (int)Math.Ceiling((StopSeconds - docked) / 60f);
            if (minutesLeft >= 1 && minutesLeft < lastMinuteSaid && docked > 1)
            {
                lastMinuteSaid = minutesLeft;
                Ustav.ToWatchers($"Капитан: до отстыковки {minutesLeft} мин.");
                captain.Report($"До отстыковки {minutesLeft} мин.", channel: Channel.Command,
                    identifier: $"ntcslogistics.departmin.{minutesLeft}".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
            // The horn at 1 minute, 30 s and 10 s before undocking: a notice on every screen, which the players' games sound.
            foreach (var mark in HornMarks)
            {
                if (hornsSounded.Contains(mark) || docked < StopSeconds - mark || docked >= StopSeconds) continue;
                hornsSounded.Add(mark);
                Ustav.Banner($"{Ustav.Alarm.DepartMarker} {(mark >= 60 ? $"{mark / 60} мин" : $"{mark} с")}! Экипажу — на борт.");
            }
            if (!warned && docked >= StopSeconds - 30)
            {
                warned = true;
                // Who is not aboard: named, not waited for (the sub leaves on time).
                var away = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew()
                    && !(c.Submarine is { } on && (on == sub || sub.DockedTo.Contains(on) && !on.Info.IsOutpost))).Select(c => c.Name).ToList();
                captain.Report($"Через 30 секунд отстыковка. Экипажу — на борт.{(away.Count > 0 ? $" Не на борту: {string.Join(", ", away)}." : " Все на борту.")}",
                    channel: Channel.Emergency, identifier: "ntcslogistics.depart30".ToIdentifier(), minDurationBetweenSimilar: 20);
            }
            if (docked >= StopSeconds) TryDepart(campaign, sub, captain, deltaTime, "стоянка окончена", print);
            return;
        }

        timer -= deltaTime;
        if (timer > 0) return;
        timer = 2;
        if (Level.Loaded is not { Type: LevelData.LevelType.LocationConnection } level) return;

        // At the end of the route: the navigator docks at the outpost there (the game then moves on by itself); an empty location
        // is left once its missions are done.
        if (level.EndOutpost is not null) return;
        if (!sub.AtEndExit) return;
        var missionsLeft = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
            .Any(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && !m.Completed && m.SonarLabels.Any());
        if (missionsLeft && !Autonomy.WaitedEnough()) return;
        if (Autonomy.Active && !departing)
        {
            if (LeaveEmpty(campaign, level, sub, print)) return;
        }
        else if (!missionsLeft) TryDepart(campaign, sub, captain, 2, "задания здесь выполнены", print);
    }

    /// <summary>Leaves as soon as a destination is chosen (whoever is not aboard by then stays behind: the 30 s warning is the only call).</summary>
    private static void TryDepart(CampaignMode campaign, Submarine sub, Character captain, float deltaTime, string why, Action<string, Color?> print)
    {
        if (departing) return;
        // The crew is storming the outpost: nobody leaves until the storm is over.
        if ((Storm.Active || Sweep.Active) && !(Autonomy.Active && docked > 3 * StopSeconds)) return;
        // On strike: nobody casts off until it is settled.
        if (Esteem.StrikeTarget is not null)
        {
            waitTalk -= deltaTime;
            if (waitTalk > 0) return;
            waitTalk = 60;
            captain.Report($"Экипаж бастует против {Esteem.StrikeTarget} — отход отложен.", identifier: "ntcslogistics.strikehold".ToIdentifier(), minDurationBetweenSimilar: 50);
            return;
        }
        if (campaign.GetAvailableTransition() == CampaignMode.TransitionType.None)
        {
            waitTalk -= deltaTime;
            if (waitTalk > 0) return;
            waitTalk = 60;
            captain.Report("Пункт назначения не утверждён — отстыковка отложена.", identifier: "ntcslogistics.nodest".ToIdentifier(), minDurationBetweenSimilar: 50);
            print("капитан: отход невозможен — на карте не выбран пункт назначения", Color.Orange);
            if (Autonomy.Active) print(PlanRoute(campaign, sub, captain), Color.LightBlue);
            return;
        }
        departing = true;
        Ustav.ToWatchers($"Капитан: отходим, курс — {campaign.Map?.SelectedLocation?.DisplayName.Value ?? "дальше"}.");
        captain.Report("Отстыковку разрешаю. Отходим. Уровень — «Боевая готовность».", channel: Channel.Emergency, identifier: "ntcslogistics.depart".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"капитан: {why} — отходим", Color.LightGreen);
        campaign.LoadNewLevel();
    }

    /// <summary>One of each profession the crew lacks (alive, players count too), the cheapest candidate, above the reserve.</summary>
    internal static IEnumerable<string> Hire(CampaignMode campaign, Character captain)
    {
        var location = campaign.Map?.CurrentLocation;
        if (location is null || !location.HasHireableCharacters()) { yield return "капитан, найм: здесь не нанимают"; yield break; }
        var have = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Info?.Job is not null)
            .Select(c => c.Info!.Job!.Prefab.Identifier)
            .Concat(campaign.CrewManager?.GetCharacterInfos().Where(i => i.Job is not null).Select(i => i.Job!.Prefab.Identifier) ?? Enumerable.Empty<Identifier>())
            .ToHashSet();
        var candidates = location.GetHireableCharacters().Where(i => i.Job is not null && !have.Contains(i.Job.Prefab.Identifier))
            .GroupBy(i => i.Job!.Prefab.Identifier)
            .Select(g => g.OrderBy(i => HireManager.GetSalaryFor(i)).First())
            .OrderBy(i => HireManager.GetSalaryFor(i))
            .ToList();
        // The Legat's complement: up to the mode's count of each trade, not one of each — the cheapest first, the most short first.
        if (ModSettings.LegatRoster)
        {
            var count = (campaign.CrewManager?.GetCharacterInfos().Where(i => i.Job is not null).Select(i => i.Job!.Prefab.Identifier)
                    ?? Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Info?.Job is not null).Select(c => c.Info!.Job!.Prefab.Identifier))
                .GroupBy(j => j).ToDictionary(g => g.Key, g => g.Count());
            var shortOf = Staffing.Legat.ToDictionary(r => r.Job.ToIdentifier(), r => r.Count - count.GetValueOrDefault(r.Job.ToIdentifier()));
            candidates = location.GetHireableCharacters().Where(i => i.Job is not null && shortOf.GetValueOrDefault(i.Job.Prefab.Identifier) > 0)
                .GroupBy(i => i.Job!.Prefab.Identifier)
                .SelectMany(g => g.OrderBy(i => HireManager.GetSalaryFor(i)).Take(shortOf[g.Key]))
                .OrderByDescending(i => shortOf[i.Job!.Prefab.Identifier]).ThenBy(i => HireManager.GetSalaryFor(i))
                .ToList();
            if (candidates.Count == 0) { yield return "капитан, найм: штат «Легата» полон (или нанять некого)"; yield break; }
        }
        if (candidates.Count == 0) { yield return "капитан, найм: все профессии на месте"; yield break; }
        foreach (var info in candidates)
        {
            var price = HireManager.GetSalaryFor(info);
            if (price > Budget.Spendable(campaign, urgent: false))
            {
                yield return $"капитан, найм: {info.Job!.Name.Value} {info.Name} стоит {price} мк — нет денег сверх запаса {Budget.BankReserve} мк";
                continue;
            }
            if (!campaign.Bank.TryDeduct(price)) continue;
            if (!campaign.TryHireCharacter(location, info, takeMoney: false)) { campaign.Bank.Give(price); continue; }
            captain.Report($"В экипаж принят: {info.Job!.Name.Value} {info.Name} — Доброволец, под наставничество блока.", identifier: $"ntcslogistics.hire.{info.Job.Prefab.Identifier}".ToIdentifier(), minDurationBetweenSimilar: 10);
            yield return $"капитан, найм: {info.Job!.Name.Value} {info.Name} за {price} мк (появится в начале следующего раунда)";
        }
        (campaign as MultiPlayerCampaign)?.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.Misc);
    }

    /// <summary>
    /// The cheapest upgrade levels first, one level of each per stop, up to 30% of the money above the reserve. Levels that need
    /// materials are left to the players. They are fitted at the start of the next round.
    /// </summary>
    /// <summary>The outpost's shipyard: hull, then devices, then lost shuttles — each only if the bank can pay for it (the reserve may go).</summary>
    internal static IEnumerable<string> Repair(CampaignMode campaign, Submarine sub)
    {
        bool OurPart(Submarine? s) => s is not null && s.Info.Type == SubmarineType.Player && (s == sub || sub.DockedTo.Contains(s));
        var hull = CampaignMode.GetHullRepairCost();
        if (hull > 0 && campaign.Bank.TryDeduct(hull))
        {
            foreach (var wall in Structure.WallList.Where(w => OurPart(w.Submarine)))
                for (var i = 0; i < wall.SectionCount; i++) wall.SetDamage(i, 0, createNetworkEvent: true, createExplosionEffect: false);
            stopLog.Add($"корпус заделан ({hull} мк)");
            yield return $"капитан, верфь: корпус заделан — {hull} мк";
            foreach (var line in Treasury.HullFine(campaign, hull)) yield return line;
        }
        else if (hull > 0) yield return $"капитан, верфь: заделка корпуса {hull} мк — денег нет";
        var devices = CampaignMode.GetItemRepairCost();
        if (devices > 0 && campaign.Bank.TryDeduct(devices))
        {
            foreach (var item in Item.ItemList.Where(i => OurPart(i.Submarine) && i.GetComponent<Repairable>() is not null && i.Condition < i.MaxCondition))
                item.Condition = item.MaxCondition;
            stopLog.Add($"устройства отремонтированы ({devices} мк)");
            yield return $"капитан, верфь: устройства отремонтированы — {devices} мк";
        }
        else if (devices > 0) yield return $"капитан, верфь: ремонт устройств {devices} мк — денег нет";
        if (sub.Info.LeftBehindDockingPortIDs.Count > 0 && !campaign.PurchasedLostShuttles
            && Budget.Spendable(campaign, urgent: false) >= CampaignMode.ShuttleReplaceCost && campaign.Bank.TryDeduct(CampaignMode.ShuttleReplaceCost))
        {
            campaign.PurchasedLostShuttles = true;
            stopLog.Add($"потерянные шаттлы заказаны ({CampaignMode.ShuttleReplaceCost} мк)");
            yield return $"капитан, верфь: потерянные шаттлы вернут к следующему выходу — {CampaignMode.ShuttleReplaceCost} мк";
        }
    }

    /// <summary>Minerals kept aboard (each kind), the rest sold; body parts kept (each kind).</summary>
    private const int KeepMinerals = 8, KeepParts = 2;
    private static readonly string[] KeepTags = ["weapon", "gun", "ammo", "diving", "oxygensource", "medical", "tool", "weldingtoolfuel"];

    /// <summary>
    /// Sells what the sorties brought in: minerals above <see cref="KeepMinerals"/> of a kind, body parts above <see cref="KeepParts"/>,
    /// and wreck loot (marked when picked up) except weapons, ammo, gear, medicine and tools. Each kind to the store that pays most.
    /// </summary>
    internal static IEnumerable<string> SellLoot(CampaignMode campaign, Submarine sub)
    {
        if (campaign.Map?.CurrentLocation?.Stores is not { Count: > 0 } storeMap) yield break;
        var stores = storeMap.Values.ToList();
        var parts = Harvest.Parts.Select(p => p.ItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loose = Item.ItemList.Where(i => Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character && i.Condition > 0).ToList();
        var toSell = new List<Item>();
        foreach (var group in loose.GroupBy(i => i.Prefab.Identifier.Value))
        {
            var id = group.Key;
            if (SalvageRules.Minerals.Contains(id)) toSell.AddRange(group.Skip(KeepMinerals));
            else if (parts.Contains(id)) toSell.AddRange(group.Skip(KeepParts));
            else toSell.AddRange(group.Where(i => i.HasTag(Mechanic.SalvageTag) && !KeepTags.Any(t => i.HasTag(t.ToIdentifier()))));
        }
        var total = 0;
        var lines = new List<string>();
        foreach (var kind in toSell.GroupBy(i => i.Prefab))
        {
            var best = stores.Select(s => (Store: s, Price: s.GetAdjustedItemSellPrice(kind.Key))).Where(x => x.Price > 0)
                .OrderByDescending(x => x.Price).FirstOrDefault();
            if (best.Store is null) continue;
            var units = kind.Take(Math.Min(kind.Count(), best.Store.Balance / best.Price)).ToList();
            if (units.Count == 0) continue;
            foreach (var u in units) Entity.Spawner?.AddItemToRemoveQueue(u);
            var sum = units.Count * best.Price;
            best.Store.Balance -= sum;
            campaign.Bank.Give(sum);
            total += sum;
            lines.Add($"{kind.Key.Name.Value} ×{units.Count}");
        }
        if (total == 0) yield break;
        stopLog.Add($"продана добыча на {total} мк");
        yield return $"капитан, продажа добычи на {total} мк в общий банк: {string.Join(", ", lines)}";
    }

    /// <summary>The deepest point of the chosen route, in metres (0 when no route is chosen).</summary>
    internal static float NextRouteDepth(CampaignMode campaign)
    {
        if (campaign.Map?.SelectedConnection?.LevelData is not { } next) return 0;
        return (next.InitialDepth + next.Size.Y) * Physics.DisplayToRealWorldRatio;
    }

    /// <summary>A suit's rating (metres) from its prefab.</summary>
    private static float Rating(ItemPrefab p) => p.ConfigElement.GetChildElements("Wearable")
        .Select(e => e.GetAttributeFloat("pressureprotection", 0)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// Supplies for the trips outside: oxygen tanks, welding fuel, fuel for the plasma cutter, and diving suits that hold the next route's depth.
    /// </summary>
    internal static IEnumerable<string> Supplies(CampaignMode campaign, Submarine sub, Character captain)
    {
        // The Legat's complement: a suit for every soul aboard (at full alert all must wear one); else the divers.
        var divers = ModSettings.LegatRoster
            ? Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && c.IsOurCrew())
            : Math.Max(2, Mechanic.Bots().Count() + Security.Bots().Count());
        var aboard = Item.ItemList.Where(i => Shop.Aboard(i, sub) && i.Condition > 10).ToList();
        void Deliver(ItemPrefab p) => Entity.Spawner?.AddItemToSpawnQueue(p, captain.WorldPosition, onSpawned: Census.MarkOwned);
        IEnumerable<string> Need(string what, int have, int want, Func<ItemPrefab, bool> match, bool urgent)
        {
            if (have >= want) yield break;
            var b = Shop.Buy(campaign, match, want - have, urgent, Deliver);
            if (b is null) { yield return $"капитан, снабжение: {what} ({have} из {want}) — на станции не продают"; yield break; }
            if (b.Value.Count == 0) { yield return $"капитан, снабжение: {what} ({have} из {want}) — нет денег"; yield break; }
            stopLog.Add($"{b.Value.Name} ×{b.Value.Count}");
            yield return $"капитан, снабжение: {b.Value.Name} ×{b.Value.Count} за {b.Value.Paid} мк ({what}: было {have}, нужно {want})";
        }

        // The medic's surgery kit, at any price (the whole bank): without it no operation is possible. Then what the operations use up.
        var kits = aboard.Count(i => i.Prefab.Identifier == "surgerykit");
        foreach (var l in Need("хирургический набор", kits, 1, p => p.Identifier == "surgerykit", urgent: true)) yield return l;
        foreach (var (id, what, want) in new[] { ("antisepticspray", "антисептический распылитель", 1), ("antibloodloss1", "физраствор", 4),
                     ("suture", "швы", 16), ("streptokinase", "стрептокиназа", 2) })
        {
            if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out _) is false) continue;
            var have = aboard.Count(i => i.Prefab.Identifier == id);
            foreach (var l in Need(what, have, want, p => p.Identifier == id, urgent: have == 0 && id == "antibloodloss1")) yield return l;
        }

        // Oxygen and suits are the engineers' requisition (the captain's bank pays): the engineer files it on his channel.
        var engineer = Engineer.Bots().OrderBy(e => e.ID).FirstOrDefault();
        IEnumerable<string> EngineerNeed(string what, int have, int want, Func<ItemPrefab, bool> match, bool urgent)
        {
            foreach (var l in Need(what, have, want, match, urgent))
            {
                if (engineer is not null && l.Contains(" мк ("))
                    engineer.Report($"Заявка: {what} — {want - have}. Проведена.", identifier: $"ntcslogistics.gearbuy.{what}".ToIdentifier(), minDurationBetweenSimilar: 30);
                yield return engineer is null ? l : l.Replace("капитан, снабжение:", $"инженер {engineer.Name}, снабжение:");
            }
        }
        var oxygen = aboard.Count(i => i.Prefab.Identifier == "oxygentank");
        foreach (var l in EngineerNeed("кислородные баллоны", oxygen, 2 * divers, p => p.Identifier == "oxygentank", urgent: oxygen == 0)) yield return l;
        // Empty fuel tanks are filled up by the engineer, an ethanol each: buy that first; an empty one nobody can fill does not count.
        var welding = aboard.Count(i => i.Prefab.Identifier == "weldingfueltank" && i.ConditionPercentage > EngineerGear.EmptyBelow);
        var empty = Item.ItemList.Count(i => Shop.Aboard(i, sub) && i.Prefab.Identifier == "weldingfueltank" && i.ConditionPercentage <= EngineerGear.EmptyBelow);
        if (engineer is not null && empty > 0 && aboard.Any(i => i.Prefab.Identifier == "fabricator"))
        {
            var ethanol = Census.FindOwnUnits(["ethanol"], engineer).Count();
            foreach (var l in EngineerNeed("спирт для топливных баллонов", ethanol, Math.Min(empty, 6), p => p.Identifier == "ethanol", urgent: false)) yield return l;
            var sold = campaign.Map?.CurrentLocation?.Stores?.Values.Any(s => s.Stock.Any(i => i.ItemPrefab.Identifier == "ethanol")) == true;
            welding += sold ? empty : Math.Min(empty, ethanol);
        }
        foreach (var l in Need("топливо для сварки", welding, Math.Max(3, 2 * Mechanic.Bots().Count()), p => p.Identifier == "weldingfueltank", urgent: false)) yield return l;
        if (Item.ItemList.FirstOrDefault(i => Shop.Aboard(i, sub) && i.Prefab.Identifier == MiningObjective.Cutter)?.GetComponent<ItemContainer>() is { } cutter)
        {
            var fuel = aboard.Count(i => cutter.CanBeContained(i.Prefab) && i.Prefab.Identifier != "oxygentank");
            foreach (var l in Need("топливо для плазменного резака", fuel, 2 * Math.Max(1, Mechanic.Bots().Count()),
                         p => cutter.CanBeContained(p) && p.Identifier != "oxygentank", urgent: false)) yield return l;
        }
        // Suits for the deepest point of the next route (and never for less than where we stand now).
        var depth = Math.Max(NextRouteDepth(campaign), Level.Loaded?.GetRealWorldDepth(sub.WorldPosition.Y) ?? 0);
        if (depth > 0)
        {
            var suits = aboard.Count(i => (i.GetComponent<Wearable>()?.PressureProtection ?? 0) >= depth);
            foreach (var l in EngineerNeed($"скафандры на {depth:0} м", suits, divers, p => Rating(p) >= depth, urgent: false)) yield return l;
        }
    }

    /// <summary>The briefing on the radio: the plan and what the stop cost (for the players: the console is the server's).</summary>
    private static void Brief(CampaignMode campaign, Character captain, Action<string, Color?> print)
    {
        var map = campaign.Map;
        var route = map?.SelectedLocation is { } dest && dest != map.CurrentLocation ? dest.DisplayName.Value : "не выбран";
        var missions = map?.CurrentLocation?.SelectedMissions.Count(m => m.Prefab.ShowInMenus) ?? 0;
        var depth = NextRouteDepth(campaign);
        var line = $"План стоянки и похода: курс — {route}, заданий {missions}{(depth > 0 ? $", глубина до {depth:0} м" : "")}. "
            + (stopLog.Count > 0 ? $"Сделано: {string.Join("; ", stopLog)}. " : "")
            + $"Банк {campaign.Bank.Balance} мк. Отход через {(int)Math.Max(0, (StopSeconds - docked) / 60)} мин.";
        captain.Report(line, channel: Channel.Command, identifier: "ntcslogistics.brief".ToIdentifier(), minDurationBetweenSimilar: 30);
        print($"капитан, доклад: {line}", Color.LightBlue);
    }

    internal static IEnumerable<string> Upgrade(CampaignMode campaign, Submarine sub, Character captain)
    {
        var manager = campaign.UpgradeManager;
        if (manager is null || !manager.CanUpgradeSub() || sub.Info is null) yield break;
        var location = campaign.Map?.CurrentLocation;
        var budget = (int)(Budget.Spendable(campaign, urgent: false) * UpgradeShare);
        var items = Item.ItemList.Where(i => i.Submarine == sub).ToList();

        var options = UpgradePrefab.Prefabs.Where(p => !p.HideInMenus && p.IsApplicable(sub.Info))
            .SelectMany(p => p.UpgradeCategories.Select(c => (Prefab: p, Category: c)))
            .Where(o => o.Category.IsWallUpgrade || items.Any(i => o.Category.CanBeApplied(i, o.Prefab)))
            .Select(o => (o.Prefab, o.Category, Level: manager.GetUpgradeLevel(o.Prefab, o.Category)))
            .Where(o => o.Level < o.Prefab.GetMaxLevelForCurrentSub() && !o.Prefab.ResourceCosts.Any(r => r.AppliesForLevel(o.Level + 1)))
            .Select(o => (o.Prefab, o.Category, o.Level, Price: o.Prefab.Price.GetBuyPrice(o.Prefab, o.Level, location)))
            .Where(o => o.Price > 0)
            .OrderBy(o => o.Price)
            .ToList();
        // The next route goes deeper than the hull holds: the hull upgrade (it raises the crush depth) comes first, even above the 30% share.
        var deep = NextRouteDepth(campaign) > sub.RealWorldCrushDepth - 200;
        var wall = options.FirstOrDefault(o => o.Prefab.Identifier == "increasewallhealth");
        if (deep && wall.Prefab is not null)
        {
            options.Remove(wall);
            options.Insert(0, wall);
            budget = Math.Max(budget, Math.Min(wall.Price, Budget.Spendable(campaign, urgent: false)));
            yield return $"капитан, улучшения: следующий маршрут до {NextRouteDepth(campaign):0} м, корпус держит {sub.RealWorldCrushDepth:0} м — сначала корпус";
        }

        var spent = 0;
        var bought = new List<string>();
        foreach (var o in options)
        {
            if (spent + o.Price > budget) break;
            if (!campaign.Bank.TryDeduct(o.Price)) break;
            manager.AddUpgradeExternally(o.Prefab, o.Category, 1);
            spent += o.Price;
            bought.Add($"{o.Category.Name.Value}: {o.Prefab.Name.Value} → ур. {o.Level + 1}");
        }
        if (bought.Count == 0)
        {
            yield return options.Count == 0 ? "капитан, улучшения: доступных без материалов нет"
                : $"капитан, улучшения: самое дешёвое {options[0].Price} мк — больше 30% от денег сверх запаса ({budget} мк)";
            yield break;
        }
        (campaign as MultiPlayerCampaign)?.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.UpgradeManager);
        stopLog.Add($"улучшения на {spent} мк");
        captain.Report($"Улучшения подлодки утверждены: {bought.Count} поз. на {spent} мк, статья «ремонт». Основание — устойчивость систем.", identifier: "ntcslogistics.upgrades".ToIdentifier(), minDurationBetweenSimilar: 10);
        yield return $"капитан, улучшения на {spent} мк (поставят в начале следующего раунда): {string.Join("; ", bought)}";
    }

    /// <summary>
    /// The destination whose missions pay the most (as many as the game lets you take at once), and all those missions taken.
    /// With no missions anywhere, the players' own choice of destination stays.
    /// </summary>
    internal static string PlanRoute(CampaignMode campaign, Submarine sub, Character captain)
    {
        var map = campaign.Map;
        var here = map?.CurrentLocation;
        if (map is null || here is null) return "капитан, маршрут: карты нет";
        var max = Math.Max(1, campaign.Settings.TotalMaxMissionCount);

        // A locked passage (the gate to the next biome) cannot be chosen: the game would refuse it with an error.
        var choices = here.Connections.Where(c => !c.Locked).Select(c => c.OtherLocation(here)).Distinct()
            .Select(dest =>
            {
                var missions = here.AvailableMissions.Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && m.Locations.Length > 1 && m.Locations[1] == dest)
                    .OrderByDescending(m => m.GetReward(sub)).Take(max).ToList();
                return (Dest: dest, Missions: missions, Reward: missions.Sum(m => m.GetReward(sub)));
            })
            .OrderBy(c => Autonomy.Lost(c.Dest) ? 1 : 0).ThenByDescending(c => c.Reward)
            .ToList();
        var best = choices.FirstOrDefault();
        if (best.Dest is null || best.Reward <= 0)
        {
            if (Autonomy.Active && map.SelectedLocation is null && Anywhere(here, null) is { } any)
            {
                map.SelectLocation(any);
                (campaign as MultiPlayerCampaign)?.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.MapAndMissions);
                return $"капитан, маршрут: заданий нет — идём в {any.DisplayName.Value}";
            }
            return map.SelectedLocation is { } chosen
                ? $"капитан, маршрут: заданий нет — идём, куда выбрано: {chosen.DisplayName.Value}"
                : "капитан, маршрут: заданий нет и пункт назначения не выбран — выбери на карте сам";
        }

        map.SelectLocation(best.Dest);
        foreach (var m in here.SelectedMissions.Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && !best.Missions.Contains(m)).ToList())
            here.DeselectMission(m);
        foreach (var m in best.Missions) here.SelectMission(m);
        (campaign as MultiPlayerCampaign)?.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.MapAndMissions);

        var others = string.Join(", ", choices.Skip(1).Select(c => $"{c.Dest.DisplayName.Value} {c.Reward}"));
        Ustav.ToWatchers($"Капитан: курс на {best.Dest.DisplayName.Value}, заданий {best.Missions.Count} на {best.Reward}.");
        captain.Report($"Оперативный план миссии: курс на {best.Dest.DisplayName.Value}, заданий {best.Missions.Count}, средства миссии {best.Reward} мк.", identifier: "ntcslogistics.route".ToIdentifier(), minDurationBetweenSimilar: 10);
        return $"капитан, маршрут: {best.Dest.DisplayName.Value} — {string.Join("; ", best.Missions.Select(m => $"{m.Name.Value} {m.GetReward(sub)} мк"))} (другие: {(others.Length > 0 ? others : "нет")})";
    }

    /// <summary>With no missions to go by: a neighbour with an outpost, one not seen yet first; not where the crew was lost twice, not back.</summary>
    private static Location? Anywhere(Location here, Location? from) => here.Connections.Where(c => !c.Locked).Select(c => c.OtherLocation(here)).Distinct()
        .OrderBy(l => Autonomy.Lost(l) ? 1 : 0).ThenBy(l => l == from ? 1 : 0).ThenBy(l => l.Type?.HasOutpost == true ? 0 : 1).ThenBy(l => l.Visited ? 1 : 0)
        .FirstOrDefault();

    /// <summary>
    /// The bots alone at a place without an outpost: the map is moved there, as the game does when a player presses «leave», the next leg is
    /// chosen, and on. True when the sub is leaving.
    /// </summary>
    private static bool LeaveEmpty(CampaignMode campaign, Level level, Submarine sub, Action<string, Color?> print)
    {
        if (campaign.Map is not { } map || level.EndLocation is not { } end || campaign.GetAvailableTransition() != CampaignMode.TransitionType.ProgressToNextEmptyLocation) return false;
        if (Anywhere(end, level.StartLocation) is not { } next) return false;
        departing = true;
        map.SetLocation(map.Locations.IndexOf(end));
        map.SelectLocation(next);
        print($"капитан: «{end.DisplayName.Value}» без станции — идём дальше, в {next.DisplayName.Value}", Color.LightGreen);
        campaign.LoadNewLevel();
        return true;
    }

    internal static string Describe()
    {
        var captain = Bot();
        if (captain is null) return "в экипаже нет бота-капитана (капитан — игрок, всё решает он)";
        var stop = docked >= 0 && Outpost.Docked() ? $", на стоянке {(int)docked} с из {(int)StopSeconds}" : "";
        return $"Командарм {captain.Name}{stop}; банк {GameMain.GameSession?.Campaign?.Bank.Balance ?? 0} мк, запас {Budget.BankReserve}; {Readiness.Describe()}";
    }
}
