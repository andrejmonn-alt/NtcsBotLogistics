using Barotrauma;

namespace NtcsBotAi;

/// <summary>
/// Full physics for whoever drags or performs CPR far from players. The game turns on simplified physics based on the distance to
/// the nearest player (no ragdoll: it neither drags nor animates CPR), with limits in the character's own parameters.
/// While the treatment needs it, that rescuer's limits go to infinity; afterwards they return to the original value.
/// </summary>
internal static class FullPhysics
{
    private static readonly Dictionary<ushort, (Character Character, float Indoors, float Outdoors)> Held = new();

    internal static void Hold(Character character)
    {
        if (Held.ContainsKey(character.ID)) return;
        Held[character.ID] = (character, character.Params.SimplePhysicsDistanceIndoors, character.Params.SimplePhysicsDistanceOutdoors);
        character.Params.SimplePhysicsDistanceIndoors = float.MaxValue;
        character.Params.SimplePhysicsDistanceOutdoors = float.MaxValue;
    }

    internal static void Release(Character character)
    {
        if (!Held.Remove(character.ID, out var original)) return;
        character.Params.SimplePhysicsDistanceIndoors = original.Indoors;
        character.Params.SimplePhysicsDistanceOutdoors = original.Outdoors;
    }

    /// <summary>New round or unload: gives the limits back (IDs repeat between rounds).</summary>
    internal static void ReleaseAll()
    {
        foreach (var (character, indoors, outdoors) in Held.Values)
        {
            if (character.Removed) continue;
            character.Params.SimplePhysicsDistanceIndoors = indoors;
            character.Params.SimplePhysicsDistanceOutdoors = outdoors;
        }
        Held.Clear();
    }
}
