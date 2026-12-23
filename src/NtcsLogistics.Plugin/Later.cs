using Barotrauma;

namespace NtcsLogistics;

/// <summary>
/// A delayed action through the game's coroutines, remembered so the mod can cancel it when it unloads. An action still waiting
/// in the game's list keeps the mod's code alive (the plugin then cannot unload) and would run after the mod is gone.
/// </summary>
internal static class Later
{
    private static readonly List<CoroutineHandle> pending = new();

    internal static void Invoke(Action action, float delay)
    {
        lock (pending)
        {
            pending.RemoveAll(h => !CoroutineManager.IsCoroutineRunning(h));
            pending.Add(CoroutineManager.Invoke(action, delay));
        }
    }

    /// <summary>Cancels every action still waiting (unload).</summary>
    internal static void StopAll()
    {
        lock (pending)
        {
            foreach (var handle in pending)
            {
                try { CoroutineManager.StopCoroutines(handle); }
                catch { /* closing */ }
            }
            pending.Clear();
        }
    }
}
