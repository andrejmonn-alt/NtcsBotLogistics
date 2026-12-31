using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Chooses the treatment and gets the item to the medic. Item in the world: reserves it, walks to it and, immediately before
/// picking it up, checks again that it is safe (FR-04): the game's GetItem would pick it up without that check.
/// </summary>
internal sealed class AcquireStep : IStepHandler
{
    /// <summary>During the short wait for a redose, how often to select again.</summary>
    private const double WaitRecheckSeconds = 0.5;

    /// <summary>Cap on a continuous short wait: after this, proceeds with the best available option (never idles for nothing).</summary>
    private const double MaxWaitSeconds = 5;

    /// <summary>While fetching an item, how often to re-evaluate (the patient may worsen on the way).</summary>
    private const double RecheckSeconds = 1;

    /// <summary>Maximum number of extra items to take from the same cabinet in one trip.</summary>
    private const int MaxExtraItems = 4;

    /// <summary>The escalation notice is issued at most once every 120 s per patient.</summary>
    private const double EscalationCooldownSeconds = 120;

    public SessionStep Step => SessionStep.Acquire;

    public void Enter(StepContext ctx) { }

    private const int StuckPicks = 6;
    private const double StuckWindowSeconds = 20;
    private const double StuckPenaltySeconds = 60;

    public StepResult Tick(StepContext ctx)
    {
        var session = ctx.Session;
        if (session.Current is null && Handover(ctx) is { } handover) return handover;
        // Checked every cycle, not only on arrival: the patient may pass out or the hull may worsen during treatment.
        // The site is checked again every 15 s (water may rise); the suit, whenever the tank runs out (e.g. during a long CPR).
        if (!ctx.Assist && SecureStep.Due(ctx)) return StepResult.Advance(SessionStep.Secure, "secure the patient");
        if (session.Current is null && Choose(ctx) is { } noChoice) return noChoice;
        var chosen = session.Current!;
        if (chosen.Item?.ItemEntityId is not { } itemId) return StepResult.Advance(SessionStep.Position, $"{chosen.Intervention.Id} uses no item");
        if (ItemFinder.Resolve(itemId) is not { } item || item.Removed) return Reselect(ctx, "the item vanished", null);
        if (ItemFinder.IsWithMedic(ctx.Medic, item))
            return chosen.Content is { ItemEntityId: { } contentId } && !HasUsableContent(item, chosen) ? Recheck(ctx, chosen) ?? Load(ctx, item, chosen, contentId)
                : StepResult.Advance(SessionStep.Position, $"with {item.Name}");
        if (Recheck(ctx, chosen) is { } switched) return switched;

        switch (ItemFetch.Fetch(ctx, item, out var shelf))
        {
            case FetchResult.Walking: return StepResult.Running();
            case FetchResult.Reserved: return Reselect(ctx, "item reserved by another or unsafe", null);
            case FetchResult.Unreachable: return Reselect(ctx, "item unreachable", item);
            case FetchResult.Unsafe: return Reselect(ctx, "could not take the item safely", item);
        }
        TakeExtras(ctx, item, shelf);
        // With content to load (the empty BVM), the next cycle prepares the item before going to the patient.
        return chosen.Content is not null ? StepResult.Running() : StepResult.Advance(SessionStep.Position, $"picked up {item.Name}");
    }

    public void Exit(StepContext ctx) => ctx.CancelChildren();

