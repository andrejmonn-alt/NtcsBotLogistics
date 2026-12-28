using System.Diagnostics;
using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Applied attempt awaiting evidence: the earlier reading and what the check needs.</summary>
internal sealed record PendingEvidence(long AttemptId, AssignmentKey Key, Candidate Chosen, PatientSnapshot Before, double AppliedAt, float? ChargeBefore);

/// <summary>
/// Shared facts of a round (ADR-0003): patient board, ownership, reservations, failures, doses, sessions and trace.
/// Each bot runs its own treatment; the coordinator only keeps the facts, reads patients and expires mandates.
/// </summary>
internal sealed class RoundCoordinator
{
    private const double ExpireIntervalSeconds = 0.25;
    private const double DispatchIntervalSeconds = 1;

    /// <summary>Sliced perception (NFR-06): up to 4 patients per frame, each at most every 0.5 s.</summary>
    private const int RefreshPerFrame = 4;

    /// <summary>Threat rise that counts as the patient getting worse (releases re-evaluation by whoever had nothing to do).</summary>
    private const float MaterialThreatRise = 0.05f;
    private const double RefreshIntervalSeconds = 0.5;
    private const double HealthyRefreshSeconds = 3;

    /// <summary>With no evidence after max(4 s, 2 mod cycles), the attempt becomes uncertain.</summary>
    private const float MinExecutionBoundSeconds = 4;

    /// <summary>Consecutive uncertain results on distinct patients that declare the mod "unresponsive".</summary>
    private const int LivenessThreshold = 3;

    private readonly Dictionary<AssignmentKey, TreatmentSession> sessions = new();

    /// <summary>Patient → last time a player had them selected.</summary>
    private readonly Dictionary<int, double> lastPlayerTouch = new();

    /// <summary>Player with the patient for less than this: untouchable for the bots (surgery design §7.3).</summary>
    internal const double PlayerTouchSeconds = 10;

    /// <summary>Player surgery (open stage with no surgery of ours): untouchable while the player interacted less than this ago.</summary>
    private const double PlayerSurgerySeconds = 60;
    private readonly Dictionary<int, double> spawnTimes = new();
    private readonly Dictionary<int, (PatientSnapshot Snapshot, Assessment Assessment)> board = new();
    private readonly Queue<int> refreshRequests = new();
    private readonly Dictionary<int, double> lastArrestAt = new();
    private readonly Func<int, bool> canAct = SteadyCanAct;

    // NTCS Bot Logistics: a moment of stun (a water current through a breach, a blast, a weld spark) is not "incapable". Before, every
    // flicker cancelled the treatment and dispatch handed the patient to someone else — 196 cancellations and 167 hand-overs in one
    // flooded round, nobody finishing a single dose, and the objective churn was part of the lag. Now only 3 s in a row count.
    private const double IncapableGraceSeconds = 3;
    private const double OutrankedTtlSeconds = 90;
    private static readonly Dictionary<int, double> cannotActSince = new();

    private static bool SteadyCanAct(int medicId)
    {
        if (CanAct(medicId)) { cannotActSince.Remove(medicId); return true; }
        var now = Now;
        if (!cannotActSince.TryGetValue(medicId, out var since) || since > now) cannotActSince[medicId] = since = now;
        return now - since < IncapableGraceSeconds && Entity.FindEntityByID((ushort)medicId) is Character { IsDead: false, IsUnconscious: false };
    }

    // The same for "busy" (fleeing a flooded hull, in combat): a flicker of the current objective does not take the patient away.
    private static readonly Dictionary<int, double> busySince = new();

    private static bool SteadyBusy(int medicId, bool busy)
    {
        if (!busy) { busySince.Remove(medicId); return false; }
        var now = Now;
        if (!busySince.TryGetValue(medicId, out var since) || since > now) busySince[medicId] = since = now;
        return now - since >= IncapableGraceSeconds;
    }
    private readonly Func<AssignmentKey, bool> stillNeeded;
    private readonly Func<string, bool> usesProfileHandler;
    private Dictionary<int, int> assignments = new();
    private readonly Dictionary<CharacterTeamType, int> actingMedics = new();
    private readonly Dictionary<int, double> lastIncapacitatedAt = new();
    private double nextExpire;
    private double nextRefreshSlice;
    private double nextDispatch;
    private bool switchedOff;
    private readonly List<PendingEvidence> pendingEvidence = [];

    /// <summary>Teams that, at the last dispatch, still had a patient needing real care with no helper: no optional care there (ADR-0022).</summary>
    private HashSet<int> unservedTeams = [];

    /// <summary>Character → last time a real player controlled it: a dropped connection keeps the player's weight for a while.</summary>
    private readonly Dictionary<int, double> lastPlayerControl = new();

    private const double PlayerMemorySeconds = 60;

    /// <summary>Class of each item, from the interventions that use it: lifesaving if any of them is (ADR-0022).</summary>
    private readonly Dictionary<string, SupplyClass> itemClasses;
    private long tickTicks;
    private int tickCount;
    private double tickWindowStart;
    private int scanIndex;

