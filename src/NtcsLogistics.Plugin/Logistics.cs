using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// The automatic part: every few seconds, gives an idle crew medic bot the first fabrication job it can start
/// (ingredients on board, a powered fabricator of the right kind). Runs only where the game runs the bots' AI:
/// single player, or the server in multiplayer.
/// </summary>
internal sealed class Logistics
{
    private const float Interval = 15;
    private const string MedicJob = "medicaldoctor";

    private readonly Action<string, Color?> print;
    private float timer = Interval;

    internal Logistics(Action<string, Color?> print) => this.print = print;

    internal bool Enabled { get; set; } = true;

    /// <summary>Trading and blood donation happen once per stop at an outpost (= once per round).</summary>
    private bool tradedThisRound, donatedThisRound;

    internal void OnRoundStarted()
    {
        tradedThisRound = false;
        donatedThisRound = false;
        MedicChore.GivenUp.Clear();
        MedicChore.Bagged.RemoveWhere(c => c.Removed);
        timer = Interval;
    }

    /// <summary>False on a multiplayer client: there the server moves the bots.</summary>
    internal static bool RunsAi => GameMain.NetworkMember is not { IsClient: true };

    internal void Update(float deltaTime)
    {
        if (!Enabled || !RunsAi) return;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        var result = Tick();
        if (result.Assigned) print(result.Message, Color.LightGreen);
    }

    internal (bool Assigned, string Message) Tick()
    {
        if (Submarine.MainSub is null) return (false, "нет подлодки: сначала начни раунд");

        var medics = Character.CharacterList
            .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOnPlayerTeam && c.HasJob(MedicJob))
            .ToList();
        if (medics.Count == 0) return (false, "в экипаже нет бота-медика");

        var stock = Census.CountOwnSub();
        if (stock is null) return (false, "нет подлодки");
        var recipes = GameRecipes.Load();
        var salvage = GameSalvage.Load();
        var policy = GamePolicy.Load(recipes, salvage);
        var spare = policy.Spare(stock);
        var lines = StockReport.Build(policy.Norms, stock);
        var plans = new Planner(recipes, salvage: salvage).PlanShortages(lines, spare);
        var busyOutputs = medics.SelectMany(Jobs).Select(j => j.ForItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var notes = new List<string>();
        foreach (var medic in medics)
        {
            if (medic.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (Jobs(medic).FirstOrDefault() is { } running)
            {
                notes.Add($"{medic.Name} уже занят: {Census.DisplayName(running.ForItemId)}");
                continue;
            }
            if (manager.CurrentObjective is not (null or AIObjectiveIdle))
            {
                notes.Add($"{medic.Name} занят ({manager.CurrentObjective.DebugTag})");
                continue;
            }

            if (Chore(medic, manager, stock, policy, plans) is { } chore) return (true, chore);

            // While a deconstructor works its products are not out yet: planning more salvage now would take apart too much.
            var canSalvage = !Census.DeconstructorBusy() && Census.HasDeconstructor(medic);
            bool StationFree(Recipe recipe) => FindFabricator(recipe, medic) is not null;

            // First the minimums; when none can be reached now, use up loot and semi-finished goods.
            var job = BotJobs.FirstReady(plans.Where(p => !busyOutputs.Contains(p.ItemId)), spare, StationFree, canSalvage)
                ?? SurplusJobs.Next(policy, recipes, salvage, stock, r => !busyOutputs.Contains(r.OutputId) && StationFree(r), canSalvage);
            switch (job)
            {
                case null:
                    notes.Add("нечего начать: минимумы не из чего добрать, излишков нет (или нет свободного фабрикатора с питанием / деконструктора)");
                    return (false, string.Join("; ", notes));

                case SalvageJob salvageJob:
                    manager.AddObjective(new SalvageObjective(medic, manager, salvageJob, m => print(m, Color.LightBlue)));
                    return (true, $"{medic.Name}: иду разбирать {Census.DisplayName(salvageJob.Source.InputId)} ×{salvageJob.Count} (нужно: {Census.DisplayName(salvageJob.ForItemId)})");

                case CraftJob craft:
                    var fabricator = FindFabricator(craft.Recipe, medic)!;
                    if (FindGameRecipe(craft.Recipe, fabricator) is not { } gameRecipe)
                    {
                        notes.Add($"не нашёл рецепт {Census.DisplayName(craft.Recipe.OutputId)} в игре");
                        continue;
                    }
                    manager.AddObjective(new FabricateObjective(medic, manager, craft, fabricator, gameRecipe, m => print(m, Color.LightBlue)));
                    return (true, $"{medic.Name}: иду делать {Census.DisplayName(craft.Recipe.OutputId)} ×{craft.Produced} в {fabricator.Item.Name}");
            }
        }
        return (false, string.Join("; ", notes));
    }

    /// <summary>
    /// The medic's other chores, before crafting: bodies to the medical bay, trading and blood donation at an outpost,
    /// blood tests of the crew. Returns the console line when a chore was given, else null.
    /// </summary>
    private string? Chore(Character medic, AIObjectiveManager manager, Stock stock, StockPolicy policy, IReadOnlyList<SupplyPlan> plans)
    {
        void Report(string m) => print(m, Color.LightBlue);
        var taken = Character.CharacterList.SelectMany(TakenTargets).ToHashSet();
        taken.UnionWith(MedicChore.GivenUp);
        var sub = Submarine.MainSub!;

        // 1. The dead, to the medical bay, in a body bag.
        if (FindMedbay(medic) is { } medbay)
        {
            var bagAvailable = stock.Count("bodybag") > 0;
            var corpse = Character.CharacterList
                .Where(c => c.IsDead && c.IsHuman && !c.Removed && !taken.Contains(c) && c.SelectedBy is null
                    && c.Submarine is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where))
                    && CorpseObjective.NeedsCare(c, medbay, bagAvailable))
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, medic.WorldPosition))
                .FirstOrDefault();
            if (corpse is not null)
            {
                manager.AddObjective(new CorpseObjective(medic, manager, corpse, medbay, Report));
                return $"{medic.Name}: несу тело {corpse.Name} в медотсек";
            }
        }

        // 2. At an outpost: sell the surplus, buy what cannot be made (by phone), once per stop.
        if (!tradedThisRound && Outpost.DockedCampaign() is { } campaign)
        {
            tradedThisRound = true;
            var sold = Outpost.SellExcess(campaign, policy, stock, medic);
            var bought = Outpost.BuyMissing(campaign, plans, medic, Trade.DefaultBudget);
            if (sold.Count > 0) print($"продано излишков: {Outpost.Format(sold)} — в банк +{sold.Sum(l => l.Total)} мк", Color.LightGreen);
            if (bought.Count > 0) print($"куплено по телефону: {Outpost.Format(bought)} — из банка −{bought.Sum(l => l.Total)} мк", Color.LightGreen);
            if (sold.Count + bought.Count > 0)
                medic.Speak("Заказ по телефону оформлен.", identifier: "ntcslogistics.trade".ToIdentifier(), minDurationBetweenSimilar: 60);
        }

        // 3. At an outpost: one blood pack from a universal donor (O−) for the blood bank, once per stop.
        var crew = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOnPlayerTeam && !c.Removed).ToList();
        if (!donatedThisRound && Outpost.Docked() && Blood.GameHasBloodTypes)
        {
            var donor = crew.FirstOrDefault(c => c != medic && !taken.Contains(c) && Blood.IsUniversalDonor(c) && BloodDonationObjective.CanDonate(c));
            if (donor is not null && stock.Count("emptybloodpack") > 0)
            {
                donatedThisRound = true;
                manager.AddObjective(new BloodDonationObjective(medic, manager, donor, Pay, Report));
                return $"{medic.Name}: беру кровь у {donor.Name} (O−) для банка крови";
            }
        }

        // 4. Blood types of the crew, once the analyzer is on board.
        if (Blood.GameHasBloodTypes && stock.Count("bloodanalyzer") > 0)
        {
            var patient = crew
                .Where(c => !Blood.IsKnown(c) && !taken.Contains(c))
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
                return $"{medic.Name}: иду определить группу крови у {patient.Name}";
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
                case MedicChore { Abandon: false } chore: yield return chore.Target; break;
            }
        }
    }

    /// <summary>
    /// The medical bay: a room whose name has "med" in it; else the room with the medical fabricator and the most medicine cabinets
    /// (the same room every time, wherever the medic stands). Custom subs often leave rooms unnamed.
    /// </summary>
    private static Hull? FindMedbay(Character medic)
    {
        var sub = Submarine.MainSub;
        if (sub is null) return null;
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

    /// <summary>Pays a donor the blood's price from the crew's bank. Only multiplayer players have wallets of their own.</summary>
    private void Pay(Character donor, int price)
    {
#if SERVER
        if (price <= 0 || GameMain.GameSession?.Campaign is not { } campaign) return;
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character == donor) is not { } client) return;
        if (!campaign.Bank.TryDeduct(price)) return;
        campaign.GetWallet(client).Give(price);
        print($"{donor.Name} получил(а) за кровь {price} мк из общего банка", Color.LightGreen);
