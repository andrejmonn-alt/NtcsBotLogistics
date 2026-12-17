using Barotrauma;

namespace NtcsLogistics;

/// <summary>Neurotrauma blood types (afflictions o_negative … ab_positive) and what the medic has found out about the crew.</summary>
internal static class Blood
{
    private static readonly (string Affliction, string Label)[] Types =
    [
        ("o_negative", "O−"), ("o_positive", "O+"), ("a_negative", "A−"), ("a_positive", "A+"),
        ("b_negative", "B−"), ("b_positive", "B+"), ("ab_negative", "AB−"), ("ab_positive", "AB+"),
    ];

    /// <summary>Blood type afflictions exist only with Neurotrauma.</summary>
    internal static bool GameHasBloodTypes => AfflictionPrefab.Prefabs.ContainsKey("o_negative".ToIdentifier());

    /// <summary>Tested crew: character name → blood type affliction. Kept while the game runs.</summary>
    internal static readonly Dictionary<string, string> Known = new();

    internal static string? TypeOf(Character character) =>
        Types.Select(t => t.Affliction).FirstOrDefault(a => character.CharacterHealth.GetAffliction(a) is { Strength: > 0 });

    internal static string Label(string affliction) => Types.FirstOrDefault(t => t.Affliction == affliction).Label ?? affliction;

    internal static bool IsKnown(Character character) => Known.ContainsKey(character.Name);

    internal static bool IsUniversalDonor(Character character) => Known.TryGetValue(character.Name, out var type) && type == "o_negative";

    /// <summary>Adds an affliction to the whole body (bloodloss and the like).</summary>
    internal static void AddAffliction(Character target, string identifier, float strength, Character source)
    {
        if (!AfflictionPrefab.Prefabs.TryGet(identifier.ToIdentifier(), out var prefab)) return;
        target.CharacterHealth.ApplyAffliction(null, prefab.Instantiate(strength, source));
    }

    internal static float Strength(Character target, string identifier) =>
        target.CharacterHealth.GetAfflictionStrengthByIdentifier(identifier.ToIdentifier());
}