    /// <summary>Validates the catalog against the installed content and registers whoever already exists (on the server the bots spawn before RoundStarted).</summary>
    internal RoundCoordinator(Catalog catalog)
    {
        stillNeeded = StillNeeded;
        ActiveCatalog = catalog.Validate(a => AfflictionPrefab.Prefabs.ContainsKey(a.ToIdentifier()), i => ItemPrefab.Prefabs.ContainsKey(i.ToIdentifier()), out var report);
        usesProfileHandler = id => ActiveCatalog.Find(id)?.UsesProfileHandler == true;
        Report = report;
        if (report.DisabledConditions.Count + report.DisabledInterventions.Count > 0)
            Log.WarnMissing("catalog", $"disabled for missing content: {string.Join(", ", report.DisabledConditions.Concat(report.DisabledInterventions))}");
        // A disabled observation rule only means the finding is treated as usual: worth knowing, not worth a degraded catalog.
        foreach (var message in report.Messages.Where(m => m.StartsWith("observation of", StringComparison.Ordinal))) Log.WarnMissing("catalog", message);
        // With the contents (the BVM tank): the empty item can be prepared (03 §4).
        ItemIds = ActiveCatalog.Interventions.SelectMany(i => i.ItemIds.Concat(i.RequiredContent.Values.SelectMany(v => v))).ToHashSet();
        itemClasses = ItemIds.ToDictionary(id => id, id => ActiveCatalog.Interventions.Any(i => i.Supply == SupplyClass.Lifesaving
            && (i.ItemIds.Contains(id) || i.RequiredContent.Values.Any(v => v.Contains(id)))) ? SupplyClass.Lifesaving : SupplyClass.Standard);
        SurgeryItemIds = Runtime.Profile?.Surgery is { } surgery
            // NTCS Bot Logistics: the kit's tools too (scalpel, hemostat, retractors…), loose in a cabinet or in a surgical toolbox.
            ? ActiveCatalog.Procedures.SelectMany(p => p.Steps).SelectMany(s => s.Tools.Concat(s.Content ?? []))
                .Append(surgery.KitItemId).Append(surgery.AnestheticItemId).Append(surgery.AnalgesicItemId).ToHashSet()
            : [];
        foreach (var character in Character.CharacterList) OnCharacterCreated(character);
        MedicTeam.Reset();
    }

    // ---------------------------------------------------------------- NTCS Bot Logistics: the medical team's assists

    /// <summary>Extra cost for a medic whose trade is not what the patient needs, when the team has the right one.</summary>
    private const float WrongTradePenalty = 2500;

    /// <summary>Patient → his assistants and the trade each came for (the reanimator, the traumatologist), beside the owner.</summary>
    private Dictionary<int, List<(int Medic, MedicRole Trade)>> assists = new();

    /// <summary>Patients on the board (assessed this round).</summary>
    internal IEnumerable<int> BoardIds => board.Keys;

    internal bool IsAssistantAnywhere(int medicId) => assists.Values.Any(list => list.Any(a => a.Medic == medicId));

    internal bool IsAssistant(int medicId, int patientId) => assists.TryGetValue(patientId, out var list) && list.Any(a => a.Medic == medicId);

    internal MedicRole AssistTrade(int medicId, int patientId) =>
        assists.TryGetValue(patientId, out var list) && list.FirstOrDefault(a => a.Medic == medicId) is { Medic: not 0 } a ? a.Trade : MedicRole.None;

    /// <summary>The trades covered by assistants standing at the patient (within reach): the owner leaves them to them.</summary>
    internal MedicRole AssistedAt(Character patient)
    {
        if (!assists.TryGetValue(patient.ID, out var list)) return MedicRole.None;
        var covered = MedicRole.None;
        foreach (var (medic, trade) in list)
            if (Entity.FindEntityByID((ushort)medic) is Character m && !m.IsDead && !m.IsIncapacitated
                && Microsoft.Xna.Framework.Vector2.Distance(m.WorldPosition, patient.WorldPosition) < 350)
                covered |= trade;
        return covered;
    }

    /// <summary>0 — immediate, 1 — urgent, 2 — delayed, 3 — minor or nothing.</summary>
    private static int Severity(TriageCategory? c) => c switch
    {
        TriageCategory.Immediate => 0,
        TriageCategory.Urgent => 1,
        TriageCategory.Delayed => 2,
        _ => 3,
    };

    private float TradePenalty(int medicId, int patientId)
    {
        if (Entity.FindEntityByID((ushort)medicId) is not Character medic || medicId == patientId || !DutyReader.IsMedicByJob(medic)) return 0;
        var role = MedicTeam.Of(medicId);
        if (role == MedicRole.All || AssessmentOf(patientId) is not { } a || Entity.FindEntityByID((ushort)patientId) is not Character patient) return 0;
        var need = MedicTeam.DispatchNeed(patient, a, ActiveCatalog);
        if ((role & need) != 0) return 0;
        // The reanimator runs to a light case when the traumatologist is busy; the surgeon only when nobody else is free.
        return role.HasFlag(MedicRole.Resus) || role.HasFlag(MedicRole.Trauma) ? WrongTradePenalty : WrongTradePenalty + 1000;
    }

