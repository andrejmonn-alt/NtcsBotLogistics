namespace NtcsBotAi.Core;

/// <summary>A condition found at a body site, with a threat from 0 (absent) to 1.</summary>
public sealed record Finding(string ConditionId, Tier Tier, BodySite Site, float Threat);
