using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Bot job: take units of one raw material (poppy, ore, scrap…) from the crew's stock to the deconstructor, one at a time,
/// using the game's own "deconstruct item" behaviour. The products stay in the deconstructor's output, where the census counts them
/// and the next fabrication job picks them up.
/// </summary>
internal sealed class SalvageObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics salvage".ToIdentifier();
    protected override bool RequireOneHandAvailable => true;

    internal SalvageJob Job { get; }

    private readonly Action<string> report;
    private int started;
    private Item? current;
    private float waited;
    private AIObjectiveDeconstructItem? deconstructObjective;

    internal SalvageObjective(Character character, AIObjectiveManager manager, SalvageJob job, Action<string> report)
        : base(character, manager, priorityModifier: 1)
    {
        Job = job;
        this.report = report;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.JobPriority;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;

        // The unit we put in is still being taken apart: wait, so the next one does not pile up (or time out on a dead machine).
        if (current is { Removed: false })
        {
            if (current.Container?.GetComponent<Deconstructor>() is { HasPower: false })
            {
                Fail("у деконструктора нет питания");
                return;
            }
            waited += deltaTime;
            if (waited > 120) Fail("деконструктор не разбирает уже 2 минуты");
            return;
        }

        if (started >= Job.Count)
        {
            report($"{character.Name}: разобрал {Census.DisplayName(Job.Source.InputId)} ×{started}");
            IsCompleted = true;
            return;
        }

        var unit = Census.FindOwnUnits([Job.Source.InputId], character)
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
        if (unit is null)
        {
            if (started > 0) { IsCompleted = true; return; }
            Fail($"нет {Census.DisplayName(Job.Source.InputId)}");
            return;
        }

        // The game's deconstruct behaviour gives up silently when no deconstructor takes the item: say why first.
        if (DeconstructorProblem(unit) is { } problem)
        {
            Fail(problem);
            return;
        }

        if (started == 0)
            character.Speak($"Разбираю: {Census.DisplayName(Job.Source.InputId)} ×{Job.Count}", identifier: "ntcslogistics.salvage".ToIdentifier(), minDurationBetweenSimilar: 30);

        TryAddSubObjective(ref deconstructObjective,
            constructor: () => new AIObjectiveDeconstructItem(unit, character, objectiveManager),
            onCompleted: () =>
            {
                started++;
                current = unit;
                waited = 0;
                RemoveSubObjective(ref deconstructObjective);
            },
            onAbandon: () => Fail("не смог отнести в деконструктор"));
    }

    /// <summary>Inputs whose deconstruction failed this round: not tried again until the next round, so it does not repeat every 15 s.</summary>
    internal static readonly HashSet<string> FailedInputs = new(StringComparer.OrdinalIgnoreCase);

    private void Fail(string why)
    {
        if (Abandon) return;
        report($"{character.Name}: бросил разбор {Census.DisplayName(Job.Source.InputId)} — {why}");
        FailedInputs.Add(Job.Source.InputId);
        Abandon = true;
    }

    /// <summary>
    /// The same checks the game makes when it looks for a deconstructor (friendly sub, room in the input, access), with the reason
    /// when none passes. Null when one can take the item.
    /// </summary>
    private string? DeconstructorProblem(Item unit)
    {
        var reasons = new List<string>();
        foreach (var item in Item.ItemList)
        {
            if (item.GetComponent<Deconstructor>() is not { } deconstructor || item.Submarine is null) continue;
            if (!character.IsOnFriendlyTeam(item.Submarine.TeamID)) continue;
            if (item.IgnoreByAI(character)) { reasons.Add("деконструктор помечен «игнорировать»"); continue; }
            if (!deconstructor.HasPower) { reasons.Add("у деконструктора нет питания"); continue; }
            if (!item.HasAccess(character)) { reasons.Add("нет доступа к деконструктору (ID-карта)"); continue; }
            if (deconstructor.InputContainer is not { } input) continue;
            if (!input.Inventory.CanBePut(unit))
            {
                var inside = input.Inventory.AllItems.Select(i => i.Name).Distinct().Take(3).ToList();
                reasons.Add(inside.Count > 0 ? $"вход деконструктора занят: {string.Join(", ", inside)}" : "в деконструктор не кладётся");
                continue;
            }
            return null;
        }
        return reasons.Count > 0 ? string.Join("; ", reasons.Distinct()) : "деконструктора нет";
    }

    public override void Reset()
    {
        base.Reset();
        deconstructObjective = null;
    }
}