    /// <summary>
    /// After dispatch: for each patient in another's hands, the team's free medics of the trades his owner does not hold come to help —
    /// the reanimator for the heart and the breath, the traumatologist for the wounds. One per trade, the same one while he is needed.
    /// </summary>
    private void Assist(IReadOnlyDictionary<int, int> next, double now)
    {
        var busy = next.Values.ToHashSet();
        var fresh = new Dictionary<int, List<(int, MedicRole)>>();
        bool Wanted(int patientId, int owner, MedicRole trade, out Character? patient)
        {
            patient = null;
            if (owner == patientId || AssessmentOf(patientId) is not { } assessment) return false;
            // Only for one in danger: a light case is one medic's work, the others stay free for whoever comes next.
            if (assessment.Category is not (TriageCategory.Immediate or TriageCategory.Urgent)) return false;
            if (Entity.FindEntityByID((ushort)patientId) is not Character { IsDead: false } p) return false;
            patient = p;
            var ownerRole = Entity.FindEntityByID((ushort)owner) is Character o && DutyReader.IsMedicByJob(o) ? MedicTeam.Of(owner) : MedicRole.All;
            return (ownerRole & trade) == 0 && MedicTeam.HasWork(assessment, ActiveCatalog, trade);
        }
        bool Fit(Character c, int patientId, int owner, Character patient) =>
            !c.IsDead && !c.Removed && c.IsBot && !c.IsIncapacitated && c.ID != patientId && c.ID != owner && DutyReader.IsMedicByJob(c)
            && CareTeam(c) == CareTeam(patient) && !busy.Contains(c.ID) && SteadyCanAct(c.ID)
            && AssessmentOf(c.ID)?.Category != TriageCategory.Immediate
            && !Failures.Has(FailureMemory.Unreachable(c.ID, patientId), now) && !Failures.Has(FailureMemory.NothingActionable(c.ID, patientId), now)
            && c.AIController is HumanAIController ai && RescueObjectives(ai).Any();
        // First the assistants already at work keep their patient while he still needs their trade: the threat ranking shifts every
        // second, and re-dealing by it walked the reanimator back and forth between two patients without ever touching either (13:27).
        foreach (var (patientId, list) in assists)
        {
            if (!next.TryGetValue(patientId, out var owner)) continue;
            foreach (var (medic, trade) in list)
            {
                if (!Wanted(patientId, owner, trade, out var patient) || patient is null) continue;
                if (Entity.FindEntityByID((ushort)medic) is not Character c || !Fit(c, patientId, owner, patient)) continue;
                busy.Add(medic);
                (fresh.TryGetValue(patientId, out var keep) ? keep : fresh[patientId] = new()).Add((medic, trade));
            }
        }
        foreach (var (patientId, owner) in next.OrderByDescending(p => AssessmentOf(p.Key)?.MaxThreat ?? 0))
        {
            foreach (var trade in new[] { MedicRole.Resus, MedicRole.Trauma })
            {
                if (fresh.TryGetValue(patientId, out var had) && had.Any(a => a.Item2 == trade)) continue;
                if (!Wanted(patientId, owner, trade, out var patient) || patient is null) continue;
                // One of that trade first; with none free, any free medic lends a hand in it (a traumatologist can pump a heart too).
                var helper = Character.CharacterList.Where(c => Fit(c, patientId, owner, patient))
                    .OrderBy(c => MedicTeam.Has(c.ID, trade) ? 0 : 1)
                    .ThenBy(c => Microsoft.Xna.Framework.Vector2.DistanceSquared(c.WorldPosition, patient.WorldPosition))
                    .FirstOrDefault();
                if (helper is null) continue;
                busy.Add(helper.ID);
                (fresh.TryGetValue(patientId, out var list) ? list : fresh[patientId] = new()).Add((helper.ID, trade));
                Trace.Add(helper.ID, patientId, $"assist: {MedicTeam.Name(trade)} beside {owner}{(MedicTeam.Has(helper.ID, trade) ? "" : " (не по профилю)")}");
                RefreshTargets(helper.ID);
            }
        }
        // Those no longer needed re-evaluate at once.
        foreach (var (patientId, list) in assists)
            foreach (var (medic, _) in list)
                if (!fresh.TryGetValue(patientId, out var now2) || now2.All(a => a.Item1 != medic)) RefreshTargets(medic);
        assists = fresh.ToDictionary(p => p.Key, p => p.Value.Select(a => (a.Item1, a.Item2)).ToList());
    }

    /// <summary>Game time in seconds (pauses with the game).</summary>
    internal static double Now => Timing.TotalTime;

    internal Catalog ActiveCatalog { get; private set; }
    internal ValidationReport Report { get; }

    /// <summary>Items that some active intervention uses.</summary>
    internal IReadOnlySet<string> ItemIds { get; }

    /// <summary>Kit, anesthetic, analgesic and consumables of the active procedures.</summary>
    internal IReadOnlySet<string> SurgeryItemIds { get; }

    /// <summary>The medical mod stopped responding: the interventions that depend on its handler left the active catalog.</summary>
    internal bool ModUnresponsive { get; private set; }

    internal Ownership Ownership { get; } = new();
    internal Reservations Reservations { get; } = new();
    internal FailureMemory Failures { get; } = new();

    /// <summary>"Nothing actionable" per patient, for whoever knows no more than the one who looked (02 §6.5).</summary>
    internal NothingActionableBoard Unactionable { get; } = new();
    internal DoseHistory Doses { get; } = new();
    internal Trace Trace { get; } = new();
    internal IReadOnlyDictionary<int, double> SpawnTimes => spawnTimes;
    internal IEnumerable<TreatmentSession> Sessions => sessions.Values;

    /// <summary>Last selection made for each patient, for <c>ntcsbotai patient</c>.</summary>
    internal Dictionary<int, Selection> LastSelection { get; } = new();

    /// <summary>Last surgery choice per patient, for <c>ntcsbotai patient</c>.</summary>
    internal Dictionary<int, ProcedureSelection> LastProcedureSelection { get; } = new();

    /// <summary>Last escalation notice per patient (120 s cooldown).</summary>
    internal Dictionary<int, double> LastEscalation { get; } = new();

    /// <summary>Findings held back by the supply conservation (ADR-0022), updated on every reading.</summary>
    internal ObservationBoard Observations { get; } = new();

    /// <summary>Stock tier of every catalog item per team, from the census taken at each dispatch (ADR-0022).</summary>
    internal SupplyBoard Supplies { get; } = new();

    /// <summary>A real player now, or until <see cref="PlayerMemorySeconds"/> after leaving the character.</summary>
    internal bool IsRealPlayer(Character character, double now)
    {
        if (character.IsPlayer)
        {
            lastPlayerControl[character.ID] = now;
            return true;
        }
        return lastPlayerControl.TryGetValue(character.ID, out var at) && now - at <= PlayerMemorySeconds;
    }

    /// <summary>
    /// What the selection needs to conserve supplies for this rescuer and patient (ADR-0022); <c>null</c> with conservation off. Optional care
    /// only by a medic (or the acting medic) not limited to life threats, and only while nobody on the team is left waiting for real care.
    /// </summary>
    internal ConservationInput? ConservationFor(Character patient, MedicProfile rescuer)
    {
        if (!Runtime.Options.Conserve) return null;
        var team = (int)patient.TeamID;
        return new ConservationInput(Observations.Of(patient.ID), id => Supplies.Tier(team, id), IsRealPlayer(patient, Now),
            rescuer.IsMedic && !rescuer.LifeSavingOnly && !unservedTeams.Contains(team));
    }

    internal Assessment? AssessmentOf(int patientId) => board.TryGetValue(patientId, out var entry) ? entry.Assessment : null;

    internal PatientSnapshot? SnapshotOf(int patientId) => board.TryGetValue(patientId, out var entry) ? entry.Snapshot : null;

    /// <summary>Medic assigned to the patient by the last dispatch, or <c>null</c>.</summary>
    internal int? AssignedMedic(int patientId) => assignments.TryGetValue(patientId, out var medic) ? medic : null;

    /// <summary>Acting medic of each team with no medic available (02 §6.5).</summary>
    internal IReadOnlyDictionary<CharacterTeamType, int> ActingMedics => actingMedics;

