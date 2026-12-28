using Barotrauma;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>
/// Performs the chosen surgery (surgery design §7.4): gathers the material in one trip, anesthetizes, applies each stage by the
/// patient's state (kit tool through the NT port, consumable through <c>ApplyTreatment</c>), checks the effect, waits for
/// maturation alongside and always finishes or closes. Patient becoming untouchable midway: pauses, hands over or stops (<see cref="SurgeryHold"/>).
/// </summary>
internal sealed class SurgeryStep : IStepHandler
{
    /// <summary>NT applies instantly; this covers the next reading.</summary>
    private const double EvidenceSeconds = 2;

    /// <summary>Interval between two surgeon actions (NT requires 0.4 s between buttons).</summary>
    private const double ActionSeconds = 1;

    private const int MaxStepFailures = 2;

    /// <summary>Traumatic shock at which the surgery closes and ends (§7.4; above 40 comes cardiac arrest).</summary>
    private const float ShockLimit = 35;

    private const double FirstAidCheckSeconds = 1;

    /// <summary>After medicating, waits for the effect to appear before medicating again.</summary>
    private const double MedicationSeconds = 5;

    /// <summary>Cap on the wait for anesthesia: NT takes ~47 s from propofol to safe; beyond this, ownership expires normally.</summary>
    private const double AnesthesiaWaitSeconds = 90;

    /// <summary>Speech line for whoever starts already closing (emergency): "close the incision".</summary>
    private const string CloseSpeechId = "close_incision";

    private enum Supply { Ready, Fetching, Missing }

    public SessionStep Step => SessionStep.Surgery;

    public void Enter(StepContext ctx) { }

