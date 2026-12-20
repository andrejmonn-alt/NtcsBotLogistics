using Barotrauma;
using System.Collections;
using System.Reflection;

namespace NtcsBotAi;

/// <summary>
/// Read-only probe of Neurotrauma CS (ADR-0011). Reads NT's configuration by reflection
/// (<c>Neurotrauma.NTConfig.Entries</c>) and checks the shape of the human registry (<c>Neurotrauma.NTHuman.NTHumans</c>).
/// Any failure leaves the probe in heuristic mode, with the reason; it never throws.
/// </summary>
internal sealed class NtProbe : IMedicalRuntimeProbe
{
    /// <summary>NT default: <c>NT_UpdateInterval_High</c> = 120 ticks.</summary>
    private const float DefaultIntervalSeconds = 2f;

    private const double TicksPerSecond = 60;

    private const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;

    private FieldInfo? entriesField;
    private FieldInfo? entryValueField;
    private string heuristicReason = "has not looked for Neurotrauma yet";

    internal static NtProbe Create()
    {
        var probe = new NtProbe();
        probe.Discover();
        return probe;
    }

    public string Mode => entriesField is null ? ProbeModes.Heuristic : ProbeModes.Reflection;

    /// <summary><c>NT_Calculations</c>: NT's physiological processing is on.</summary>
    public bool? CalculationsEnabled => Read("NT_Calculations") as bool?;

    public bool ProcessingKnown => Mode == ProbeModes.Reflection && CalculationsEnabled == true;

    public bool? VanillaSkillCheck => Read("NT_vanillaSkillCheck") as bool?;

    public float UpdateIntervalSeconds
    {
        get
        {
            var ticks = Math.Round(Read("NT_UpdateInterval_High") switch
            {
                float f => f,
                double d => d,
                int i => i,
                _ => double.NaN,
            });
            return double.IsFinite(ticks) && ticks > 0 ? (float)(ticks / TicksPerSecond) : DefaultIntervalSeconds;
        }
    }

    public IReadOnlyList<string> DiagnosticLines() => Mode == ProbeModes.Heuristic
        ? [$"probe: {ProbeModes.Heuristic} ({heuristicReason})"]
        :
        [
            $"probe: {ProbeModes.Reflection}",
            $"NT_Calculations: {Show(CalculationsEnabled)}",
            $"NT_vanillaSkillCheck: {Show(VanillaSkillCheck)}",
            $"NT interval: {UpdateIntervalSeconds:0.##} s",
        ];

    /// <summary>Round start: looks again even in reflection mode, since NT may have been reloaded into a new assembly.</summary>
    public void Rediscover()
    {
        var before = Mode;
        Discover();
        if (Mode != before) Log.Info("probe", $"probe mode: {Mode}");
    }

    public void RetryIfHeuristic()
    {
        if (Mode == ProbeModes.Reflection) return;
        Discover();
        if (Mode == ProbeModes.Reflection) Log.Info("probe", "Neurotrauma found: probe in reflection mode");
    }

    private void Discover()
    {
        entriesField = null;
        entryValueField = null;
        try
        {
            // The most recent wins: LuaCs may reload NT into a new assembly.
            Assembly? nt = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetType("Neurotrauma.NTConfig") is not null && assembly.GetType("Neurotrauma.NTHuman") is not null)
                    nt = assembly;
            if (nt is null)
            {
                heuristicReason = "Neurotrauma C# has not loaded yet";
                return;
            }

            // NTHumans keyed by our Character proves NT uses the same game types.
            var humans = nt.GetType("Neurotrauma.NTHuman")!.GetField("NTHumans", PublicStatic)?.FieldType;
            if (humans is not { IsGenericType: true } || humans.GetGenericArguments()[0] != typeof(Character))
            {
                heuristicReason = "NTHuman.NTHumans has an unexpected shape";
                return;
            }

            var entries = nt.GetType("Neurotrauma.NTConfig")!.GetField("Entries", PublicStatic);
            var value = nt.GetType("Neurotrauma.ConfigEntry")?.GetField("Value", BindingFlags.Public | BindingFlags.Instance);
            if (entries?.GetValue(null) is not IDictionary || value is null)
            {
                heuristicReason = "NTConfig.Entries has an unexpected shape";
                return;
            }

            entriesField = entries;
            entryValueField = value;
        }
        catch (Exception ex)
        {
            // Expected if NT changes: the probe falls back to heuristic with the reason visible in the status (ADR-0011).
            heuristicReason = $"{ex.GetType().Name}: {ex.Message}";
            entriesField = null;
            entryValueField = null;
        }
    }

    /// <summary>Value of entry <paramref name="key"/> of NT's configuration; <c>null</c> if absent or unreadable.</summary>
    private object? Read(string key) =>
        entriesField?.GetValue(null) is IDictionary entries && entries.Contains(key) && entries[key] is { } entry
            ? entryValueField?.GetValue(entry)
            : null;

    private static string Show(bool? value) => value?.ToString() ?? "unknown";
}
