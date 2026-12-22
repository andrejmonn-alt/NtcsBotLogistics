using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Raised and full readiness («Повышенная», «Полная»): every bot of our crew puts on a diving suit and keeps it on. The game's bots
/// take a suit off by themselves as soon as their room is dry, so while the alert lasts that is stopped (a patch on the game's
/// HumanAIController.UnequipUnnecessaryItems); back at «Боевая» or «Отбой» they take the suits off as usual.
/// Not interrupted for it: whoever is treating a patient or operating.
/// </summary>
internal static class Suits
{
    private static Harmony? harmony;
    internal static string Status { get; private set; } = "не подключено";
    private static float timer;

    internal static bool Active => Readiness.Current >= Readiness.Grade.Повышенная && Logistics.RunsAi;

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.suits");
            var target = AccessTools.Method(typeof(HumanAIController), "UnequipUnnecessaryItems");
            if (target is null) { Status = "метод игры не найден — боты будут снимать скафандры сами"; return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Suits), nameof(KeepGear)));
            Status = "скафандры держатся при тревоге";
        }
        catch (Exception ex)
        {
            Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* the game is closing */ }
    }

    // While the alert lasts, our bots keep what they wear (the suit above all).
    private static bool KeepGear(HumanAIController __instance) => !(Active && __instance.Character is { } c && c.IsOurCrew());

    private static readonly Dictionary<ushort, double> tried = new();
    private static readonly HashSet<ushort> missing = new();

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if (!Active) { tried.Clear(); missing.Clear(); }
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 5;
        if (!Active || Submarine.MainSub is not { } sub) return;
        var dressing = new List<string>();
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList)
        {
            if (!c.IsBot || c.IsDead || c.IsIncapacitated || !c.IsHuman || !c.IsOurCrew() || c.Inventory is null) continue;
            if (c.Submarine is not { } where || (where != sub && !sub.IsConnectedTo(where))) continue;
            if (c.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) is not null) continue;
            if (c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (manager.Objectives.Any(o => o is AIObjectiveFindDivingGear)) continue;
            // Treating or operating: the patient first, the suit after.
            if (manager.CurrentObjective is NtcsBotAi.TreatPatientObjective) continue;
            // Sent for a suit not long ago and still without one: there is none to find — try again in a minute, not every 5 s
            // (the same man was sent over and over, and the log said so each time).
            if (tried.TryGetValue(c.ID, out var at) && now - at < 60) continue;
            var again = tried.ContainsKey(c.ID);
            tried[c.ID] = now;
            manager.AddObjective(new AIObjectiveFindDivingGear(c, needsDivingSuit: true, manager));
            if (again) { if (missing.Add(c.ID)) print($"готовность: {c.Name} не нашёл скафандр — на борту, видимо, лишних нет", Color.Orange); }
            else dressing.Add(c.Name);
        }
        if (dressing.Count > 0) print($"готовность: надевают скафандры — {string.Join(", ", dressing)}", null);
    }
}