    public StepResult Tick(StepContext ctx)
    {
        var state = ctx.Session.Surgery;
        if (state is null || ctx.Round.ActiveCatalog.FindProcedure(state.ProcedureId) is not { } procedure || Runtime.Profile?.Surgery is not { } profile)
            return Finish(ctx, "no surgery in progress");
        var patient = PatientReader.Read(ctx.Patient, ctx.Now);
        var stageIds = ctx.Round.ActiveCatalog.SurgicalStageIds;

        // Who is in charge of the patient now (§7.3). When paused by the player, the mandate does not expire; with critical shock or an
        // immediate threat that first aid handles (e.g. arrest), it proceeds.
        var changed = state.PausedStages is { } paused && !paused.SetEquals(SurgeryReader.Stages(patient, stageIds));
        var catalog = ctx.Round.ActiveCatalog;
        var immediate = ctx.Round.AssessmentOf(ctx.Patient.ID)?.Findings
            .Any(f => f.Threat >= TreatmentSelector.ImmediateThreat && catalog.Interventions.Any(i => i.Treats.Contains(f.ConditionId))) == true;
        switch (SurgeryHold.Decide(SurgeryReader.PlayerSelecting(ctx.Patient), changed, DutyReader.HasWaitOrder(ctx.Patient), profile.Shock(patient) > ShockLimit,
                    immediate))
        {
            case HoldAction.Stop: return Leave(ctx, "Wait order: the player takes over");
            case HoldAction.HandOver: return Leave(ctx, "the player took over the surgery");
            case HoldAction.Pause:
                state.PausedStages ??= SurgeryReader.Stages(patient, stageIds);
                ctx.Round.Ownership.KeepAlive(ctx.Session.Key, ctx.Now);
                Deselect(ctx);
                // Walks stop with the pause (a fetch restarts from the best option afterwards).
                ctx.CancelChildren();
                state.FetchTarget = null;
                return StepResult.Running();
        }
        state.PausedStages = null;
        if (procedure.Open(patient, state.Site)) state.WasOpen = true;
        if (state.Closing is null && profile.Shock(patient) > ShockLimit) StartClosing(ctx, state, "high traumatic shock");
        if (state.Closing is null && ctx.Patient.IsPlayer && !Unconscious(patient)) StartClosing(ctx, state, "the player woke up");

        if (state.PendingStep is { } pending)
        {
            var plan = Plan(procedure, state, patient);
            var noEffect = procedure.Steps.FirstOrDefault(s => s.Id == pending) is { } acted
                && !ProcedurePlanner.TookEffect(acted, state.PendingProgress, plan, patient, state.Site);
            if (noEffect && ctx.Now - state.ActedAt < EvidenceSeconds) return StepResult.Running();
            state.PendingStep = null;
            if (noEffect)
            {
                if (Failed(ctx, state, pending, "no effect") is { } gaveUp) return gaveUp;
            }
            else
            {
                ctx.Round.Ownership.ReportTriggered(ctx.Session.Key, ctx.Now);
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: {pending} done");
                if (state.FailedStep == pending) (state.FailedStep, state.Failures) = (null, 0);
            }
        }

        // Fire, water or pressure in the hull: secures and resumes from the patient's state; the lock persists. NTCS Bot Logistics: only a
        // danger that kills right here (fire in the hull, lethal pressure, the patient's head under water, a suit without air) stops it.
        if (SecureStep.Due(ctx) && (SecureStep.SuitNeedsAir(ctx) || ctx.Patient.AnimController.HeadInWater
                || ctx.Patient.CurrentHull is { } hull && (hull.FireSources.Count > 0 || hull.LethalPressure > 0)))
        {
            Deselect(ctx);
            return StepResult.Advance(SessionStep.Acquire, "danger in the hull during surgery");
        }

        // Immediate threat unrelated to the surgery (e.g. arrest): first aid and return; the lock persists.
        if (ctx.Now >= state.NextFirstAidCheck && !procedure.ReplacesVitalOrgan)
        {
            state.NextFirstAidCheck = ctx.Now + FirstAidCheckSeconds;
            if (AcquireStep.Select(ctx).Chosen is { } urgent && urgent.Finding.Threat >= TreatmentSelector.ImmediateThreat)
            {
                Deselect(ctx);
                NtcsLogistics.MedTalk.SurgeryInterrupted(ctx.Medic);
                // A planned operation not yet begun with the knife is put off altogether, not resumed after every breath of the mask.
                ctx.Session.LastImmediate = ctx.Now;
                if (!state.WasOpen && !procedure.LifeSaving) ctx.Session.Surgery = null;
                return StepResult.Advance(SessionStep.Acquire, $"immediate threat during surgery: {urgent.Intervention.Id}");
            }
        }

        var next = Plan(procedure, state, patient);
        if (next.Kind == PlanKind.Done)
            return state.Closing is null ? Complete(ctx, state) : Abort(ctx, procedure, $"closed: {state.Closing}");
        // A supply fetch under way (FetchTarget) finishes first: walking back to the patient would abandon it at the cabinet.
        var fetching = state.FetchTarget is not null;
        if (!fetching && Approach(ctx) is { } moving) return moving;
        if (next.Kind == PlanKind.Maturing || ctx.Now - state.ActedAt < ActionSeconds) return fetching ? StepResult.Running() : Stay(ctx);
        var step = next.Step!;

        // The mod closed without curing (e.g. aorta in NT's hard mode): repeating changes nothing, so it does not restart this round. Waits
        // for the effect to settle before concluding: NT amputates a moment after the suture.
        if (state.Closing is null && ProcedurePlanner.ClosedWithoutCure(procedure, patient, state.Site, state.WasOpen))
            return ctx.Now - state.ActedAt < EvidenceSeconds ? Stay(ctx) : Abort(ctx, procedure, "the mod closed without curing", FailureMemory.ForTheRound);
        if (!state.Prepared && !state.WasOpen && Prepare(ctx, state, procedure, profile) is { } preparing) return preparing;
        if (!state.TableSettled && !state.WasOpen && state.Closing is null && ToTable(ctx, state) is { } carrying) return carrying;
        if (state.Closing is null && step.NeedsAnesthesia && Anesthetize(ctx, state, procedure, profile, patient) is { } anesthesia) return anesthesia;
        return Act(ctx, state, procedure, profile, step, patient);
    }