    internal bool IsActingMedic(int characterId) => actingMedics.ContainsValue(characterId);

    /// <summary>Faint tolerance: under NT, someone in arrest "wakes up" and "faints" at every game update.</summary>
    internal const double IncapacitatedGraceSeconds = 5;

    /// <summary>
    /// Treatment sees the patient every frame: notes every incapacitated instant (the sliced reading caught only some).
    /// </summary>
    internal void NoteIncapacitated(Character character, double now)
    {
        if (character.IsIncapacitated) lastIncapacitatedAt[character.ID] = now;
    }

    /// <summary>Incapacitated now or within the last <see cref="IncapacitatedGraceSeconds"/>, or unconscious by the mod's physiology.</summary>
    internal bool RecentlyIncapacitated(Character character, double now) =>
        character.IsIncapacitated || lastIncapacitatedAt.TryGetValue(character.ID, out var at) && now - at <= IncapacitatedGraceSeconds
        || board.TryGetValue(character.ID, out var entry) && Runtime.Profile?.Unconscious(entry.Snapshot) == true;

    internal IReadOnlyDictionary<int, int> Assignments => assignments;

    /// <summary>The medic has a patient open in surgery (priority 80, surgery design §7.3).</summary>
    internal bool Operating(int medicId) => sessions.Values.Any(s => s.Outcome is null && s.Key.MedicId == medicId && s.Surgery is not null);

    /// <summary>Seconds since a player had the patient selected (treating, looking or dragging).</summary>
    internal double SincePlayerTouch(int patientId, double now) => lastPlayerTouch.TryGetValue(patientId, out var at) ? now - at : double.PositiveInfinity;

    /// <summary>The patient enters the next reading slice, ahead of the others.</summary>
    internal void RequestRefresh(int patientId) => refreshRequests.Enqueue(patientId);

    /// <summary>The patient needs care according to the last assessment.</summary>
    internal bool NeedsCare(Character patient) => !patient.IsDead && !NtcsLogistics.Donors.InHands.Contains(patient) && AssessmentOf(patient.ID) is { Category: not TriageCategory.None };

    /// <summary>
    /// Creates or reattaches the pair's session and increments the generation (the previous instance loses authority).
    /// <c>Reattached</c> is true only if the session was still open (objective rebuild).
    /// </summary>
    internal (TreatmentSession Session, int Generation, bool Reattached) Attach(AssignmentKey key)
    {
        var reattached = sessions.TryGetValue(key, out var session) && session.Outcome is null;
        if (session is null) sessions[key] = session = new TreatmentSession(key);
        else if (!reattached) session.Restart();
        return (session, ++session.Generation, reattached);
    }

    internal bool IsCurrent(AssignmentKey key, int generation) =>
        sessions.TryGetValue(key, out var session) && session.Generation == generation && session.Outcome is null;

    /// <summary>Ends the session; no effect if the generation is not the current one.</summary>
    internal void EndSession(AssignmentKey key, int generation, SessionOutcome outcome)
    {
        if (!IsCurrent(key, generation)) return;
        Close(sessions[key], outcome);
        Ownership.Release(key);
    }

    /// <summary>Ends all open sessions (end of round, new round or unload).</summary>
    internal void EndAll(string reason)
    {
        foreach (var session in sessions.Values)
        {
            if (session.Outcome is not null) continue;
            Close(session, new SessionOutcome(OutcomeKind.Cancelled, reason));
            Ownership.Release(session.Key);
        }
    }

    /// <summary>Average cost of <see cref="Tick"/> over the last 1 s window, in milliseconds (target: &lt; 0.3 ms with 16 bots).</summary>
    internal double AverageTickMs { get; private set; }

    /// <summary>Runs every frame: reads patients in slices; every 0.25 s expires mandates and doses without evidence and checks liveness.</summary>
    internal void Tick()
    {
        var started = Stopwatch.GetTimestamp();
        TickCore();
        tickTicks += Stopwatch.GetTimestamp() - started;
        tickCount++;
        var real = Runtime.RealTime;
        if (real - tickWindowStart < 1) return;
        AverageTickMs = tickTicks * 1000.0 / Stopwatch.Frequency / tickCount;
        tickTicks = 0;
        tickCount = 0;
        tickWindowStart = real;
    }

    private void TickCore()
    {
        // Off in the settings or degraded: drops the treatments once and stops reading and dispatching until turned back on.
        if (!Runtime.Active)
        {
            if (!switchedOff) EndAll(Runtime.Degraded ? "degraded" : "NtcsBotAi turned off in the settings");
            switchedOff = true;
            return;
        }
        switchedOff = false;
        var now = Now;
        // The refresh slice runs about 7 times a second, not every frame (tester's fix).
        if (now >= nextRefreshSlice)
        {
            nextRefreshSlice = now + 0.15;
            RefreshSlice(now);
        }
        if (now < nextExpire) return;
        nextExpire = now + ExpireIntervalSeconds;
        foreach (var (key, reason) in Ownership.Expire(now, canAct, stillNeeded))
        {
            // NTCS Bot Logistics: "no progress" with not even the first step run — the care never became the bot's current job (a gunner
            // at the laser, a welder at a breach outrank it). The same gunner was handed the paralysed medic nine times in ten minutes;
            // now he is passed over for 90 s, so dispatch tries someone else.
            var outranked = reason == "no progress" && sessions.TryGetValue(key, out var stalled) && stalled.StepStartedAt == 0;
            if (outranked)
            {
                var busyWith = (Entity.FindEntityByID((ushort)key.MedicId) as Character)?.AIController is HumanAIController { ObjectiveManager.CurrentObjective: { } busy }
                    ? busy.GetType().Name.Replace("AIObjective", "") : "?";
                Trace.Add(key.MedicId, key.PatientId, $"outranked: busy with {busyWith}");
                Failures.Remember(FailureMemory.Expired(key.MedicId, key.PatientId), now, OutrankedTtlSeconds);
            }
            else if (reason is "no progress" or "grace expired" or "ceiling")
                Failures.Remember(FailureMemory.Expired(key.MedicId, key.PatientId), now, FailureMemory.TtlSeconds);
            if (sessions.TryGetValue(key, out var session) && session.Outcome is null)
                Close(session, PatientGone(key.PatientId) ? new SessionOutcome(OutcomeKind.Cancelled, "patient dead")
                    : new SessionOutcome(reason == "completed" ? OutcomeKind.Completed : OutcomeKind.Cancelled, reason));
        }
        NotePlayerTouches(now);
        CheckEvidence(now);
        Doses.ExpireUnresolved(now, ExecutionBoundSeconds);
        CheckLiveness();
        if (now < nextDispatch) return;
        nextDispatch = now + DispatchIntervalSeconds;
        Dispatch(now);
    }

