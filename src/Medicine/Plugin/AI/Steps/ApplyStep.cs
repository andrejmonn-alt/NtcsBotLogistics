using Barotrauma;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>
/// Selects the patient, waits for the application time and applies through the game's public API (<c>Item.ApplyTreatment</c>),
/// revalidating every frame. The attempt is recorded immediately before applying (ADR-0007).
/// </summary>
internal sealed class ApplyStep : IStepHandler
{
    public SessionStep Step => SessionStep.Apply;

    public void Enter(StepContext ctx) => ctx.Session.ApplyStartedAt = null;

    public StepResult Tick(StepContext ctx)
    {
        var session = ctx.Session;
        if (session.Current is not { } chosen) return StepResult.Advance(SessionStep.Acquire, "no choice");
        var item = chosen.Item?.ItemEntityId is { } id ? ItemFinder.Resolve(id) : null;
        // Revalidates every frame, including the last: the world changes during the wait.
        if (Problem(ctx, item) is { } problem)
        {
            session.Current = null;
            return StepResult.Advance(SessionStep.Acquire, problem);
        }
        if (session.ApplyStartedAt is null)
        {
            // NTCS Bot Logistics: a patient lying on a bed or an operating table is treated where he lies, not grabbed — grabbing
            // pulled his limbs against the table's pose and left him crouched and twisted on it (Mckinley Carey, Legat-3).
            NtcsLogistics.Beds.Touch(ctx.Medic, ctx.Patient);
            session.ApplyStartedAt = ctx.Now;
            if (ctx.Round.AssessmentOf(ctx.Patient.ID)?.Category == TriageCategory.Immediate) Speech.Immediate(ctx.Medic, ctx.Patient, chosen);
            return StepResult.Running();
        }
        if (ctx.Now - session.ApplyStartedAt < chosen.Intervention.ApplySeconds * NtcsLogistics.Awards.Pace(ctx.Medic)) return StepResult.Running();
        // A player who just had the patient's health window open may have given the same delayed-effect drug (morphine,
        // naloxone, adrenaline, antibiotics); the reading cannot show it before delivery, so both windows must pass first.
        if (chosen.Intervention.DeliverySeconds > 0
            && ctx.Round.SincePlayerTouch(ctx.Patient.ID, ctx.Now) <= Math.Max(RoundCoordinator.PlayerTouchSeconds, chosen.Intervention.DeliverySeconds))
            return StepResult.Running();
        // Last clinical check, with a fresh reading: another rescuer may have resolved the finding, or a contraindication
        // or recent dose may have appeared during the fetch (03 §4).
        ctx.Round.RefreshNow(ctx.Patient);
        if (!TreatmentSelector.StillViable(AcquireStep.Select(ctx), chosen, readyToApply: true))
        {
            session.Current = null;
            return StepResult.Advance(SessionStep.Acquire, "the choice is no longer valid on the current reading");
        }

        var before = PatientReader.Read(ctx.Patient, ctx.Now);
        var chargeBefore = Runtime.Inspector?.Charge(item!);
        session.AttemptId = ctx.Round.Doses.Record(ctx.Patient.ID, ctx.Medic.ID, chosen.Intervention.Id, chosen.Site,
            chosen.Intervention.DeliverySeconds, Runtime.Probe?.UpdateIntervalSeconds ?? 2, ctx.Now).Id;
        session.AppliedAt = ctx.Now;
        TreatProbe.Apply(item!, ctx.Medic, ctx.Patient, LimbMap.FindLimb(ctx.Patient, chosen.Site), ctx.Round, $"{chosen.Intervention.Id} on {chosen.Site}");
        ctx.Round.ExpectEvidence(new PendingEvidence(session.AttemptId.Value, session.Key, chosen, before, ctx.Now, chargeBefore));
        ctx.Round.RequestRefresh(ctx.Patient.ID);
        NtcsLogistics.MedTalk.Treated(ctx.Medic, chosen.Intervention.Id);
        return StepResult.Advance(SessionStep.Verify, $"applied {chosen.Intervention.Id} on {chosen.Site}");
    }

    public void Exit(StepContext ctx)
    {
        ctx.Session.ApplyStartedAt = null;
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
    }

    private static string? Problem(StepContext ctx, Item? item) =>
        ctx.Patient.IsDead || ctx.Patient.Removed ? "patient dead"
        : !ctx.Assist && !ctx.Round.Ownership.IsOwner(ctx.Session.Key) ? "ownership lost"
        : ctx.Assist && !ctx.Round.IsAssistant(ctx.Medic.ID, ctx.Patient.ID) ? "assist ended"
        : item is null || !ItemFinder.IsWithMedic(ctx.Medic, item) || item.Condition <= 0 ? "the item is no longer with the medic"
        : !PositionStep.CanTreat(ctx) ? "out of reach of the patient"
        : null;
}