    public void Exit(StepContext ctx)
    {
        Deselect(ctx);
        ctx.CancelChildren();
        FullPhysics.Release(ctx.Medic);
    }

    // NTCS Bot Logistics (Семинар медслужбы, хирург): "никакой операции без хирургического стола рядом". The table ventilates and, under
    // anaesthesia, protects from traumatic shock everyone next to it. An unconscious patient is dragged onto the nearest free table of the
    // submarine and put in it; a conscious one cannot be dragged and is operated on where he is. Gives up after 45 s or without a path.
    private const float TableNear = 150;
    private const double TableGiveUpSeconds = 45;

    private static StepResult? ToTable(StepContext ctx, SurgeryState state)
    {
        var patient = ctx.Patient;
        // NTCS Bot Logistics: an operating table first; all taken — a bed of the surgery; then a bed of any medical room (the reanimation,
        // the trauma room): a busy table does not leave the patient on the floor.
        var surgeryRoom = MedicTeam.RoomFor(ctx.Medic, patient, surgery: true, ctx.Round);
        int Rank(Item i) => i.HasTag("operatingtable".ToIdentifier()) ? 0 : i.CurrentHull == surgeryRoom ? 1 : 2;
        var table = patient.Submarine is not { } sub || NtcsLogistics.Beds.TooSteep(sub) ? null : Item.ItemList
            .Where(i => i.Submarine == sub && (i.HasTag("operatingtable".ToIdentifier())
                    || NtcsLogistics.Beds.IsBed(i) && (i.CurrentHull == surgeryRoom || MedicTeam.IsMedicalRoom(i.CurrentHull))) && i.Condition > 0
                && i.GetComponent<Barotrauma.Items.Components.Controller>() is { } c && (c.User is null || c.User == patient))
            .OrderBy(i => i.GetComponent<Barotrauma.Items.Components.Controller>()!.User == patient ? -1 : Rank(i))
            .ThenBy(i => Vector2.DistanceSquared(i.WorldPosition, patient.WorldPosition)).FirstOrDefault();
        // NTCS Bot Logistics: with no operating table, the surgeon carries the patient to the surgery (the medbay where there is none).
        var room = table is null ? MedicTeam.RoomFor(ctx.Medic, patient, surgery: true, ctx.Round) : null;
        string? settled =
            table is null && (room is null || patient.CurrentHull == room) ? "no free operating table"
            : table is not null && NtcsLogistics.Beds.Of(patient) == table ? "patient on the table"
            : table is not null && Vector2.Distance(patient.WorldPosition, table.WorldPosition) < TableNear ? "patient next to the table"
            : !(patient.IsIncapacitated || patient.IsKnockedDownOrRagdolled) ? "patient conscious, operated where he is"
            : state.TableSince is { } since && ctx.Now - since > TableGiveUpSeconds ? "could not carry to the table in time"
            : null;
        if (settled is not null) return Settled(ctx, state, settled);

        state.TableSince ??= ctx.Now;
        FullPhysics.Hold(ctx.Medic);
        if (NtcsLogistics.Beds.Of(patient) is { } other && other != table) NtcsLogistics.Beds.Release(patient);
        if (ctx.Medic.SelectedCharacter != patient)
        {
            if (Approach(ctx) is { } moving) return moving;
            ctx.Medic.SelectCharacter(patient);
            return StepResult.Running();
        }
        ISpatialEntity target = (ISpatialEntity?)table ?? room!;
        ctx.Round.Ownership.ReportProgress(ctx.Session.Key, $"table:{(int)(Vector2.Distance(ctx.Medic.WorldPosition, target.WorldPosition) / 100)}", ctx.Now);
        var walk = ctx.RunChild($"goto-table:{(table?.ID ?? room!.ID)}", () => new AIObjectiveGoTo(target, ctx.Medic, ctx.Manager, repeat: false,
            getDivingGearIfNeeded: false, ctx.PriorityModifier, minimumCloseEnoughDistance: 100));
        if (walk == ChildState.Running) return StepResult.Running();
        if (walk == ChildState.Failed) return Settled(ctx, state, table is null ? $"no path to {room!.DisplayName}" : "no path to the operating table");
        if (table is null)
        {
            ctx.Medic.DeselectCharacter();
            return Settled(ctx, state, $"patient carried to {room!.DisplayName}");
        }
        // Next to the table with the patient in hand: selecting the table while dragging puts the patient in it (the base game's Controller).
        table.GetComponent<Barotrauma.Items.Components.Controller>()?.Select(ctx.Medic);
        ctx.Medic.DeselectCharacter();
        return Settled(ctx, state, NtcsLogistics.Beds.Of(patient) == table ? "patient put on the operating table" : "patient left next to the operating table");
    }

