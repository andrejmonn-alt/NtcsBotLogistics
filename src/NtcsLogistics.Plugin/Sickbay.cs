using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The wounded walk to the medbay themselves (by the medical service's rules): a bot of our crew with a light injury goes when he has
/// nothing else to do; with a serious one he goes at once, whatever he was doing (but emergencies). On the way he says what hurts, in
/// his own words. In the medbay he waits for the medic until he is fine (at most 4 minutes).
/// </summary>
internal static class Sickbay
{
    private const float Interval = 5;
    private static float timer;
    /// <summary>After a visit, no new one for 3 minutes (so nobody shuttles back and forth over a scratch).</summary>
    private static readonly Dictionary<Character, double> lastVisit = new();

    internal enum Severity { None, Light, Serious }

    internal static Severity Assess(Character c)
    {
        var findings = Diagnosis.Findings(c);
        if (findings.Count == 0) return Severity.None;
        var vitality = c.MaxVitality > 0 ? c.Vitality / c.MaxVitality : 1;
        var bleeding = findings.Where(a => a.Prefab.Identifier.Value.Contains("bleeding")).Sum(a => a.Strength);
        return findings[0].Strength >= 40 || bleeding >= 15 || vitality < 0.6f || findings.Count >= 4 ? Severity.Serious : Severity.Light;
    }

    /// <summary>What hurts, as a sailor would say it.</summary>
    internal static string Complaint(Character c)
    {
        var ids = Diagnosis.Findings(c).Select(a => a.Prefab.Identifier.Value.ToLowerInvariant()).ToList();
        bool Has(params string[] parts) => ids.Any(id => parts.Any(id.Contains));
        if (Has("gunshot")) return "Меня подстрелили.";
        if (Has("bleeding")) return "Кровь идёт, не останавливается.";
        if (Has("fracture")) return "Кажется, кость сломана.";
        if (Has("dislocation")) return "Сустав вывихнул, рука не слушается.";
        if (Has("bite")) return "Меня покусали.";
        if (Has("laceration")) return "Порезался сильно.";
        if (Has("burn")) return "Обжёгся.";
        if (Has("concussion", "neurotrauma", "headache")) return "Голова кружится, в глазах темно.";
        if (Has("pain")) return "Болит, сил нет.";
        if (Has("radiation")) return "Мутит, похоже, облучился.";
        if (Has("hypoxemia", "oxygenlow", "suffocation")) return "Дышать тяжело.";
        if (Has("explosion", "blunt", "damage")) return "Зашибся, всё ноет.";
        return "Что-то мне нехорошо.";
    }

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew()
                     && !c.HasJob("medicaldoctor") && c.Submarine == sub))
        {
            if (c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (manager.Objectives.Any(o => o is SickbayObjective)) continue;
            if (lastVisit.TryGetValue(c, out var last) && now - last < 180) continue;
            var severity = Assess(c);
            if (severity == Severity.None) continue;
            // Light: only with nothing to do. Serious: at once (the objective's own priority still yields to emergencies).
            if (severity == Severity.Light && manager.CurrentObjective is not (null or AIObjectiveIdle)) continue;
            if (Logistics.FindMedbay(c) is not { } medbay || c.CurrentHull == medbay) continue;
            lastVisit[c] = now;
            manager.AddObjective(new SickbayObjective(c, manager, medbay, severity));
            c.Report($"{Complaint(c)} {(severity == Severity.Serious ? "Иду в медблок, срочно." : "Загляну в медблок, пока есть минута.")}",
                channel: Channel.Medic, identifier: $"ntcslogistics.sickbay.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
        }
        lastVisit.Keys.Where(k => k.Removed).ToList().ForEach(k => lastVisit.Remove(k));
    }
}

/// <summary>Walks to the medbay and waits there until fine (4 minutes at most).</summary>
internal sealed class SickbayObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics sickbay".ToIdentifier();

    private readonly Hull medbay;
    private readonly Sickbay.Severity severity;
    private AIObjectiveGoTo? walk;
    private float elapsed;

    internal SickbayObjective(Character character, AIObjectiveManager manager, Hull medbay, Sickbay.Severity severity)
        : base(character, manager, priorityModifier: 1)
    {
        this.medbay = medbay;
        this.severity = severity;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Serious: above orders and chores, below the game's emergencies (fire, flooding, combat — 80 and up). Light: just above idling.
        Priority = Abandon || IsCompleted ? 0 : severity == Sickbay.Severity.Serious ? 72 : 22;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (Sickbay.Assess(character) == Sickbay.Severity.None || elapsed > 240) { IsCompleted = true; return; }
        if (subObjectives.Any()) return;
        if (character.CurrentHull == medbay) return;   // waits for the medic
        TryAddSubObjective(ref walk,
            constructor: () => new AIObjectiveGoTo(medbay, character, objectiveManager) { CloseEnough = 150 },
            onCompleted: () => RemoveSubObjective(ref walk),
            onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
