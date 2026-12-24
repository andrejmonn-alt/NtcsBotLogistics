using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Raised and full readiness («Повышенная», «Полная»): bots of our crew put on diving suits — as many as there are free suits, by trade
/// (at «Повышенная» the mechanics and engineers only) — and keep them on. The game's bots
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

    /// <summary>
    /// Who gets a suit first: those who work at the breaches and the machines, then the guards; the medics last (they carry and
    /// treat, a suit slows them). The rest of the crew keeps its post.
    /// </summary>
    private static int Rank(Character c) =>
        c.HasJob("mechanic") ? 0 : c.HasJob("engineer") ? 1 : c.HasJob("securityofficer") ? 2 : c.HasJob("assistant") ? 3 : c.HasJob("captain") ? 4 : 5;

    /// <summary>A free heavy suit aboard: not worn, not in anyone's pockets, not broken.</summary>
    private static int FreeSuits(Submarine sub) => Item.ItemList.Count(i => !i.Removed && i.Condition > 0 && i.HasTag(Tags.HeavyDivingGear)
        && i.Submarine is { } s && (s == sub || sub.IsConnectedTo(s)) && i.GetRootInventoryOwner() is not Character);

    /// <summary>
    /// Doing something that must not be dropped for a suit: in a fight, at a gun or another station, carrying or treating someone,
    /// on a ladder (a bot turning back on a ladder jams the shaft for everyone behind him).
    /// </summary>
    private static bool Occupied(Character c, HumanAIController ai) =>
        ai.ObjectiveManager.CurrentObjective is NtcsBotAi.TreatPatientObjective or NtcsBotAi.MedicRescueAllObjective or AIObjectiveCombat or AIObjectiveOperateItem or DragObjective
        || c.SelectedCharacter is not null || c.SelectedItem is not null || c.IsClimbing;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if (!Active) { tried.Clear(); missing.Clear(); }
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 5;
        if (!Active || Submarine.MainSub is not { } sub) return;
        var now = Timing.TotalTime;
        // 22:27 (Legat-3): a crawler at 67 m and all twenty went for suits at once — the lockers have far fewer: eleven came back
        // empty-handed, jammed the ladder shafts on the way and left the guns, the pumps and the wounded. Now: as many as there are
        // free suits, by trade; at «Повышенная» (a contact, no breach) only the mechanics, the engineers and whoever stands in water.
        var full = Readiness.Current >= Readiness.Grade.Полная;
        var free = FreeSuits(sub) - Character.CharacterList.Count(c => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is AIObjectiveFindDivingGear));
        if (free <= 0) return;
        var dressing = new List<string>();
        var candidates = Character.CharacterList
            .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsHuman && c.IsOurCrew() && c.Inventory is not null
                && c.Submarine is { } where && (where == sub || sub.IsConnectedTo(where))
                && c.Inventory.FindEquippedItemByTag(Tags.HeavyDivingGear) is null
                && (full || c.HasJob("mechanic") || c.HasJob("engineer") || c.CurrentHull is { WaterPercentage: > 30 }))
            .OrderBy(c => c.CurrentHull is { WaterPercentage: > 30 } ? -1 : Rank(c)).ToList();
        foreach (var c in candidates)
        {
            if (free <= 0) break;
            if (c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (manager.Objectives.Any(o => o is AIObjectiveFindDivingGear)) continue;
            if (Occupied(c, ai)) continue;
            // A medic is not sent for a suit while his room is dry: the suit run outranked the urgent care (65) again and again —
            // "outranked: busy with FindDivingGear" fifteen times, both doctors, 12:48–12:56 (round 7). In water he takes one; and the
            // game's own walk gives him one when the way leads through water.
            if (NtcsBotAi.DutyReader.IsMedic(c) && !c.InWater && (c.CurrentHull?.WaterPercentage ?? 100) < 20) continue;
            // Sent for a suit not long ago and still without one: someone took it first — again in a minute, not every 5 s.
            if (tried.TryGetValue(c.ID, out var at) && now - at < 60) continue;
            var again = tried.ContainsKey(c.ID);
            tried[c.ID] = now;
            // With its own priority: the game gives a diving-gear objective added on its own a base priority of 0, below every
            // chore — "надевают скафандры" was printed and nobody went (round 6: full alert at 02:54:31, at 02:55:11 twelve died in
            // the water without a suit, the medic still taking blood samples). 78: above the posts, chores and the steam weld, below
            // leaving a steam room, the storm and the game's own emergencies.
            manager.AddObjective(new AIObjectiveFindDivingGear(c, needsDivingSuit: true, manager) { BasePriority = 78 });
            free--;
            if (again) { if (missing.Add(c.ID)) print($"готовность: {c.Name} не дошёл до скафандра — пробую снова", Color.Orange); }
            else dressing.Add(c.Name);
        }
        if (dressing.Count > 0) print($"готовность: надевают скафандры ({(full ? "полная" : "повышенная — механики и инженеры")}) — {string.Join(", ", dressing)}", null);
    }
}