    private static StepResult? Settled(StepContext ctx, SurgeryState state, string how)
    {
        state.TableSettled = true;
        ctx.CancelChildren();
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery table: {how}");
        return null;
    }

    /// <summary>While closing, only the suture as long as a stage is open; otherwise, the planner from the patient's state.</summary>
    private static PlanState Plan(ProcedureDef procedure, SurgeryState state, PatientSnapshot patient) =>
        state.Closing is null ? ProcedurePlanner.Next(procedure, patient, state.Site)
        : procedure.Open(patient, state.Site) ? new PlanState(PlanKind.Step, ProcedurePlanner.Close(procedure))
        : new PlanState(PlanKind.Done, null);

    /// <summary>Kit and consumables for all stages before opening, in one trip (those from the same cabinet come together).</summary>
    private static StepResult? Prepare(StepContext ctx, SurgeryState state, ProcedureDef procedure, ISurgeryProfile profile)
    {
        var needed = Needed(state, procedure, profile);
        foreach (var ids in needed)
            switch (Obtain(ctx, state, ids, needed, out _))
            {
                case Supply.Fetching: return StepResult.Running();
                case Supply.Missing:
                    Speech.SurgeryNeeds(ctx.Medic, ctx.Patient, ids[0]);
                    return Abort(ctx, procedure, $"no {ids[0]} to operate");
            }
        state.Prepared = true;
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: material ready ({string.Join(", ", needed.Select(ids => ids[0]))})");
        return null;
    }

    private static List<string[]> Needed(SurgeryState state, ProcedureDef procedure, ISurgeryProfile profile)
    {
        var needed = procedure.Steps.Where(s => s.Action == StepAction.Item).Select(s => s.Tools)
            .Concat(procedure.Steps.Where(s => s.Content is { Length: > 0 }).Select(s => s.Content!)).ToList();
        // The kit, or else each of its tools the procedure needs (loose scalpel, hemostat, retractors…): one trip picks up what is there.
        needed.InsertRange(0, procedure.Steps.Where(s => s.Action == StepAction.KitTool).Select(s => s.Tools[^1]).Distinct()
            .Select(tool => new[] { profile.KitItemId, tool }));
        if (state.NeedsPropofol) needed.Add([profile.AnestheticItemId]);
        if (state.NeedsAnalgesia) needed.Add([profile.AnalgesicItemId]);
        return needed;
    }

    /// <summary>
    /// Before a stage that requires an operable patient: the mod requires analgesia or unconsciousness, and a long procedure on an awake patient
    /// only with safe anesthesia. With the site open it does not wait for the anesthetic (AnesthesiaPlan): gives the analgesic or closes.
    /// </summary>
    /// <summary>Fentanyl in Neurotrauma: the stronger opiate (75% analgesia, more overdose).</summary>
    private const string Fentanyl = "antidama2";