    /// <summary>
    /// Dispatch at 1 Hz (02 §6.5). When a patient changes medic, the old ownership is released and both medics
    /// re-evaluate their targets immediately.
    /// </summary>
    private void Dispatch(double now)
    {
        ChooseActingMedics();
        MedicTeam.Refresh(this);
        var conserve = Runtime.Options.Conserve;
        if (conserve) CountSupplies(now);
        var patients = new List<PatientSlot>();
        foreach (var (id, entry) in board)
        {
            if (entry.Assessment.Category == TriageCategory.None || Entity.FindEntityByID((ushort)id) is not Character { IsDead: false, Removed: false } patient) continue;
            if (NtcsLogistics.Donors.InHands.Contains(patient)) continue;   // hopeless, on his way to the surgery as a donor
            var player = IsRealPlayer(patient, now);
            var owner = Ownership.OwnerOf(id);
            var session = owner is { } o && sessions.TryGetValue(new AssignmentKey(o, id), out var s) && s.Outcome is null ? s : null;
            var applying = session?.Step is SessionStep.Secure or SessionStep.Apply or SessionStep.Verify;
            var working = session is not null && session.Step != SessionStep.Approach;
            var prognosis = entry.Assessment.Prognosis ?? Prognosis.Stable;
            // Opened by the owning session: does not change hands. Untouchable (surgery design §7.3): Wait order; player surgery that
            // they touched less than 60 s ago; player with the patient a moment ago, for whoever has not started yet (just looking at the chart does not remove the
            // medic who is already working; the bot surgeon pauses alongside).
            var operating = session?.Surgery is { WasOpen: true };
            var touched = SincePlayerTouch(id, now);
            var playerSurgery = session?.Surgery is null && touched <= PlayerSurgerySeconds
                && entry.Snapshot.Readings.Any(r => r.Strength > 0 && ActiveCatalog.SurgicalStageIds.Contains(r.Id));
            // The Wait order yields in an emergency the bot cannot resolve alone (ADR-0020): incapacitated, immediate threat, no player.
            var waitHolds = DutyReader.HasWaitOrder(patient)
                && !WaitOrderPolicy.Yields(RecentlyIncapacitated(patient, now), entry.Assessment.MaxThreat, touched <= PlayerTouchSeconds);
            var handsOff = waitHolds || !operating && (playerSurgery || touched <= PlayerTouchSeconds && !working);
            // Supply conservation (ADR-0022): the findings held back call no medic. An owner applying or operating keeps the patient.
            var view = conserve && !applying && !operating ? Dispatchable(entry.Assessment, patient, player, now)
                : new DispatchView(entry.Assessment.Category, entry.Assessment.MaxThreat, false);
            if (view is not { } seen) continue;
            patients.Add(new PatientSlot(id, seen.MaxThreat, seen.Category, patient.WorldPosition.X, patient.WorldPosition.Y,
                owner, applying, working, prognosis.Expectant, prognosis.SecondsToDeath, handsOff, operating, CareTeam(patient), player, seen.OptionalOnly));
        }

        // NTCS Bot Logistics: an assistant is a spare hand, not a post. A patient as bad or worse with nobody of his own takes him away at
        // once; a lighter one does not (the CPR is not dropped for a bruise).
        var assistingAt = new Dictionary<int, int>();
        foreach (var (patientId, list) in assists)
            foreach (var (medic, _) in list)
                assistingAt[medic] = Severity(AssessmentOf(patientId)?.Category);
        var helpers = new List<HelperSlot>();
        foreach (var character in Character.CharacterList)
        {
            if (character.IsDead || character.Removed || character.AIController is not HumanAIController ai || !RescueObjectives(ai).Any()) continue;
            var mandate = DutyReader.Mandate(character, ai.ObjectiveManager);
            // Fleeing or in combat right now, the bot will not treat anyone (not even itself): someone else takes the patient.
            var busy = ai.ObjectiveManager.CurrentObjective is AIObjectiveFindSafety or AIObjectiveCombat;
            if (mandate != Mandate.None)
                helpers.Add(new HelperSlot(character.ID, character.WorldPosition.X, character.WorldPosition.Y, DutyReader.MedicalSkillOf(character), mandate,
                    SteadyCanAct(character.ID) && !SteadyBusy(character.ID, busy), CareTeam(character)));
        }

        var skills = helpers.ToDictionary(h => h.MedicId, h => h.MedicalSkill);
        // NTCS Bot Logistics: a sentenced offender (a gunman who has just killed the crew) is nobody's patient but his own — in the
        // last fight the last bot alive went to bandage the man who was shooting them.
        var sentenced = Character.CharacterList.Where(c => !c.IsDead && NtcsLogistics.Security.IsSentenced(c)).Select(c => (int)c.ID).ToHashSet();
        var unserved = new HashSet<int>();
        var next = Dispatcher.Assign(patients, helpers,
            (medic, patient) => Failures.Has(FailureMemory.Unreachable(medic, patient), now) || Failures.Has(FailureMemory.NothingActionable(medic, patient), now)
                || Unactionable.Excludes(patient, skills[medic], now, item => Carries(medic, item))
                || !Runtime.Options.SelfCare && medic == patient
                || medic != patient && sentenced.Contains(patient)
                || medic != patient && assistingAt.TryGetValue(medic, out var at) && Severity(AssessmentOf(patient)?.Category) > at,
            (medic, patient) => (Failures.Has(FailureMemory.Expired(medic, patient), now) ? Dispatcher.ExpiredPenaltyUnits : 0) + TradePenalty(medic, patient), unserved);
        unservedTeams = unserved;

        foreach (var (patient, medic) in next)
        {
            if (assignments.TryGetValue(patient, out var previous) && previous == medic) continue;
            if (Ownership.OwnerOf(patient) is { } owner && owner != medic)
            {
                var old = new AssignmentKey(owner, patient);
                Ownership.Release(old);
                // The old session ends here: its objective may already have left the bot (veto), and its reservations would hold the
                // item (the only defibrillator, for example) for 60 s.
                if (sessions.TryGetValue(old, out var stale) && stale.Outcome is null) Close(stale, new SessionOutcome(OutcomeKind.Cancelled, "reassigned"));
            }
            RefreshTargets(medic);
            if (assignments.TryGetValue(patient, out previous)) RefreshTargets(previous);
            Trace.Add(medic, patient, "assigned by dispatch");
        }
        assignments = new Dictionary<int, int>(next);
        Assist(next, now);
    }