    /// <summary>
    /// Selection for the patient with the items the medic can reach; keeps the last one for <c>ntcsbotai patient</c>. The current choice
    /// (e.g. the CPR in progress) enters the hysteresis: it is only replaced by a much better one or by a higher-band threat.
    /// </summary>
    internal static Selection Select(StepContext ctx)
    {
        var assessment = ctx.Round.AssessmentOf(ctx.Patient.ID)!;
        var items = ItemFinder.Options(ctx.Medic, ctx.Round.ItemIds, ctx.Round, ctx.Session.Key, ctx.Now);
        var allowWait = !ctx.Session.Waiting || ctx.Now - ctx.Session.WaitingSince < MaxWaitSeconds;
        var rescuer = DutyReader.MedicProfileOf(ctx.Medic, ctx.Patient, ctx.Manager);
        // NTCS Bot Logistics: an assistant chooses only within his trade; an owner leaves to the assistants at the patient what is theirs.
        var catalog = ctx.Assist ? MedicTeam.Only(ctx.Round.ActiveCatalog, ctx.AssistTrade)
            : MedicTeam.Without(ctx.Round.ActiveCatalog, ctx.Round.AssistedAt(ctx.Patient));
        var selection = TreatmentSelector.Select(assessment, rescuer, items, ctx.Round.Doses, ctx.Now, ctx.Session.Current,
            catalog, allowWait, ctx.Round.ConservationFor(ctx.Patient, rescuer));
        // His own trade is done and the assistant works at the heart: two pairs of hands are better than one. The traumatologist, given a man
        // with a stopped heart, found «nothing» the moment the assistant came up, closed the case, and with it the assistant was called off
        // too — six times in 90 s; the dying man got two shocks where the one beside him got forty-two (25 Dec, 17:45–17:47).
        if (!ctx.Assist && selection.Chosen is null && !selection.Waiting && ctx.Round.AssistedAt(ctx.Patient) != MedicRole.None)
            selection = TreatmentSelector.Select(assessment, rescuer, items, ctx.Round.Doses, ctx.Now, ctx.Session.Current,
                ctx.Round.ActiveCatalog, allowWait, ctx.Round.ConservationFor(ctx.Patient, rescuer));
        ctx.Round.LastSelection[ctx.Patient.ID] = selection;
        return selection;
    }