    private static StepResult? Anesthetize(StepContext ctx, SurgeryState state, ProcedureDef procedure, ISurgeryProfile profile, PatientSnapshot patient)
    {
        // Items are only looked up if the decision depends on them: the wait for anesthesia runs every frame.
        IReadOnlyList<ItemOption>? items = null;
        // The same drug as in first aid goes through the same locks (overdose, recent dose, pending delivery).
        var medic = DutyReader.MedicProfileOf(ctx.Medic, ctx.Patient, ctx.Manager);
        bool Has(string id) => (items ??= SurgeryReader.Items(ctx)).Any(o => o.ItemId == id && o.Ready)
            && DrugGuard.Refusal(ctx.Round.ActiveCatalog, id, patient, medic, ctx.Round.Doses, ctx.Now) is null;
        // NTCS Bot Logistics (Семинар медслужбы): an urgent, life-saving operation goes under an opiate — morphine, or fentanyl when
        // there is no morphine; a planned one under propofol, and under morphine when there is no propofol.
        var urgent = procedure.LifeSaving;
        var shortProcedure = procedure.ShockLoad < ProcedureSelector.AwakeShockLimit || urgent;
        // Afraid of opiates (he was pulled out of an overdose): the anesthetic instead, while there is any.
        if (shortProcedure && OpiateFear.Refuses(ctx.Patient.ID) && Has(profile.AnestheticItemId)) shortProcedure = false;
        // Looked up only when the decision needs it (this runs every frame while waiting for the anesthesia).
        string Analgesic() => Has(profile.AnalgesicItemId) ? profile.AnalgesicItemId : Has(Fentanyl) ? Fentanyl : profile.AnalgesicItemId;
        bool HasDrug(string id) => id == profile.AnalgesicItemId ? Has(Analgesic()) : Has(id);
        var action = AnesthesiaPlan.Decide(profile, patient, Unconscious(patient), shortProcedure, procedure.Open(patient, state.Site), HasDrug,
            medicating: ctx.Now - state.MedicatedAt < MedicationSeconds);
        if (action == AnesthesiaAction.Unavailable && !urgent && Has(Analgesic())) action = AnesthesiaAction.GiveAnalgesic;
        if (action != AnesthesiaAction.Wait) state.AnesthesiaWaitSince = null;
        switch (action)
        {
            case AnesthesiaAction.Ready:
                return null;
            case AnesthesiaAction.Wait:
                // Legitimate wait (the anesthetic is working): the mandate does not expire for lack of a milestone, up to the cap.
                state.AnesthesiaWaitSince ??= ctx.Now;
                if (ctx.Now - state.AnesthesiaWaitSince < AnesthesiaWaitSeconds) ctx.Round.Ownership.KeepAlive(ctx.Session.Key, ctx.Now);
                return Stay(ctx);
            case AnesthesiaAction.Close:
                StartClosing(ctx, state, "patient awake with the site open");
                return StepResult.Running();
            case AnesthesiaAction.Unavailable:
                Speech.SurgeryNeeds(ctx.Medic, ctx.Patient, shortProcedure ? profile.AnalgesicItemId : profile.AnestheticItemId);
                StartClosing(ctx, state, "no anesthesia");
                return StepResult.Running();
        }
        if (ctx.Now - state.MedicatedAt < MedicationSeconds) return Stay(ctx);
        var drug = action == AnesthesiaAction.GiveAnesthetic ? profile.AnestheticItemId : Analgesic();
        switch (Obtain(ctx, state, [drug], null, out var item))
        {
            case Supply.Fetching: return StepResult.Running();
            case Supply.Missing: return Stay(ctx);
        }
        if (Approach(ctx) is { } moving) return moving;
        NtcsLogistics.Beds.Touch(ctx.Medic, ctx.Patient);
        TreatProbe.Apply(item!, ctx.Medic, ctx.Patient, LimbMap.FindLimb(ctx.Patient, BodySite.Body), ctx.Round, $"surgery, {drug}");
        state.MedicatedAt = ctx.Now;
        // In the same history as first aid: the surgery's morphine counts for their window and delivery.
        if (DrugGuard.InterventionFor(ctx.Round.ActiveCatalog, drug) is { } shared)
            ctx.Round.Doses.MarkTriggered(ctx.Round.Doses.Record(ctx.Patient.ID, ctx.Medic.ID, shared.Id, BodySite.Body, shared.DeliverySeconds,
                Runtime.Probe?.UpdateIntervalSeconds ?? 2, ctx.Now).Id, ctx.Now);
        ctx.Round.Ownership.ReportTriggered(ctx.Session.Key, ctx.Now);
        ctx.Round.RequestRefresh(ctx.Patient.ID);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: applied {drug}");
        return StepResult.Running();
    }