    /// <summary>
    /// With no bot medic available (alive and conscious) on the team, the bot with the highest medical skill acts as medic; hands the post back when
    /// a medic returns. Part of the non-medic help (<c>ntcsbotai.nonmedic</c>).
    /// </summary>
    private void ChooseActingMedics()
    {
        foreach (var team in new[] { CharacterTeamType.Team1, CharacterTeamType.Team2 })
        {
            var crew = Character.CharacterList
                .Where(c => c.TeamID == team && !c.Removed && c.AIController is HumanAIController ai && RescueObjectives(ai).Any())
                // Whoever is in immediate danger looks after themselves: does not take over as acting medic.
                .Select(c => new CrewMember(c.ID, DutyReader.IsMedicByJob(c), !c.IsDead && !c.IsIncapacitated && AssessmentOf(c.ID)?.Category != TriageCategory.Immediate,
                    DutyReader.MedicalSkillOf(c)))
                .ToList();
            int? current = actingMedics.TryGetValue(team, out var id) ? id : null;
            var next = Runtime.Options.NonMedicLifeSaving ? ActingMedic.Choose(crew, current) : null;
            if (next == current) continue;
            if (next is { } chosen)
            {
                actingMedics[team] = chosen;
                if (Entity.FindEntityByID((ushort)chosen) is Character acting) Speech.ActingMedic(acting);
                RefreshTargets(chosen);
            }
            else actingMedics.Remove(team);
            if (current is { } previous) RefreshTargets(previous);
        }
    }

    /// <summary>The patient as dispatch sees it under conservation: held findings left out; <c>null</c> = nothing to do now.</summary>
    private DispatchView? Dispatchable(Assessment assessment, Character patient, bool player, double now)
    {
        var team = (int)patient.TeamID;
        return ConservationPolicy.ForDispatch(assessment, Observations.Of(patient.ID), (finding, state) => ConservationPolicy.OptionalPaysOff(state, player,
            ActiveCatalog.Interventions.Where(i => i.Treats.Contains(finding.ConditionId)), item => Supplies.Tier(team, item)));
    }