    /// <summary>
    /// NTCS Bot Logistics, the medical team: a patient of another trade goes to a free medic of it (the traumatologist carries, the
    /// reanimator resuscitates, the surgeon operates); and a medic doing someone else's work drops it when work of his own trade waits
    /// elsewhere with nobody of it there. Never with a threat to life in hand: first that, then the handing over.
    /// </summary>
    private static StepResult? Handover(StepContext ctx)
    {
        if (ctx.Assist || ctx.Patient == ctx.Medic || !DutyReader.IsMedicByJob(ctx.Medic) || ctx.Now < ctx.Session.NextHandoverCheck) return null;
        ctx.Session.NextHandoverCheck = ctx.Now + 2;
        var role = MedicTeam.Of(ctx.Medic.ID);
        if (role == MedicRole.All || ctx.Round.AssessmentOf(ctx.Patient.ID) is not { } assessment || ctx.Session.Surgery is not null) return null;
        if (assessment.Findings.Any(f => f.Threat >= TreatmentSelector.ImmediateThreat)) return null;
        var need = MedicTeam.DispatchNeed(ctx.Patient, assessment, ctx.Round.ActiveCatalog);
        if ((role & need) != 0) return null;
        if (MedicTeam.FreeOf(need, ctx.Medic, ctx.Patient, ctx.Round) is { } other)
        {
            ctx.Round.Failures.Remember(FailureMemory.Expired(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, 45);
            NtcsLogistics.Ustav.Report(ctx.Medic, $"{Ranks(other)}, {ctx.Patient.Name} — {Job(need)}. Принимай.", NtcsLogistics.Channel.Medic,
                identifier: $"ntcslogistics.handover2.{ctx.Patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            return StepResult.Fail($"handed over to {other.Name} ({MedicTeam.Name(need)})");
        }
        // Come to a man who cannot wait: he is not left lying for another of one's own trade (a medic reached the burnt man and turned
        // away in the same second).
        if (assessment.Category is not (TriageCategory.Immediate or TriageCategory.Urgent) && MedicTeam.PrimaryWaiting(ctx.Medic, ctx.Round) is { } waiting)
        {
            ctx.Round.Failures.Remember(FailureMemory.Expired(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, 30);
            MedicTeam.LeftFor(ctx.Medic, waiting);
            NtcsLogistics.Ustav.Report(ctx.Medic, $"ухожу к {waiting.Name} — это моя работа. {ctx.Patient.Name}, держись, подойдут.", NtcsLogistics.Channel.Medic,
                identifier: $"ntcslogistics.primary.{ctx.Medic.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            return StepResult.Fail($"left for his own trade: {waiting.Name}");
        }
        return null;
    }

    private static string Ranks(Character c) => c.Name;

    private static string Job(MedicRole need) => need switch
    {
        MedicRole.Resus => "реанимация",
        MedicRole.Surgeon => "на стол",
        _ => "перенести и перевязать",
    };

    /// <summary>Warns that the patient needs surgery when this bot will not operate (at most once every 120 s).</summary>
    private static void Escalate(StepContext ctx, Selection selection)
    {
        if (selection.Escalation is not { } escalation
            || ctx.Round.LastEscalation.TryGetValue(ctx.Patient.ID, out var last) && ctx.Now - last < EscalationCooldownSeconds) return;
        ctx.Round.LastEscalation[ctx.Patient.ID] = ctx.Now;
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"escalate: {escalation}");
        Speech.Escalation(ctx.Medic, ctx.Patient);
    }

    /// <summary>
    /// Surgery (surgery design §7.1): if in progress, returns to it unless there is an immediate threat for first aid; otherwise, enters
    /// when there is a procedure possible for this bot and it is its turn.
    /// </summary>
    /// <param name="planned">This bot has surgery in progress or possible (now or after first aid).</param>
    private static StepResult? SurgeryEntry(StepContext ctx, Selection firstAid, out bool planned)
    {
        var session = ctx.Session;
        planned = session.Surgery is not null;
        if (firstAid.Chosen is { Finding.Threat: >= TreatmentSelector.ImmediateThreat }) session.LastImmediate = ctx.Now;
        if (session.Surgery is { } ongoing)
            return firstAid.Chosen is { Finding.Threat: >= TreatmentSelector.ImmediateThreat }
                    && ctx.Round.ActiveCatalog.FindProcedure(ongoing.ProcedureId)?.ReplacesVitalOrgan != true ? null
                : StepResult.Advance(SessionStep.Surgery, $"resumes surgery: {ongoing.ProcedureId}");
        // NTCS Bot Logistics: a medic who is not the team's surgeon hands an operation over to the surgeon when one is free, and stays on
        // for his own trade (dispatch makes him an assistant).
        if (!MedicTeam.Has(ctx.Medic.ID, MedicRole.Surgeon) && DutyReader.IsMedicByJob(ctx.Medic) && ctx.Round.AssessmentOf(ctx.Patient.ID) is { } needs
            && needs.Findings.Any(f => ctx.Round.ActiveCatalog.Procedures.Any(p => p.LifeSaving && p.Treats.Contains(f.ConditionId)))
            && MedicTeam.FreeSurgeon(ctx.Medic, ctx.Patient, ctx.Round) is { } freeSurgeon
            && (firstAid.Chosen is not { Finding.Threat: >= TreatmentSelector.ImmediateThreat } || needs.Findings.Any(f => NtcsLogistics.Donors.CanReplace(f.ConditionId))))
        {
            ctx.Round.Failures.Remember(FailureMemory.Expired(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, 45);
            NtcsLogistics.Ustav.Report(ctx.Medic, $"{freeSurgeon.Name}, тут операция — пациент {ctx.Patient.Name}. Передаю тебе, держу своё.",
                NtcsLogistics.Channel.Medic, identifier: $"ntcslogistics.handover.{ctx.Patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            return StepResult.Fail($"surgery handed over to the surgeon {freeSurgeon.Name}");
        }
        // A player's hands are in there: not to be closed or gone on with.
        if (NtcsLogistics.PlayerSurgery.On(ctx.Patient)) return null;
        var catalog = ctx.Round.ActiveCatalog;
        // The Wait order exception is only for the emergency: not for surgery (ADR-0020).
        if (DutyReader.HasWaitOrder(ctx.Patient)) return null;
        if (Runtime.Profile?.Surgery is not { } profile || ctx.Round.AssessmentOf(ctx.Patient.ID) is not { } assessment
            || !assessment.Findings.Any(f => catalog.Procedures.Any(p => p.Treats.Contains(f.ConditionId)))) return null;
        var items = SurgeryReader.Items(ctx);
        var surgeon = DutyReader.MedicProfileOf(ctx.Medic, ctx.Patient, ctx.Manager);
        var context = SurgeryReader.Context(ctx, assessment, items, profile);
        var selection = ProcedureSelector.Select(assessment, surgeon, context, catalog);
        ctx.Round.LastProcedureSelection[ctx.Patient.ID] = selection;
        if (selection.Chosen is not { } choice)
        {
            ReportDeclined(ctx, selection);
            // Asks for what is missing only for those at risk: for mild cases the speech line would be noise.
            if (assessment.Category is TriageCategory.Immediate or TriageCategory.Urgent
                && selection.Rejected.Select(r => Missing(r.Reason, profile)).FirstOrDefault(id => id is not null) is { } missing)
                Speech.SurgeryNeeds(ctx.Medic, ctx.Patient, missing);
            return null;
        }
        planned = true;
        // Open and it is not time to proceed (e.g. restorative with an unstable patient): closes instead of leaving it open and waiting.
        if (ProcedureSelector.Now(assessment, firstAid, choice, context) is not { } now) return null;
        choice = now;
        // NTCS Bot Logistics: no planned operation on a man whose heart or breath stopped within the last minute — a skin graft was begun
        // between two shocks of the defibrillator and dragged on till he died. First he lives, then the burn is closed.
        if (!choice.Procedure.LifeSaving && !choice.CloseOnly && ctx.Now - session.LastImmediate < 60)
        {
            planned = false;
            return null;
        }
        // Nor, while the sub is in distress, on one who is on his feet and working: with 91% water aboard and the grid dead two of the three
        // engineers were taken off the junction boxes to have their ribs set, and were gone for five and eight minutes.
        if (!choice.Procedure.LifeSaving && !choice.CloseOnly && NtcsLogistics.Grid.Crisis && !ctx.Patient.IsIncapacitated && !ctx.Patient.IsPlayer
            && !choice.Procedure.Open(assessment.Snapshot, choice.Site))
        {
            planned = false;
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery put off (the sub is in distress): {choice.Procedure.Id}");
            return null;
        }
        // A player is the surgeon of this voyage: it is his operation.
        if (!choice.CloseOnly && !choice.Procedure.Open(assessment.Snapshot, choice.Site)
            && NtcsLogistics.MedicChoice.WaitsForPlayer(ctx.Medic, ctx.Patient, choice.Procedure.LifeSaving, choice.Procedure.ReplacesVitalOrgan, ProcedureName(choice.Procedure.Id)))
        {
            planned = false;
            return null;
        }
        // Nor in the middle of an attack, on one who is on his feet: propofol lays him down for a minute among the monsters and the water.
        // Four men were put to sleep for their ribs in three minutes; one of them never woke up (28 Dec, 16:19–16:22).
        if (!choice.Procedure.LifeSaving && !choice.CloseOnly && NtcsLogistics.Readiness.Current == NtcsLogistics.Readiness.Grade.Полная
            && !ctx.Patient.IsIncapacitated && !ctx.Patient.IsPlayer && !choice.Procedure.Open(assessment.Snapshot, choice.Site))
        {
            planned = false;
            if (!PutOff.TryGetValue(ctx.Patient.ID, out var said) || ctx.Now < said || ctx.Now - said > 60)
            {
                PutOff[ctx.Patient.ID] = ctx.Now;
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery put off (full alert): {choice.Procedure.Id}");
            }
            return null;
        }
        session.Surgery = new SurgeryState(choice.Procedure.Id, choice.Site, choice.NeedsPropofol, choice.NeedsAnalgesia)
        {
            // Whoever arrived cannot continue the open surgery: only closes (design §7.3).
            Closing = choice.CloseOnly ? "emergency closing" : null,
        };
        if (!choice.CloseOnly) NtcsLogistics.MedTalk.SurgeryBegun(ctx.Medic, choice.Procedure.Id);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery chosen: {choice.Procedure.Id} on {choice.Site} for {choice.Finding.ConditionId}"
            + (choice.CloseOnly ? ", close only" : choice.NeedsPropofol ? ", with propofol" : choice.NeedsAnalgesia ? ", with analgesia" : ""));
        return StepResult.Advance(SessionStep.Surgery, $"operate: {choice.Procedure.Id}");
    }

    // NTCS Bot Logistics: a surgery the patient needs but this medic will not do is said on the medics' channel [К3], with the reason,
    // so a player can see why (the console command is server-side only). Once per patient every 2 minutes.
    private static void ReportDeclined(StepContext ctx, ProcedureSelection selection)
    {
        if (selection.Rejected.FirstOrDefault(r => r.Reason != "failed recently") is not { Id: { } id } rejected) return;
        if (!Declined.TryGetValue(ctx.Patient.ID, out var told) || ctx.Now < told || ctx.Now - told > 60)
        {
            Declined[ctx.Patient.ID] = ctx.Now;
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"surgery not possible: {id} — {rejected.Reason}");
        }
        // On himself: nobody operates on himself — he asks for another surgeon instead of "not allowed".
        var text = ctx.Medic == ctx.Patient && rejected.Reason == "cannot operate"
            ? $"мне самому нужна операция ({ProcedureName(id)}) — себя не прооперирую, нужен другой медик."
            : $"пациенту {ctx.Patient.Name} нужна операция ({ProcedureName(id)}), но не делаю: {ReasonRu(rejected.Reason)}.";
        NtcsLogistics.Ustav.Report(ctx.Medic, text,
            NtcsLogistics.Channel.Medic, identifier: $"ntcslogistics.surgerydeclined.{ctx.Patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
    }

    // Last time the log said why an operation is not done, or is put off, by patient.
    private static readonly Dictionary<ushort, double> Declined = new(), PutOff = new();

    private static string ProcedureName(string id) => id switch
    {
        "repair_artery" => "артерия под жгутом",
        "repair_carotid" => "сонная артерия",
        "repair_aorta" => "разрыв аорты",
        "repair_internal_bleeding" => "внутреннее кровотечение",
        "repair_stroke" => "инсульт",
        "repair_aneurysm_aorta" or "stent_aneurysm" => "аневризма аорты",
        "stent_rupture" => "разрыв аорты, стент",
        "stent_coronary" => "тромб в сердце, стент",
        "stent_ischemia" => "суженный сосуд сердца, стент",
        "repair_lung_clot" => "тромб в лёгких",
        "repair_leg_clot" => "тромб в ноге",
        "repair_varices" => "вены пищевода",
        "pacemaker" => "кардиостимулятор",
        "repair_aneurysm_brain" => "аневризма мозга",
        "osteosynthesis" => "остеосинтез",
        "spinal_implant" => "спинной мозг",
        "drain_chest" => "дренаж груди",
        "transplant_heart" => "пересадка сердца",
        "transplant_lungs" => "пересадка лёгких",
        "transplant_liver" => "пересадка печени",
        "transplant_kidney" => "пересадка почки",
        "amputation" => "ампутация",
        "close_incision" => "зашить разрез",
        "cavity_wash" => "промывание брюшной полости",
        _ when id.StartsWith("replace_limb", StringComparison.Ordinal) => "замена конечности",
        _ => id,
    };

    private static string ReasonRu(string reason) => reason switch
    {
        "cannot operate" => "мне не положено оперировать",
        "surgery unavailable" => "Нейротравма не дала доступ к хирургии",
        "no surgical kit" => "нет хирургического набора",
        "high failure risk" => "мало навыка, высокий риск",
        "player awake" => "игрок в сознании",
        "needs propofol" => "нет пропофола",
        _ when reason.StartsWith("no ", StringComparison.Ordinal) => $"нет: {ItemName(reason[3..])}",
        _ => reason,
    };

    private static string ItemName(string id) => ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p) ? p.Name.Value : id;

    /// <summary>Item that was missing in a rejection of the surgery choice (reasons from <see cref="ProcedureSelector"/>).</summary>
    private static string? Missing(string reason, ISurgeryProfile profile) =>
        reason == "no surgical kit" ? profile.KitItemId
        : reason == "needs propofol" ? profile.AnestheticItemId
        : reason.StartsWith("no ", StringComparison.Ordinal) ? reason[3..]
        : null;

    /// <summary>Selects the treatment; returns a result only when there is nothing to choose yet.</summary>
    private static StepResult? Choose(StepContext ctx)
    {
        if (ctx.Round.AssessmentOf(ctx.Patient.ID) is null) return StepResult.Running(); // waits for the first reading
        var session = ctx.Session;
        if (ctx.Now < session.NextSelectAt) return StepResult.Running();
        var selection = Select(ctx);
        var planned = false;
        if (!ctx.Assist && SurgeryEntry(ctx, selection, out planned) is { } surgery) return surgery;
        if (!planned && !ctx.Assist) Escalate(ctx, selection);
        if (selection.Waiting)
        {
            // Stays with the patient: the better option (e.g. ventilating again) frees up in seconds; going to the cabinet would be worse.
            if (!session.Waiting)
            {
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, "waiting for redose instead of going to the cabinet");
                session.WaitingSince = ctx.Now;
            }
            session.Waiting = true;
            session.NextSelectAt = ctx.Now + WaitRecheckSeconds;
            return StepResult.Running();
        }
        session.Waiting = false;
        // An assistant with nothing left of his trade steps back without marking the patient: he is called again when needed.
        if (selection.Chosen is null && ctx.Assist)
        {
            ctx.Round.Failures.Remember(FailureMemory.NothingActionable(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, 15);
            return StepResult.Done($"assist: nothing left for the {MedicTeam.Name(ctx.AssistTrade)}");
        }
        // Nothing for him this second, but the patient's life is in danger and an assistant is at work on it: he stays, the case stays open.
        if (selection.Chosen is null && ctx.Round.AssistedAt(ctx.Patient) != MedicRole.None
            && ctx.Round.AssessmentOf(ctx.Patient.ID)?.Category == TriageCategory.Immediate)
        {
            ctx.Round.Ownership.ReportProgress(ctx.Session.Key, $"beside the assistant:{(int)(ctx.Now / 5)}", ctx.Now);
            session.NextSelectAt = ctx.Now + WaitRecheckSeconds;
            return StepResult.Running();
        }
        if (selection.Chosen is not { } chosen)
        {
            var why = selection.Rejected.Count == 0 ? "no findings" : string.Join("; ", selection.Rejected.Select(r => $"{r.Id}: {r.Reason}").Distinct().Take(4));
            ctx.Round.Failures.Remember(FailureMemory.NothingActionable(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, FailureMemory.NothingActionableTtlSeconds);
            // Applies to the others too, except when the selection was restricted to what threatens life (non-medic on another).
            if (DutyReader.MedicProfileOf(ctx.Medic, ctx.Patient, ctx.Manager) is { LifeSavingOnly: false } profile)
                ctx.Round.Unactionable.Mark(ctx.Patient.ID, profile.MedicalSkill, ctx.Now, MissingItems(ctx, selection));
            // Only asks for an item for an immediate or urgent threat: for mild cases the speech line would be noise.
            if (ctx.Round.AssessmentOf(ctx.Patient.ID)?.Category is TriageCategory.Immediate or TriageCategory.Urgent
                && selection.Rejected.FirstOrDefault(r => r.Reason == "no item").Id is { } missing
                && ctx.Round.ActiveCatalog.Interventions.FirstOrDefault(i => i.Id == missing)?.ItemIds.FirstOrDefault() is { } itemId)
                Speech.MissingItem(ctx.Medic, itemId);
            return StepResult.Advance(SessionStep.Release, $"nothing actionable ({why})");
        }
        ctx.Session.Current = chosen;
        session.NextSelectAt = ctx.Now + RecheckSeconds;
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"choice: {chosen.Intervention.Id} on {chosen.Site} with {chosen.Item?.ItemId ?? "nothing"} ({chosen.Item?.Source})");
        return null;
    }

    /// <summary>
    /// Re-evaluation during the fetch: a higher-band threat, a much better option or a choice that stopped being valid
    /// switch the fetch; otherwise <c>null</c> and the fetch continues.
    /// </summary>
    private static StepResult? Recheck(StepContext ctx, Candidate chosen)
    {
        var session = ctx.Session;
        if (ctx.Now < session.NextSelectAt) return null;
        session.NextSelectAt = ctx.Now + RecheckSeconds;
        var fresh = Select(ctx);
        var reason = !fresh.Waiting && fresh.Chosen is { } other && !TreatmentSelector.SameChoice(other, chosen) ? $"re-evaluation: {other.Intervention.Id} first"
            : !TreatmentSelector.StillViable(fresh, chosen) ? "the choice is no longer valid" : null;
        if (reason is null)
        {
            // Same choice, different planned content (the chosen tank vanished or another got closer): proceeds with the new one.
            if ((fresh.Viable ?? fresh.Ranked).FirstOrDefault(c => TreatmentSelector.SameChoice(c, chosen)) is { } same
                && same.Content?.ItemEntityId != chosen.Content?.ItemEntityId)
            {
                if (chosen.Content?.ItemEntityId is { } oldContent) ctx.Round.Reservations.Release(oldContent, session.Key);
                session.Current = same;
            }
            return null;
        }
        foreach (var id in new[] { chosen.Item?.ItemEntityId, chosen.Content?.ItemEntityId })
            if (id is { } itemId) ctx.Round.Reservations.Release(itemId, session.Key);
        return Reselect(ctx, reason, null);
    }

    /// <summary>The item already has content accepted by the intervention and still usable.</summary>
    private static bool HasUsableContent(Item item, Candidate chosen) =>
        chosen.Intervention.RequiredContent.TryGetValue(item.Prefab.Identifier.Value, out var accepted)
        && item.ContainedItems.Any(i => accepted.Contains(i.Prefab.Identifier.Value) && !ItemFinder.Depleted(i));

    /// <summary>
    /// Prepares the empty or depleted item (the cabinet's BVM, the empty tank, the AED's drained battery): fetches the content chosen by
    /// the selection, removes what is depleted (or unsuitable) and loads the new one.
    /// </summary>
    private static StepResult Load(StepContext ctx, Item item, Candidate chosen, int contentId)
    {
        if (ItemFinder.Resolve(contentId) is not { Removed: false } content) return Reselect(ctx, "the content vanished", null);
        // Checked again before loading: the tank may have gone into a suit (even the medic's own) after the choice.
        if (ItemFinder.InBreathingGear(content)) return Reselect(ctx, $"{content.Name} now protects someone's breathing", content);
        if (ItemFinder.Depleted(content)) return Reselect(ctx, $"{content.Name} is depleted", content);
        if (!ItemFinder.IsWithMedic(ctx.Medic, content))
            return ItemFetch.Fetch(ctx, content, out _) switch
            {
                FetchResult.Walking => StepResult.Running(),
                FetchResult.Taken => StepResult.Running(),
                FetchResult.Reserved => Reselect(ctx, "content reserved by another or unsafe", null),
                _ => Reselect(ctx, "content unreachable", content),
            };
        // The compartment usually has room for only one: the depleted one (or one unsuitable for this intervention) goes to the medic or the floor.
        var accepted = chosen.Intervention.RequiredContent.TryGetValue(item.Prefab.Identifier.Value, out var ids) ? ids : [];
        foreach (var old in item.ContainedItems.Where(i => ItemFinder.Depleted(i) || !accepted.Contains(i.Prefab.Identifier.Value)).ToList())
        {
            if (!ItemFinder.StoreItem(ctx.Medic, old)) old.Drop(ctx.Medic);
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"{old.Name} removed from {item.Name}");
        }
        if (item.OwnInventory?.TryPutItem(content, ctx.Medic) != true) return Reselect(ctx, $"{content.Name} did not fit in {item.Name}", content);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"{content.Name} loaded into {item.Name} ({item.Prefab.Identifier})");
        return StepResult.Running();
    }

    /// <summary>Items of the interventions rejected for lack of an item: whoever carries one of them is not excluded by the mark.</summary>
    private static List<string> MissingItems(StepContext ctx, Selection selection) =>
        [.. selection.Rejected.Where(r => r.Reason == "no item").SelectMany(r => ctx.Round.ActiveCatalog.Find(r.Id)?.ItemIds ?? []).Distinct()];

    /// <summary>
    /// Takes along, from the same cabinet, what the patient still needs (the other viable options, of any band): fetching one
    /// item per trip cost ~9 s each, and a patient with six bleeds does not wait for six trips.
    /// </summary>
    private static void TakeExtras(StepContext ctx, Item taken, Inventory? shelf)
    {
        if (shelf?.Owner is not Item || !ctx.Round.LastSelection.TryGetValue(ctx.Patient.ID, out var selection)) return;
        // How many distinct applications (intervention, site) each item covers, minus what the medic already carries (including what
        // was just picked up): without discounting, the medic filled their pockets with bandages on every trip.
        var need = (selection.Viable ?? selection.Ranked).Where(c => c.Item is { Source: ItemSource.World }).GroupBy(c => c.Item!.ItemId)
            .ToDictionary(g => g.Key, g => g.Any(c => c.Intervention.ReusableItem) ? 1 : g.Select(c => (c.Intervention.Id, c.Site)).Distinct().Count());
        var carried = ctx.Medic.Inventory.AllItems.SelectMany(i => i.ContainedItems.Prepend(i))
            .GroupBy(i => i.Prefab.Identifier.Value).ToDictionary(g => g.Key, g => g.Count());
        var extras = new List<string>();
        foreach (var extra in shelf.AllItems.ToList())
        {
            if (extras.Count >= MaxExtraItems) break;
            // NTCS Bot Logistics: never into the last free slots — they stay for the tank, the blood or the battery he may need next.
            if (ItemFinder.FreeSlots(ctx.Medic) <= ItemFinder.ReservedSlots) break;
            var id = extra.Prefab.Identifier.Value;
            var have = carried.GetValueOrDefault(id);
            if (extra == taken || !need.TryGetValue(id, out var uses) || uses - have <= 0) continue;
            if (!ItemFinder.IsSafeToTake(ctx.Medic, extra, ctx.Round, ctx.Session.Key, ctx.Now, requireReach: true) || !ItemFinder.StoreItem(ctx.Medic, extra)) continue;
            carried[id] = have + 1;
            extras.Add(extra.Name);
        }
        if (extras.Count > 0) ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"took along: {string.Join(", ", extras)}");
    }