    private static StepResult Act(StepContext ctx, SurgeryState state, ProcedureDef procedure, ISurgeryProfile profile, ProcedureStep step, PatientSnapshot patient)
    {
        Item? item = null;
        var supply = step.Action == StepAction.KitTool ? Obtain(ctx, state, [profile.KitItemId, step.Tools[^1]], null, out _) : Obtain(ctx, state, step.Tools, null, out item);
        if (supply == Supply.Fetching) return StepResult.Running();
        if (supply == Supply.Missing)
        {
            var what = step.Action == StepAction.KitTool ? profile.KitItemId : step.Tools[0];
            Speech.SurgeryNeeds(ctx.Medic, ctx.Patient, what);
            if (state.Closing is not null) return Abort(ctx, procedure, $"no {what} to close");
            StartClosing(ctx, state, $"no {what}");
            return StepResult.Running();
        }
        if (step.Content is { Length: > 0 } content && item is not null && Load(ctx, state, procedure, item, content) is { } loading) return loading;
        if (Approach(ctx) is { } moving) return moving;

        NtcsLogistics.Beds.Touch(ctx.Medic, ctx.Patient);
        NtcsLogistics.PlayerSurgery.BotActed(ctx.Patient);
        if (step.Action == StepAction.KitTool)
        {
            if (!Runtime.Surgery!.UseKitTool(ctx.Medic, ctx.Patient, state.Site, step.Tools[0], out var refusal))
            {
                if (refusal == NtSurgeryPort.TooSoon) return StepResult.Running();
                if (!Runtime.Surgery.Available) StartClosing(ctx, state, "surgery unavailable");
                return Failed(ctx, state, step.Id, refusal ?? "refused") ?? StepResult.Running();
            }
        }
        else
        {
            var (origin, organ) = (NtcsLogistics.Donors.OriginOf(item!), item!.Prefab.Identifier.Value);
            TreatProbe.Apply(item!, ctx.Medic, ctx.Patient, LimbMap.FindLimb(ctx.Patient, state.Site), ctx.Round, $"surgery, {step.Id} on {state.Site}");
            // It took when the organ in him is a good one now (Neurotrauma may reject it on the spot).
            if (origin is not null && !procedure.Indicated(PatientReader.Read(ctx.Patient, ctx.Now), state.Site)) NtcsLogistics.Donors.Took(origin, organ, ctx.Patient, ctx.Medic);
        }

        if (!state.Acted) Speech.Operating(ctx.Medic, ctx.Patient, state.Closing is null ? procedure.Id : CloseSpeechId);
        state.Acted = true;
        state.PendingStep = step.Id;
        state.PendingProgress = step.Progress?.Invoke(patient, state.Site) ?? 0;
        state.ActedAt = ctx.Now;
        ctx.Round.RequestRefresh(ctx.Patient.ID);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: {step.Id} on {state.Site}");
        NtcsLogistics.MedTalk.SurgeryStep(ctx.Medic, state.ProcedureId, step.Id);
        return StepResult.Running();
    }

