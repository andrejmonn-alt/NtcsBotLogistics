namespace NtcsLogistics.Core;

/// <summary>Turns a supply plan into short console lines (Russian). Item names come from the caller, in the player's language.</summary>
public static class PlanText
{
    public static string StationName(Station station) => station switch
    {
        Station.MedicalFabricator => "медфабрикаторе",
        _ => "фабрикаторе",
    };

    /// <summary>Header line of a plan, e.g. "Бинт -6: можно сделать" / "Бинт -6: не хватает сырья".</summary>
    public static string Header(SupplyPlan plan, Func<string, string> name) =>
        $"{name(plan.ItemId)} -{plan.Wanted}: " + (plan.Steps.Count == 0 ? "уже есть" : plan.Complete ? "можно сделать" : "не хватает сырья");

    /// <summary>One line per step, in the order they must be done.</summary>
    public static IEnumerable<string> Steps(SupplyPlan plan, Func<string, string> name)
    {
        foreach (var step in plan.Steps)
        {
            switch (step)
            {
                case CraftStep craft:
                    var inputs = string.Join(", ", craft.Recipe.Ingredients.Select(i => $"{name(i.ItemId)} ×{i.Amount * craft.Runs}"));
                    yield return $"сделать в {StationName(craft.Recipe.Station)}: {name(craft.Recipe.OutputId)} ×{craft.Produced} ({craft.Runs} раз) из: {inputs}";
                    break;
                case SalvageStep salvage:
                    yield return $"разобрать в деконструкторе: {name(salvage.Source.InputId)} ×{salvage.Count} → {name(salvage.ForItemId)} ≈{salvage.Expected}";
                    break;
                case MissingStep missing:
                    yield return $"нет и не из чего сделать: {name(missing.ItemId)} ×{missing.Amount} — купить или найти";
                    break;
            }
        }
    }
}
