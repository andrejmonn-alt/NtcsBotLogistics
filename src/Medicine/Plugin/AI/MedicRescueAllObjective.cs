using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Rescue objective of NTCS Bot AI Support: picks patients and creates one <see cref="TreatPatientObjective"/> per patient.
/// Never calls the game's <c>IsValidTarget</c>, which Neurotrauma blocks (ADR-0002); the base game's safety checks
/// are redone here with the public API (02 §6.4).
/// </summary>
internal sealed class MedicRescueAllObjective : AIObjectiveRescueAll
{
    private readonly Func<float> priority;

    public MedicRescueAllObjective(Character character, AIObjectiveManager objectiveManager, float priorityModifier)
        : base(character, objectiveManager, priorityModifier) => priority = ComputePriority;

    protected override bool RequireReports => false;

    protected override float IgnoreListClearInterval => 10f;

    protected override bool ResetWhenClearingIgnoreList => false;

    /// <summary>The autonomous instance yields to the order instance of the same bot.</summary>
    internal bool IsCanonical =>
        objectiveManager.IsOrder(this)
        || objectiveManager.GetOrder<MedicRescueAllObjective>() is not { } order
        || order == this
        || order.Abandon
        || order.IsCompleted;

    internal bool IsOrderInstance => objectiveManager.IsOrder(this);