    // NTCS Bot Logistics: a tool that works only loaded (NT's antiseptic sprayer reads its first slot: saline washes the abdominal cavity,
    // antiseptic only disinfects wounds). Takes out what is in it and puts the right content in, fetching it if needed.
    private static StepResult? Load(StepContext ctx, SurgeryState state, ProcedureDef procedure, Item tool, string[] content)
    {
        if (tool.OwnInventory is not { } slots) return null;
        if (slots.GetItemAt(0) is { } first && content.Contains(first.Prefab.Identifier.Value) && first.Condition > 0) return null;
        var loose = Carried(ctx.Medic, content) is { } carried && carried.ParentInventory != slots ? carried : null;
        if (loose is null)
        {
            switch (Obtain(ctx, state, content, null, out var fetched))
            {
                case Supply.Fetching: return StepResult.Running();
                case Supply.Missing:
                    Speech.SurgeryNeeds(ctx.Medic, ctx.Patient, content[0]);
                    StartClosing(ctx, state, $"no {content[0]} for {tool.Prefab.Identifier}");
                    return StepResult.Running();
            }
            loose = fetched;
        }
        foreach (var old in slots.AllItemsMod)
            if (!ctx.Medic.Inventory.TryPutItem(old, ctx.Medic, CharacterInventory.AnySlot)) old.Drop(ctx.Medic);
        if (loose is not null && slots.TryPutItem(loose, ctx.Medic))
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: loaded {loose.Prefab.Identifier} into {tool.Prefab.Identifier}");
        else return Abort(ctx, procedure, $"could not load {content[0]} into {tool.Prefab.Identifier}");
        return StepResult.Running();
    }

    /// <summary>A stage with no effect: tries again; on the second, closes. If even closing failed, ends (the open patient becomes a finding).</summary>
    private static StepResult? Failed(StepContext ctx, SurgeryState state, string stepId, string reason)
    {
        state.Failures = state.FailedStep == stepId ? state.Failures + 1 : 1;
        state.FailedStep = stepId;
        state.ActedAt = ctx.Now;
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: {stepId} failed ({reason}; attempt {state.Failures})");
        if (state.Failures < MaxStepFailures) return null;
        if (state.Closing is not null) return Abort(ctx, ctx.Round.ActiveCatalog.FindProcedure(state.ProcedureId)!, $"could not close ({reason})");
        StartClosing(ctx, state, $"{stepId} failed {MaxStepFailures} times");
        return null;
    }

    private static void StartClosing(StepContext ctx, SurgeryState state, string reason)
    {
        state.Closing = reason;
        (state.FailedStep, state.Failures) = (null, 0);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery: closing ({reason})");
    }