#endif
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

    /// <summary>The nearest free, powered fabricator of the recipe's kind on the crew's own subs.</summary>
    private static Fabricator? FindFabricator(Recipe recipe, Character character)
    {
        var id = recipe.Station == Station.MedicalFabricator ? "medicalfabricator" : "fabricator";
        var sub = Submarine.MainSub;
        if (sub is null) return null;
        return Item.ItemList
            .Where(i => i.Prefab.Identifier.Value.Equals(id, StringComparison.OrdinalIgnoreCase)
                && i.Submarine is { Info.IsPlayer: true } where && sub.IsConnectedTo(where)
                && i.HasAccess(character) && !i.IgnoreByAI(character))
            .Select(i => i.GetComponent<Fabricator>())
            .Where(f => f is not null && f.HasPower && !f.IsActive)
            .OrderBy(f => Vector2.DistanceSquared(f!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
    }

    /// <summary>The game's recipe object behind our recipe: same product, made in this fabricator, same ingredients.</summary>
    private static FabricationRecipe? FindGameRecipe(Recipe recipe, Fabricator fabricator)
    {
        if (!ItemPrefab.Prefabs.TryGet(recipe.OutputId.ToIdentifier(), out var prefab)) return null;
        return prefab.FabricationRecipes.Values.FirstOrDefault(r =>
            !r.RequiresRecipe
            && (r.SuitableFabricatorIdentifiers.IsDefaultOrEmpty || r.SuitableFabricatorIdentifiers.Contains(fabricator.Item.Prefab.Identifier))
            && r.RequiredItems.Length == recipe.Ingredients.Count
            && recipe.Ingredients.All(ing => r.RequiredItems.Any(req => req.ItemPrefabs.Any(p => p.Identifier.Value.Equals(ing.ItemId, StringComparison.OrdinalIgnoreCase)))));
    }
}
