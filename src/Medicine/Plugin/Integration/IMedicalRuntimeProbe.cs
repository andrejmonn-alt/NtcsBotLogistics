namespace NtcsBotAi;

/// <summary>
/// What is known about the medical mod at runtime, by reading only (02 §6.2). Each profile has its own probe.
/// When reading is not reliable, the probe stays in heuristic mode and the selector works in restricted mode.
/// </summary>
internal interface IMedicalRuntimeProbe
{
    /// <summary><see cref="ProbeModes.Reflection"/> or <see cref="ProbeModes.Heuristic"/>.</summary>
    string Mode { get; }

    /// <summary>True only in reflection mode and with the mod's physiological processing confirmed as on.</summary>
    bool ProcessingKnown { get; }

    /// <summary>The mod's setting for the base game's skill check; <c>null</c> when unknown.</summary>
    bool? VanillaSkillCheck { get; }

    /// <summary>The mod's update interval in seconds; the mod's default when it cannot be read.</summary>
    float UpdateIntervalSeconds { get; }

    /// <summary>Lines for <c>ntcsbotai status</c>.</summary>
    IReadOnlyList<string> DiagnosticLines();

    /// <summary>In heuristic mode, looks for the mod again: it may have loaded after the plugin.</summary>
    void RetryIfHeuristic();

    /// <summary>Looks for the mod again in any mode: at round start it may have been reloaded into a new assembly.</summary>
    void Rediscover();
}

/// <summary>Values of <see cref="IMedicalRuntimeProbe.Mode"/>.</summary>
internal static class ProbeModes
{
    internal const string Reflection = "reflection";
    internal const string Heuristic = "heuristic";
}