    /// <summary>
    /// The item with the surgeon, or fetching it from the submarine (always the same target until picked up). From the same cabinet it takes along the
    /// others in <paramref name="alsoNeeded"/>.
    /// </summary>
    private static Supply Obtain(StepContext ctx, SurgeryState state, string[] ids, List<string[]>? alsoNeeded, out Item? item)
    {
        item = Carried(ctx.Medic, ids);
        if (item is not null) return Supply.Ready;
        var target = state.FetchTarget is { } id && ItemFinder.Resolve(id) is { Removed: false } known && ids.Contains(known.Prefab.Identifier.Value) ? known : null;
        if (target is null)
        {
            var option = SurgeryReader.Items(ctx).Where(o => ids.Contains(o.ItemId) && o.Source == ItemSource.World && o.ItemEntityId is not null)
                .MinBy(o => o.SecondsToHand);
            target = option is null ? null : ItemFinder.Resolve(option.ItemEntityId!.Value);
            if (target is null)
            {
                state.FetchTarget = null;
                return Supply.Missing;
            }
            state.FetchTarget = target.ID;
        }
        var result = ItemFetch.Fetch(ctx, target, out var shelf);
        if (result == FetchResult.Walking) return Supply.Fetching;
        state.FetchTarget = null;
        ctx.CancelChildren();
        if (result != FetchResult.Taken)
        {
            ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(ctx.Medic.ID, target.ID), ctx.Now, FailureMemory.TtlSeconds);
            ctx.Round.Reservations.Release(target.ID, ctx.Session.Key);
            return Supply.Fetching;
        }
        if (alsoNeeded is not null && shelf?.Owner is Item) TakeAlong(ctx, shelf, alsoNeeded);
        item = target;
        return Supply.Ready;
    }

    private static void TakeAlong(StepContext ctx, Inventory shelf, List<string[]> needed)
    {
        foreach (var ids in needed)
        {
            if (Carried(ctx.Medic, ids) is not null) continue;
            var extra = shelf.AllItems.FirstOrDefault(i => ids.Contains(i.Prefab.Identifier.Value)
                && (!NtcsLogistics.Donors.IsOrgan(i.Prefab.Identifier.Value) || NtcsLogistics.Donors.Usable(i))
                && ItemFinder.IsSafeToTake(ctx.Medic, i, ctx.Round, ctx.Session.Key, ctx.Now, requireReach: true));
            if (extra is not null && ItemFinder.StoreItem(ctx.Medic, extra))
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"took along: {extra.Name}");
        }
    }

    private static Item? Carried(Character medic, string[] ids) =>
        medic.Inventory.AllItems.SelectMany(i => i.ContainedItems.Prepend(i))
            .FirstOrDefault(i => !i.Removed && i.Condition > 0 && ids.Contains(i.Prefab.Identifier.Value)
                && (!NtcsLogistics.Donors.IsOrgan(i.Prefab.Identifier.Value) || NtcsLogistics.Donors.Usable(i, medic)));

    private static StepResult? Approach(StepContext ctx)
    {
        if (Vector2.Distance(ctx.Medic.WorldPosition, ctx.Patient.WorldPosition) <= PositionStep.Reach && PositionStep.CanTreat(ctx)) return null;
        Deselect(ctx);
        var walk = ctx.RunChild("goto-patient-surgery", () =>
            new AIObjectiveGoTo(ctx.Patient, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier) { CloseEnough = PositionStep.Reach });
        if (walk == ChildState.Running) return StepResult.Running();
        ctx.CancelChildren();
        if (walk == ChildState.Completed) return StepResult.Running();
        ctx.Round.Failures.Remember(FailureMemory.Unreachable(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, FailureMemory.TtlSeconds);
        return StepResult.Fail("unreachable during surgery");
    }

    /// <summary>Waits alongside (maturation of a stage, anesthetic effect, interval between actions).</summary>
    private static StepResult Stay(StepContext ctx) => Approach(ctx) ?? StepResult.Running();

    private static StepResult Complete(StepContext ctx, SurgeryState state)
    {
        if (state.Acted) Speech.SurgeryDone(ctx.Medic, ctx.Patient);
        if (state.Acted) NtcsLogistics.MedTalk.SurgeryDone(ctx.Medic);
        if (state.Acted) MedicTeam.OperatedOn(ctx.Patient);
        // Neurotrauma recounts the patient every 2 s: until then he still shows what was just cured, and the same operation was chosen and
        // «completed» four or five times on the spot.
        ctx.Session.NextSelectAt = ctx.Now + EvidenceSeconds + 0.5;
        return Finish(ctx, $"surgery completed: {state.ProcedureId}");
    }

    /// <summary>Ends without completing: the procedure does not restart on this patient for a while (open/close loop).</summary>
    private static StepResult Abort(StepContext ctx, ProcedureDef procedure, string reason, double ttlSeconds = FailureMemory.ProcedureTtlSeconds)
    {
        ctx.Round.Failures.Remember(FailureMemory.FailedProcedure(ctx.Patient.ID, procedure.Id), ctx.Now, ttlSeconds);
        return Finish(ctx, $"surgery ended: {reason}");
    }

    private static StepResult Finish(StepContext ctx, string reason)
    {
        ctx.Session.Surgery = null;
        Deselect(ctx);
        return StepResult.Advance(SessionStep.Acquire, reason);
    }

    /// <summary>The player took over or ordered Wait: leaves without closing, and the session ends.</summary>
    private static StepResult Leave(StepContext ctx, string reason)
    {
        ctx.Session.Surgery = null;
        Deselect(ctx);
        return StepResult.Cancel(reason);
    }

    private static bool Unconscious(PatientSnapshot patient) => Runtime.Profile?.Unconscious(patient) ?? !patient.Vitals.Conscious;

    private static void Deselect(StepContext ctx)
    {
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
    }
}