    protected override IEnumerable<Character> GetList() => Guard.Run<IEnumerable<Character>>("targets",
        () => Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && RoundCoordinator.CareTeam(c) == RoundCoordinator.CareTeam(character)).ToList(), []);

    protected override bool IsValidTarget(Character target) => Guard.Run("target", () => IsValid(target), false);

    protected override float GetPriority() => Guard.Run("priority", priority, 0f);

    protected override AIObjective ObjectiveConstructor(Character target) => Guard.Run<AIObjective?>("objective",
        () => Runtime.Round is { } round ? new TreatPatientObjective(character, target, objectiveManager, round, PriorityModifier) : null, null)!;

    public override void Reset() => Guard.Run("reset", () =>
    {
        Objectives.Clear();
        base.Reset();
    });

    /// <summary>The bot was diverted to another task: this instance's treatments are suspended (02 §6.1).</summary>
    public override void OnDeselected()
    {
        Guard.Run("suspend", () =>
        {
            foreach (var child in Objectives.Values)
                if (child is TreatPatientObjective treat) treat.Suspend();
        });
        base.OnDeselected();
    }

    private bool IsValid(Character target)
    {
        if (Runtime.Round is not { } round || !Runtime.Active || Runtime.IsMultiplayerClient || !IsCanonical) return false;
        if (target.IsDead || target.Removed) return false;
        // Only the patient that dispatch assigned to this bot (dispatch already applies mandate and self-care), or one he assists for his trade.
        var assist = round.AssignedMedic(target.ID) != character.ID && round.IsAssistant(character.ID, target.ID);
        if (round.AssignedMedic(target.ID) != character.ID && !assist || !round.NeedsCare(target)) return false;
        if (!assist && round.Ownership.OwnerOf(target.ID) is { } owner && owner != character.ID) return false;
        var duty = DutyReader.Read(character, objectiveManager);
        if (Veto(target, duty) is { } veto)
        {
            // Dispatch needs to know: otherwise it would assign the same vetoed pair every second and nobody would treat the patient.
            // A transient veto (fleeing, combat, hostile) excludes for a short time: 30 s left the patient without the nearest medic.
            round.Failures.Remember(FailureMemory.Unreachable(character.ID, target.ID), RoundCoordinator.Now,
                veto.Transient ? FailureMemory.TransientTtlSeconds : FailureMemory.TtlSeconds);
            round.Trace.Add(character.ID, target.ID, $"veto: {veto.Reason}");
            return false;
        }
        // An expired pair is not excluded here: dispatch penalizes it.
        return !round.Failures.Has(FailureMemory.Unreachable(character.ID, target.ID), RoundCoordinator.Now)
            && !round.Failures.Has(FailureMemory.NothingActionable(character.ID, target.ID), RoundCoordinator.Now);
    }

    /// <summary>Dispatch changed the assignment: re-evaluates the targets on the next frame.</summary>
    internal void RefreshTargets() => targetUpdateTimer = 0;

    private static readonly Dictionary<ushort, double> fleeingSince = new();

    /// <summary>Safety checks of the base game (AIObjectiveRescueAll.IsValidTargetForAI), in the order of 02 §6.4.</summary>
    private (string Reason, bool Transient)? Veto(Character target, DutyState duty)
    {
        // Outside: security swims for him and brings him aboard . Six people in suits tried one after another, «unreachable»
        // each time, and the officer sent for him was handed the treatment instead, on and off (26 Dec, 16:26–16:31).
        if (target.CurrentHull is null)
        {
            if (!duty.HasDivingProtection) return ("outside the sub without protection", false);
            if (character.CurrentHull is not null || Microsoft.Xna.Framework.Vector2.Distance(character.WorldPosition, target.WorldPosition) > 500)
                return ("outside the sub: security brings him in", false);
        }
        if (target != character && NtcsLogistics.PlayerSurgery.HandsOff(target)) return ("a player is operating", true);
        if (character.Submarine is { } sub && !sub.IsEntityFoundOnThisSub(target.CurrentHull, includingConnectedSubs: true, allowDifferentTeam: true, allowDifferentType: true))
            return ("other submarine", false);
        // A medic (or acting medic) without a suit is not left out: the "go to" objective fetches diving gear when the path requires it.
        // Fire, and a non-medic without an order, remain vetoed as in the base game.
        if (!duty.HasRescueOrder && character.AIController is HumanAIController ai && ai.UnsafeHulls.Contains(target.CurrentHull) && !duty.HasDivingProtection
            && (MandatePolicy.For(duty, Runtime.Options) != Mandate.Full || target.CurrentHull.FireSources.Count > 0))
            return ("dangerous hull without protection", false);
        // As in the base game, this only applies to an active patient: once incapacitated, the leftover "flee" in their manager does not count.
        if (target != character && !target.IsIncapacitated && target.AIController is HumanAIController targetAi
            && (targetAi.ObjectiveManager.HasActiveObjective<AIObjectiveCombat>() || targetAi.ObjectiveManager.HasActiveObjective<AIObjectiveFindSafety>()))
        {
            // NTCS Bot Logistics: a badly hurt man who has been "fleeing" for 10 s is not fleeing — he is stuck (a jammed ladder
            // shaft, a flooded room): the medic goes to him. Eastman, Lyons and Duplantier, shot and bleeding, were refused 277 times
            // as «fleeing» while they hung in the ballast shaft, and died there (Legat-3, 22:44–22:52).
            var now = RoundCoordinator.Now;
            if (!fleeingSince.TryGetValue(target.ID, out var since) || now - since > 300) fleeingSince[target.ID] = since = now;
            var serious = Runtime.Round?.AssessmentOf(target.ID)?.Category is TriageCategory.Immediate or TriageCategory.Urgent;
            if (!serious || now - since < 10) return ("patient in combat or fleeing", true);
        }
        else fleeingSince.Remove(target.ID);
        if (Character.CharacterList.Any(c => c.CurrentHull == target.CurrentHull && !HumanAIController.IsFriendly(character, c) && HumanAIController.IsActive(c)))
            return ("hostile in the hull", true);
        // The base game never rescues someone who already hurt it, even by accident (grenade, stray shot). Here it only applies while the bot
        // is in combat with the patient, or if the patient is still standing after hurting the medic.
        if (objectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Enemy == target && !c.Abandon && !c.IsCompleted))
            return ("in combat with the patient", true);
        if (!target.IsIncapacitated && character.GetDamageDoneByAttacker(target) > 0) return ("the patient attacked the medic", true);
        return null;
    }

    // Priority follows the most severe patient among the targets.
    // GetOrderPriority only applies to orders: with another objective, the game dereferences null.
    private float ComputePriority()
    {
        var isOrder = objectiveManager.IsOrder(this);
        var duty = DutyReader.Read(character, objectiveManager);
        var category = Runtime.Round is { } round
            ? Targets.Select(t => round.AssessmentOf(t.ID)?.Category ?? TriageCategory.None).DefaultIfEmpty(TriageCategory.None).Max()
            : TriageCategory.None;
        var hasWork = category != TriageCategory.None;
        return PriorityPolicy.For(new PriorityInput(MandatePolicy.For(duty, Runtime.Options), category,
            IsSelf: false, HasExecutableWork: hasWork, IsOrder: isOrder, OrderPriority: isOrder ? objectiveManager.GetOrderPriority(this) : 0,
            RescuerIsMedic: duty.IsMedic, YieldToOrderInstance: !IsCanonical, OutsideUnprotected: duty.OutsideSub && !duty.HasDivingProtection,
            PatientOpen: Runtime.Round?.Operating(character.ID) == true));
    }
}
