namespace NtcsBotAi.Core;

/// <summary>Strength of an affliction at a body site, as the game reports it (0 to 100 for most afflictions).</summary>
public readonly record struct AfflictionReading(string Id, BodySite Site, float Strength);
