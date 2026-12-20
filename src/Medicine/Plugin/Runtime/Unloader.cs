using Barotrauma;

namespace NtcsBotAi;

/// <summary>Removes the objectives created by NtcsBotAi from the bots' AI, so the plugin unloads cleanly (NFR-09).</summary>
internal static class Unloader
{
    internal static void RemoveOurObjectives()
    {
        foreach (var character in Character.CharacterList.ToArray())
            if (character.AIController is HumanAIController ai)
                Guard.Run("unload", () => Remove(ai.ObjectiveManager));
    }

    private static bool Ours(AIObjective? objective) => objective?.GetType().Assembly == typeof(Unloader).Assembly;

    private static void Remove(AIObjectiveManager manager)
    {
        var removed = manager.Objectives.RemoveAll(Ours) > 0;
        removed |= manager.CurrentOrders.RemoveAll(order => Ours(order.Objective)) > 0;
        foreach (var (objective, handle) in manager.DelayedObjectives.ToArray())
        {
            if (!Ours(objective)) continue;
            CoroutineManager.StopCoroutines(handle);
            manager.DelayedObjectives.Remove(objective);
            removed = true;
        }

        // Recompute CurrentOrder and CurrentObjective, which may still point at our objectives.
        if (Ours(manager.ForcedOrder)) manager.ClearForcedOrder();
        else if (removed) manager.SortObjectives();
    }
}