    /// <summary>Drops the choice; the problematic item leaves this medic's options for 30 s.</summary>
    private static StepResult Reselect(StepContext ctx, string reason, Item? badItem)
    {
        // NTCS Bot Logistics: a rescuer who keeps failing to get any item (every second, item after item) gives the patient up to the
        // next one: before, the security man who was saving the navigator was replaced by the medic, who then failed to pick up anything
        // for two minutes — and dispatch handed the patient back to him twice more.
        if (badItem is not null)
        {
            var s = ctx.Session;
            if (s.FailedPicks == 0 || ctx.Now - s.FailedPicksSince > StuckWindowSeconds) { s.FailedPicks = 0; s.FailedPicksSince = ctx.Now; }
            if (++s.FailedPicks >= StuckPicks)
            {
                ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(ctx.Medic.ID, badItem.ID), ctx.Now, FailureMemory.TtlSeconds);
                ctx.Round.Failures.Remember(FailureMemory.Expired(ctx.Medic.ID, ctx.Patient.ID), ctx.Now, StuckPenaltySeconds);
                // Nor for the others: three medics in turn stood two minutes over one leg, sent for the same plaster nobody could
                // get at (28 Dec, 18:40). They treat with something else meanwhile.
                foreach (var medic in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && DutyReader.IsMedic(c)).ToList())
                    foreach (var same in Item.ItemList.Where(i => i.Prefab == badItem.Prefab && i.GetRootInventoryOwner() != medic).ToList())
                        ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(medic.ID, same.ID), ctx.Now, 90);
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"stuck: {s.FailedPicks} items failed in a row ({reason}) — handing the patient over");
                return StepResult.Fail("stuck fetching items");
            }
        }
        if (badItem is not null)
        {
            ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(ctx.Medic.ID, badItem.ID), ctx.Now, FailureMemory.TtlSeconds);
            // The cupboard he cannot get to is no nearer for the next packet in it: on 31 Dec a man bled to death while the same bag was chosen five times running.
            if (reason.EndsWith("unreachable") && badItem.Container is { } shelf && badItem.GetRootInventoryOwner() is not Character)
                foreach (var next in shelf.ContainedItems)
                    ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(ctx.Medic.ID, next.ID), ctx.Now, FailureMemory.TtlSeconds);
            ctx.Round.Reservations.Release(badItem.ID, ctx.Session.Key);
        }
        ctx.Session.Current = null;
        ctx.CancelChildren();
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"new choice: {reason}");
        return StepResult.Running();
    }
}