    /// <summary>
    /// Supply census (ADR-0022), once per dispatch: usable units of every catalog item on each team's submarine and the subs docked to it,
    /// counting what the bots and the dead carry. What a living player carries is theirs and never counts.
    /// </summary>
    private void CountSupplies(double now)
    {
        foreach (var team in new[] { CharacterTeamType.Team1, CharacterTeamType.Team2 })
        {
            if (Submarine.MainSubs.ElementAtOrDefault(team == CharacterTeamType.Team1 ? 0 : 1) is not { } sub) continue;
            var crew = Character.CharacterList.Count(c => c.TeamID == team && c.IsHuman && !c.IsDead && !c.Removed);
            var counts = new Dictionary<string, int>();
            foreach (var item in Item.ItemList)
            {
                if (item.Removed) continue;
                var id = item.Prefab.Identifier.Value;
                if (!ItemIds.Contains(id) || ItemFinder.Depleted(item)) continue;
                var holder = ItemFinder.Holder(item);
                if (holder is { IsDead: false } && IsRealPlayer(holder, now)) continue;
                var where = holder?.Submarine ?? item.Submarine;
                if (where is null || where != sub && !sub.IsConnectedTo(where)) continue;
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
            Supplies.Update((int)team, ItemIds, counts, crew, id => itemClasses.GetValueOrDefault(id, SupplyClass.Lifesaving), now);
        }
    }

    /// <summary>Supply conservation (ADR-0022): updates the findings held back and reacts to their transitions.</summary>
    private void Observe(Character character, Assessment assessment, PatientSnapshot? previous, double now)
    {
        if (!Runtime.Options.Conserve)
        {
            Observations.Forget(character.ID);
            return;
        }
        var player = IsRealPlayer(character, now);
        foreach (var change in Observations.Update(assessment, previous, player, ActiveCatalog.Observations, now))
        {
            var what = $"{change.ConditionId} on {change.Site}";
            switch (change.Event)
            {
                case ObservationEvent.Started:
                    Trace.Add(character.ID, character.ID, $"observation pending: {what} ({change.Reason})");
                    break;
                case ObservationEvent.Confirmed:
                    Trace.Add(character.ID, character.ID, $"observing: {what} ({change.Reason})");
                    if (player && ActiveCatalog.Observations.FirstOrDefault(o => o.ConditionId == change.ConditionId)?.PlayerNotice is { } notice
                        && NoticeSpeaker(character) is { } speaker)
                        Speech.MinorFinding(speaker, character, notice);
                    break;
                case ObservationEvent.Ended when change.Reason == "resolved":
                    if (change.WasObserving) Trace.Add(character.ID, character.ID, $"observation ended: {what} healed");
                    break;
                case ObservationEvent.Ended:
                    Trace.Add(character.ID, character.ID, $"observation ended: {what} ({change.Reason})");
                    // Back to the usual care: whoever found nothing to do looks again now, not after the 30 s memory.
                    Failures.ForgetPatient(FailureKind.NothingActionable, character.ID);
                    Unactionable.Forget(character.ID);
                    break;
            }
        }
    }

    /// <summary>
    /// NTCS Bot Logistics: who looks after whom. Normally a team its own; but inside an outpost our crew and the outpost's people are one
    /// care team, so the wounded brought to an outpost are treated by its medics (and our medics there help its people).
    /// </summary>
    internal static int CareTeam(Character c) =>
        // A prisoner of the escort mission, cuffed or down: he must arrive alive, whatever he did before.
        NtcsLogistics.Prisoners.Tame(c) && c.Submarine == Submarine.MainSub ? (int)CharacterTeamType.Team1 :
        // An outsider who fights our crew: nobody's patient (NtcsLogistics.Foes).
        c.TeamID == CharacterTeamType.FriendlyNPC && NtcsLogistics.Foes.Is(c) ? -1000 - c.ID
        : c.Submarine is { } in_ && (in_.Info.IsOutpost || in_ == Submarine.MainSub && DockedAtOutpost())
        && c.TeamID is CharacterTeamType.Team1 or CharacterTeamType.FriendlyNPC
            ? (int)CharacterTeamType.FriendlyNPC
        // A friendly NPC aboard our own sub (an RKKF man come to help, or rescued) is one of us for care: our medics treat him, and an
        // RKKF medic who came over treats our wounded.
        : c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine is { } on && on == Submarine.MainSub
            ? (int)CharacterTeamType.Team1
        : (int)c.TeamID;

    /// <summary>
    /// Our sub docked at an outpost: then our sub and the outpost are one care team — the outpost's medics come aboard for our wounded
    /// (and ours may help theirs). Cached for a second; CareTeam is asked for every character many times a frame.
    /// </summary>
    private static bool DockedAtOutpost()
    {
        if (Timing.TotalTime - dockedCheckedAt < 1) return dockedAtOutpost;
        dockedCheckedAt = Timing.TotalTime;
        return dockedAtOutpost = Submarine.MainSub is { } us && us.DockedTo.Any(d => d.Info.IsOutpost);
    }

    private static double dockedCheckedAt = double.MinValue;
    private static bool dockedAtOutpost;

    /// <summary>The team's medic (or acting medic) closest to the patient and able to act: who tells a player their injury is minor.</summary>
    private static Character? NoticeSpeaker(Character patient) =>
        Character.CharacterList.Where(c => c != patient && c.TeamID == patient.TeamID && c.AIController is HumanAIController && DutyReader.IsMedic(c) && CanAct(c.ID))
            .MinBy(c => (c.WorldPosition.X - patient.WorldPosition.X) * (c.WorldPosition.X - patient.WorldPosition.X)
                + (c.WorldPosition.Y - patient.WorldPosition.Y) * (c.WorldPosition.Y - patient.WorldPosition.Y));

    private void NotePlayerTouches(double now)
    {
        foreach (var character in Character.CharacterList)
            if (character.IsPlayer && character.SelectedCharacter is { } selected) lastPlayerTouch[selected.ID] = now;
    }

    private static IEnumerable<MedicRescueAllObjective> RescueObjectives(HumanAIController ai) =>
        ai.ObjectiveManager.Objectives.Concat(ai.ObjectiveManager.CurrentOrders.Select(o => o.Objective)).OfType<MedicRescueAllObjective>();

    /// <summary>The rescuer carries the item (including in backpacks).</summary>
    private static bool Carries(int medicId, string itemId) =>
        Entity.FindEntityByID((ushort)medicId) is Character { Inventory: { } inventory } && inventory.FindItemByIdentifier(itemId.ToIdentifier(), recursive: true) is not null;

    private static void RefreshTargets(int medicId)
    {
        if (Entity.FindEntityByID((ushort)medicId) is Character { AIController: HumanAIController ai })
            foreach (var rescue in RescueObjectives(ai)) rescue.RefreshTargets();
    }

    /// <summary>Deadline for the evidence of an application: max(4 s, 2 mod cycles).</summary>
    internal static float ExecutionBoundSeconds => Math.Max(MinExecutionBoundSeconds, 2 * (Runtime.Probe?.UpdateIntervalSeconds ?? 2));

    internal void OnCharacterCreated(Character character) => spawnTimes.TryAdd(character.ID, Now);

    /// <summary>The game's CPR compression: a new progress milestone; success also renews the mandate ceiling.</summary>
    internal void OnCpr(Character medic, Character patient, bool success)
    {
        var key = new AssignmentKey(medic.ID, patient.ID);
        if (!sessions.TryGetValue(key, out var session) || session.Outcome is not null) return;
        var now = Now;
        Ownership.ReportProgress(key, $"cpr:{++session.CprPumps}", now);
        if (success) Ownership.ReportTriggered(key, now);
        Trace.Add(medic.ID, patient.ID, success ? "CPR: effective compression" : "CPR: compression had no effect");
    }

    private void RefreshSlice(double now)
    {
        var budget = RefreshPerFrame;
        while (budget > 0 && refreshRequests.TryDequeue(out var id))
            if (Entity.FindEntityByID((ushort)id) is Character requested && Read(requested, now)) budget--;

        var characters = Character.CharacterList;
        for (var scanned = 0; budget > 0 && scanned < characters.Count; scanned++)
        {
            scanIndex = (scanIndex + 1) % characters.Count;
            var character = characters[scanIndex];
            // NTCS Bot Logistics: someone unhurt is read every 3 s, the hurt every 0.5 s. With forty people aboard and in the visiting
            // subs, re-reading everyone twice a second was the medic AI's whole per-frame cost (6–8 ms a second).
            if (board.TryGetValue(character.ID, out var entry)
                && now - entry.Snapshot.Time < (entry.Assessment.Category == TriageCategory.None && entry.Snapshot.Vitals.Conscious ? HealthyRefreshSeconds : RefreshIntervalSeconds)) continue;
            if (Read(character, now)) budget--;
        }
    }

    /// <summary>Reads and assesses the patient now (e.g. immediately before applying), without waiting for the reading slice.</summary>
    internal void RefreshNow(Character character) => Read(character, Now);

    private bool Read(Character character, double now)
    {
        if (!character.IsHuman || character.Removed) return false;
        var snapshot = PatientReader.Read(character, now);
        if (character.IsIncapacitated) lastIncapacitatedAt[character.ID] = now;
        var assessment = Assessor.Assess(snapshot, ActiveCatalog.Conditions, lastArrestAt.TryGetValue(character.ID, out var arrest) ? arrest : null,
            Runtime.Profile is { } profile ? profile.Prognose : null, Runtime.Profile is { } suspension ? suspension.Suspended : null);
        // The last arrest seen gives the fibrillation right after it a post-arrest threat (03 §7).
        if (assessment.Findings.Any(f => f.ConditionId == Runtime.Profile?.ArrestConditionId)) lastArrestAt[character.ID] = now;
        // The patient got worse, fainted or moved between a safe and a dangerous hull: whoever had nothing to do re-evaluates now.
        var known = board.TryGetValue(character.ID, out var previous);
        if (known && Changed(previous.Snapshot, previous.Assessment, snapshot, assessment))
        {
            Failures.ForgetPatient(FailureKind.NothingActionable, character.ID);
            Unactionable.Forget(character.ID);
        }
        board[character.ID] = (snapshot, assessment);
        Observe(character, assessment, known ? previous.Snapshot : null, now);
        return true;
    }

    private static bool Changed(PatientSnapshot before, Assessment was, PatientSnapshot after, Assessment now) =>
        now.Category > was.Category || now.MaxThreat > was.MaxThreat + MaterialThreatRise
        || after.Vitals.Conscious != before.Vitals.Conscious || after.Vitals.InUnsafeHull != before.Vitals.InUnsafeHull
        // NTCS Bot Logistics: a new serious finding (the heart stopped again while the breathing was already stopped). Before, the
        // threat stayed "the same" (0.95 → 1), the 30 s memory of "nothing actionable" held, and the patient lay in arrest with nobody
        // at his side for half a minute at every turn — five times, until he died.
        || now.Findings.Any(f => f.Threat >= TreatmentSelector.ImmediateThreat
            && !was.Findings.Any(w => w.ConditionId == f.ConditionId && w.Site == f.Site));

    /// <summary>Registers an applied attempt for the central evidence check.</summary>
    internal void ExpectEvidence(PendingEvidence pending) => pendingEvidence.Add(pending);

    /// <summary>
    /// Checks the evidence of each applied attempt on the board's next reading, with or without a session (02 §6.3).
    /// With no evidence by the deadline, it leaves the list; <see cref="DoseHistory.ExpireUnresolved"/> marks it uncertain.
    /// </summary>
    private void CheckEvidence(double now)
    {
        for (var i = pendingEvidence.Count - 1; i >= 0; i--)
        {
            var pending = pendingEvidence[i];
            var signal = Runtime.DebugNtSilent && Settings.Debug || SnapshotOf(pending.Key.PatientId) is not { } after || after.Time <= pending.AppliedAt
                ? ExecutionSignal.None
                : pending.Chosen.Intervention.Evidence(EvidenceFor(pending, after));
            var id = pending.Chosen.Intervention.Id;
            switch (signal)
            {
                case ExecutionSignal.Triggered:
                    Doses.MarkTriggered(pending.AttemptId, now);
                    Ownership.ReportTriggered(pending.Key, now);
                    Trace.Add(pending.Key.MedicId, pending.Key.PatientId, $"effect confirmed: {id}");
                    break;
                case ExecutionSignal.Failed:
                    Doses.MarkFailed(pending.AttemptId, now);
                    Trace.Add(pending.Key.MedicId, pending.Key.PatientId, $"failed: {id}");
                    break;
                default:
                    if (now - pending.AppliedAt <= ExecutionBoundSeconds) continue;
                    Trace.Add(pending.Key.MedicId, pending.Key.PatientId, $"no evidence: {id} (uncertain)");
                    break;
            }
            pendingEvidence.RemoveAt(i);
        }
    }

    private static EvidenceInput EvidenceFor(PendingEvidence pending, PatientSnapshot after)
    {
        var item = pending.Chosen.Item?.ItemEntityId is { } itemId ? ItemFinder.Resolve(itemId) : null;
        var consumed = item is null || item.Removed || item.Condition <= 0;
        var batteryDrop = item is not null && pending.ChargeBefore is { } charge && Runtime.Inspector?.Charge(item) is { } current ? charge - current : 0;
        return new EvidenceInput(pending.Before, after, pending.Chosen.Site, consumed, batteryDrop);
    }

    private void CheckLiveness()
    {
        if (ModUnresponsive || Doses.ConsecutiveUncertainPatients(usesProfileHandler) < LivenessThreshold) return;
        ModUnresponsive = true;
        ActiveCatalog = ActiveCatalog.WithoutInterventions(i => i.UsesProfileHandler);
        Log.Warn("liveness", "NT unresponsive: 3 consecutive applications without evidence; interventions that depend on the NT handler disabled");
    }

    private static bool CanAct(int medicId) =>
        Entity.FindEntityByID((ushort)medicId) is Character { IsDead: false, IsUnconscious: false, IsIncapacitated: false } medic && medic.Stun <= 0
        && medic.CanInteract && !medic.HasLostAllHands;

    private static bool PatientGone(int patientId) =>
        Entity.FindEntityByID((ushort)patientId) is not Character { Removed: false, IsDead: false };

    private bool StillNeeded(AssignmentKey key) =>
        Entity.FindEntityByID((ushort)key.PatientId) is Character { Removed: false } patient && NeedsCare(patient);

    /// <summary>NTCS Bot Logistics: a treatment ended (medic id, patient id, outcome) — the crew's opinion of the medic hears of it.</summary>
    internal static Action<int, int, SessionOutcome>? Ended;

    private void Close(TreatmentSession session, SessionOutcome outcome)
    {
        session.Outcome = outcome;
        try { Ended?.Invoke(session.Key.MedicId, session.Key.PatientId, outcome); } catch { /* never break the medic over it */ }
        Reservations.ReleaseAll(session.Key);
        if (Entity.FindEntityByID((ushort)session.Key.MedicId) is Character medic)
        {
            if (medic.SelectedCharacter?.ID == session.Key.PatientId) medic.DeselectCharacter();
            FullPhysics.Release(medic);
        }
        Trace.Add(session.Key.MedicId, session.Key.PatientId, $"{outcome.Kind}: {outcome.Reason}");
    }
}
