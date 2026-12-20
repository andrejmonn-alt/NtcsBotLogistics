using Barotrauma;
using Barotrauma.Plugins;

namespace NtcsBotAi;

/// <summary>
/// AI entry point (ADR-0002): the <c>rescue</c> order, given or autonomous, becomes the rescue objective of NTCS Bot AI Support.
/// Outside the conditions it returns <c>null</c>, and the game proceeds with its own objective.
/// </summary>
internal sealed class RescueFactory : IOrderObjectiveFactory
{
    private static readonly Identifier Rescue = "rescue".ToIdentifier();

    // The game queries the factories before its own switch: an exception here would propagate into its AI.
    public AIObjective? CreateObjectiveFromOrder(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier) =>
        Guard.Run<AIObjective?>("factory", () => Create(objectiveManager, order, character, priorityModifier), null);

    private static AIObjective? Create(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier)
    {
        // Only the composition decides (Enabled), not the settings: the objective stays on the bot and obeys the on/off switch immediately.
        if (order.Identifier != Rescue || !character.IsHuman || !Runtime.Enabled || Runtime.IsMultiplayerClient) return null;
        Runtime.FactoryHits++;
        Runtime.InjectedBots.Add(character.Name);
        return new MedicRescueAllObjective(character, objectiveManager, priorityModifier);
    }
}
