using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The captain bot runs the campaign. At an outpost, after the medic's business: hires one of each profession the crew lacks,
/// buys submarine upgrades (up to 30% of the money above the bank's reserve per stop), picks the most profitable destination on
/// the campaign map and takes every mission to it the game allows. After 10 minutes at the outpost he leaves — once the whole
/// crew is aboard. On the way he docks at the destination's outpost, or leaves an empty location once its missions are done.
/// Never spends below the bank's 3000 mk reserve. Only when the captain is a bot.
/// </summary>
internal static class Captain
{
    private const string Job = "captain";
    internal const float StopSeconds = 600;
    private const float HireAt = 150, UpgradeAt = 165, RouteAt = 180;
    private const double UpgradeShare = 0.3;

    private static float docked = -1;
    private static float speed = 1;
    private static float timer;
    private static float waitTalk;
    private static bool hired, upgraded, routed, warned, departing;

    internal static Character? Bot() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOnPlayerTeam && c.HasJob(Job))
        .OrderBy(c => c.ID).FirstOrDefault();

    internal static void Reset()
    {
        docked = -1;
        speed = 1;
        hired = upgraded = routed = warned = departing = false;
    }

    /// <summary>The whole stop at once, 10× faster (testing): hiring, upgrades and route within 20 s, departure in a minute.</summary>
    internal static string StartTest()
    {
        if (!Outpost.Docked()) return "капитан: проверка работает только у аванпоста";
        docked = 0;
        speed = 10;
        hired = upgraded = routed = warned = departing = false;
        return "капитан: найм через 15 с, улучшения через 17 с, маршрут через 18 с, отход через 60 с";
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if (GameMain.GameSession?.Campaign is not { } campaign || Submarine.MainSub is not { } sub || Bot() is not { } captain) return;

        if (Level.IsLoadedOutpost && Outpost.Docked())
        {
            if (docked < 0) docked = 0;
            var before = docked;
            docked += deltaTime * speed;
            if (!hired && docked >= HireAt) { hired = true; foreach (var l in Hire(campaign, captain)) print(l, Color.LightBlue); }
            if (!upgraded && docked >= UpgradeAt) { upgraded = true; foreach (var l in Upgrade(campaign, sub, captain)) print(l, Color.LightBlue); }
            if (!routed && docked >= RouteAt) { routed = true; print(PlanRoute(campaign, sub, captain), Color.LightBlue); }
            if (!warned && docked >= StopSeconds - 30)
            {
                warned = true;
                captain.Speak("Через 30 секунд отходим. Всем на борт!", identifier: "ntcslogistics.depart30".ToIdentifier(), minDurationBetweenSimilar: 20);
            }
            if (docked >= StopSeconds) TryDepart(campaign, sub, captain, deltaTime, "стоянка окончена", print);
            return;
        }

        timer -= deltaTime;
        if (timer > 0) return;
        timer = 2;
        if (Level.Loaded is not { Type: LevelData.LevelType.LocationConnection } level) return;

        // At the end of the route: dock at the outpost there (the game moves on by itself), or leave an empty location.
        if (level.EndOutpost is not null)
        {
            var steering = Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<Steering>()).FirstOrDefault(s => s is not null);
            if (steering?.DockingSources.Any(p => !p.Docked && p.AnotherPortInProximity) == true)
            {
                steering.Item.SendSignal("1", "toggle_docking");
                captain.Speak("Швартуемся.", identifier: "ntcslogistics.dock".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
            return;
        }
        if (!sub.AtEndExit) return;
        var missionsLeft = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>()).Any(m => !m.Completed && m.SonarLabels.Any());
        if (!missionsLeft) TryDepart(campaign, sub, captain, 2, "задания здесь выполнены", print);
    }

    /// <summary>Leaves once everyone alive is aboard the sub; until then calls the missing ones once a minute.</summary>
    private static void TryDepart(CampaignMode campaign, Submarine sub, Character captain, float deltaTime, string why, Action<string, Color?> print)
    {
        if (departing) return;
        if (campaign.GetAvailableTransition() == CampaignMode.TransitionType.None)
        {
            waitTalk -= deltaTime;
            if (waitTalk > 0) return;
            waitTalk = 60;
            captain.Speak("Пункт назначения не выбран — отойти не могу.", identifier: "ntcslogistics.nodest".ToIdentifier(), minDurationBetweenSimilar: 50);
            print("капитан: отход невозможен — на карте не выбран пункт назначения", Color.Orange);
            return;
        }
        var missing = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOnPlayerTeam
            && c.Submarine is not { Info.IsPlayer: true } && !(c.Submarine is { } s && sub.DockedTo.Contains(s) && s.Info?.IsPlayer == true)).ToList();
        if (missing.Count > 0)
        {
            waitTalk -= deltaTime;
            if (waitTalk > 0) return;
            waitTalk = 60;
            var names = string.Join(", ", missing.Select(c => c.Name));
            captain.Speak($"Ждём на борт: {names}.", identifier: "ntcslogistics.waitcrew".ToIdentifier(), minDurationBetweenSimilar: 50);
            print($"капитан: {why}, но не на борту: {names}", Color.Orange);
            return;
        }
        departing = true;
        captain.Speak("Все на борту. Отходим!", identifier: "ntcslogistics.depart".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"капитан: {why} — отходим", Color.LightGreen);
        campaign.LoadNewLevel();
    }

    /// <summary>One of each profession the crew lacks (alive, players count too), the cheapest candidate, above the reserve.</summary>
    internal static IEnumerable<string> Hire(CampaignMode campaign, Character captain)
    {
        var location = campaign.Map?.CurrentLocation;
        if (location is null || !location.HasHireableCharacters()) { yield return "капитан, найм: здесь не нанимают"; yield break; }
        var have = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOnPlayerTeam && c.Info?.Job is not null)
            .Select(c => c.Info!.Job!.Prefab.Identifier)
            .Concat(campaign.CrewManager?.GetCharacterInfos().Where(i => i.Job is not null).Select(i => i.Job!.Prefab.Identifier) ?? Enumerable.Empty<Identifier>())
            .ToHashSet();
        var candidates = location.GetHireableCharacters().Where(i => i.Job is not null && !have.Contains(i.Job.Prefab.Identifier))
            .GroupBy(i => i.Job!.Prefab.Identifier)
            .Select(g => g.OrderBy(i => HireManager.GetSalaryFor(i)).First())
            .OrderBy(i => HireManager.GetSalaryFor(i))
            .ToList();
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
            captain.Speak($"Нанял: {info.Job!.Name.Value} {info.Name}.", identifier: $"ntcslogistics.hire.{info.Job.Prefab.Identifier}".ToIdentifier(), minDurationBetweenSimilar: 10);
            yield return $"капитан, найм: {info.Job!.Name.Value} {info.Name} за {price} мк (появится в начале следующего раунда)";
        }
        (campaign as MultiPlayerCampaign)?.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.Misc);
    }

    /// <summary>
    /// The cheapest upgrade levels first, one level of each per stop, up to 30% of the money above the reserve. Levels that need
    /// materials are left to the players. They are fitted at the start of the next round.
    /// </summary>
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
        captain.Speak($"Заказал улучшения подлодки: {bought.Count} шт. на {spent} мк.", identifier: "ntcslogistics.upgrades".ToIdentifier(), minDurationBetweenSimilar: 10);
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

        var choices = here.Connections.Select(c => c.OtherLocation(here)).Distinct()
            .Select(dest =>
            {
                var missions = here.AvailableMissions.Where(m => m.Prefab.ShowInMenus && !m.Prefab.IsSideObjective && m.Locations.Length > 1 && m.Locations[1] == dest)
                    .OrderByDescending(m => m.GetReward(sub)).Take(max).ToList();
                return (Dest: dest, Missions: missions, Reward: missions.Sum(m => m.GetReward(sub)));
            })
            .OrderByDescending(c => c.Reward)
            .ToList();
        var best = choices.FirstOrDefault();
        if (best.Dest is null || best.Reward <= 0)
        {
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
        captain.Speak($"Курс на {best.Dest.DisplayName.Value}: заданий {best.Missions.Count} на {best.Reward} мк.", identifier: "ntcslogistics.route".ToIdentifier(), minDurationBetweenSimilar: 10);
        return $"капитан, маршрут: {best.Dest.DisplayName.Value} — {string.Join("; ", best.Missions.Select(m => $"{m.Name.Value} {m.GetReward(sub)} мк"))} (другие: {(others.Length > 0 ? others : "нет")})";
    }

    internal static string Describe()
    {
        var captain = Bot();
        if (captain is null) return "в экипаже нет бота-капитана (капитан — игрок, всё решает он)";
        var stop = docked >= 0 && Outpost.Docked() ? $", на стоянке {(int)docked} с из {(int)StopSeconds}" : "";
        return $"капитан {captain.Name}{stop}; банк {GameMain.GameSession?.Campaign?.Bank.Balance ?? 0} мк, запас {Budget.BankReserve}";
    }
}
