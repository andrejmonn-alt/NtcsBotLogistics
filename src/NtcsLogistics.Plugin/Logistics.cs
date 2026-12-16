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
    private const float Interval = 15;
    private const string MedicJob = "medicaldoctor";

    private readonly Action<string, Color?> print;
    private float timer = Interval;

    internal Logistics(Action<string, Color?> print) => this.print = print;

    internal bool Enabled { get; set; } = true;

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
        var lines = StockReport.Build(MedicalNorms.Default, stock);
        if (lines.All(l => l.Missing == 0)) return (false, "запасы в норме, крафтить нечего");

        var plans = new Planner(GameRecipes.Load(), salvage: GameSalvage.Load()).PlanShortages(lines, stock);
        var busyOutputs = medics.SelectMany(Jobs).Select(j => j.Job.Recipe.OutputId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var notes = new List<string>();
        foreach (var medic in medics)
        {
            if (medic.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (Jobs(medic).FirstOrDefault() is { } running)
            {
                notes.Add($"{medic.Name} уже делает {Census.DisplayName(running.Job.Recipe.OutputId)}");
                continue;
            }
            if (manager.CurrentObjective is not (null or AIObjectiveIdle))
            {
                notes.Add($"{medic.Name} занят ({manager.CurrentObjective.DebugTag})");
                continue;
            }

            var job = CraftJobs.FirstReady(
                plans.Where(p => !busyOutputs.Contains(p.ItemId)), stock,
                recipe => FindFabricator(recipe, medic) is not null);
            if (job is null)
            {
                notes.Add("нечего начать: нет сырья на борту или свободного фабрикатора с питанием");
                break;
            }

            var fabricator = FindFabricator(job.Recipe, medic)!;
            if (FindGameRecipe(job.Recipe, fabricator) is not { } gameRecipe)
            {
                notes.Add($"не нашёл рецепт {Census.DisplayName(job.Recipe.OutputId)} в игре");
                continue;
            }

            manager.AddObjective(new FabricateObjective(medic, manager, job, fabricator, gameRecipe, m => print(m, Color.LightBlue)));
            return (true, $"{medic.Name}: иду делать {Census.DisplayName(job.Recipe.OutputId)} ×{job.Produced} в {fabricator.Item.Name}");
        }
        return (false, string.Join("; ", notes));
    }

    /// <summary>Removes our jobs from every medic. Returns how many were stopped.</summary>
    internal int StopAll()
    {
        var stopped = 0;
        foreach (var character in Character.CharacterList)
        {
            if (character.AIController is HumanAIController ai)
                stopped += ai.ObjectiveManager.Objectives.RemoveAll(o => o is FabricateObjective);
        }
        return stopped;
    }

    private static IEnumerable<FabricateObjective> Jobs(Character character) =>
        character.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<FabricateObjective>().Where(o => !o.Abandon && !o.IsCompleted)
            : Enumerable.Empty<FabricateObjective>();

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
