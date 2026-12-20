using Barotrauma;
using Barotrauma.Plugins;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Console command <c>ntcsbotai</c>: <c>status</c>, <c>why</c>, <c>patient</c> and, with <c>ntcsbotai.debug</c> on, <c>debug throw</c> and <c>debug nt-silent</c>.</summary>
internal static class Commands
{
    private const string Name = "ntcsbotai";

    /// <summary>More than the circuit breaker limit (20 in 60 s): enough to degrade.</summary>
    private const int DebugThrowCount = 25;

    // The game calls the handler without try/catch: an exception here would bring the client down.
    internal static void Register(IDebugConsole console) =>
        console.RegisterCommand(Name, "ntcsbotai status | why \"<bot>\" | patient \"<name>\" | debug throw | debug nt-silent (with ntcsbotai.debug on)", CommandFlags.None,
            args => Guard.Run("command", () => Run(console, args)));

    internal static void Unregister(IDebugConsole console) => console.DeregisterCommand(Name);

    private static void Run(IDebugConsole console, string[] args)
    {
        switch (args)
        {
            case ["status"]:
                foreach (var line in StatusLines()) console.NewMessage(line);
                break;
            case ["patient", .. var patientName] when patientName.Length > 0:
                foreach (var line in PatientLines(string.Join(' ', patientName))) console.NewMessage(line);
                break;
            case ["why", .. var name] when name.Length > 0:
                foreach (var line in WhyLines(string.Join(' ', name))) console.NewMessage(line);
                break;
            case ["debug", "nt-silent"] when Settings.Debug && !Runtime.IsMultiplayerClient:
                Runtime.DebugNtSilent = !Runtime.DebugNtSilent;
                console.NewMessage($"NtcsBotAi: NT evidence {(Runtime.DebugNtSilent ? "ignored (nt-silent on)" : "considered again")}");
                break;
            case ["debug", "throw"] when Settings.Debug && !Runtime.IsMultiplayerClient:
                for (var i = 0; i < DebugThrowCount; i++)
                    Guard.Run("debug", () => throw new InvalidOperationException("test exception (ntcsbotai debug throw)"));
                break;
            default:
                console.NewMessage(Settings.Debug ? "Usage: ntcsbotai status | why \"<bot>\" | patient \"<name>\" | debug throw | debug nt-silent" : "Usage: ntcsbotai status | why \"<bot>\" | patient \"<name>\"");
                break;
        }
    }

    private static List<string> StatusLines()
    {
        var lines = new List<string> { $"v{NtcsBotAiPlugin.Version} ({NtcsBotAiPlugin.Side})" };
        if (Runtime.IsMultiplayerClient)
        {
            lines.Add("inactive on this client: in multiplayer, NtcsBotAi runs on the server");
            return lines;
        }

        lines.Add($"active: {(Runtime.Active ? "yes" : "no")}; degraded: {(Runtime.Degraded ? $"yes ({Runtime.DegradedReason})" : "no")}");
        lines.Add($"settings: enabled {YesNo(Settings.Enabled)}, non-medics {YesNo(Settings.Options.NonMedicLifeSaving)}, self-care {YesNo(Settings.Options.SelfCare)}, conserve {YesNo(Settings.Options.Conserve)}, speech {YesNo(Settings.Speech)}, debug {YesNo(Settings.Debug)}");
        lines.AddRange(Runtime.Probe?.DiagnosticLines() ?? ["probe: absent"]);
        lines.Add(Runtime.Surgery is { } surgery ? $"surgery: {(surgery.Available ? "available" : "unavailable")} ({surgery.Status})" : "surgery: absent");
        if (Runtime.Profile is { } profile)
            lines.Add(Readiness.PackageEnabled(profile.ContentPackageName, out var version)
                ? $"profile: {profile.ContentPackageName} {version}" : $"profile: {profile.ContentPackageName} is not active");
        var bots = Runtime.InjectedBots.Count == 0 ? "none" : string.Join(", ", Runtime.InjectedBots);
        lines.Add($"injection: {Runtime.FactoryHits} objectives since load; bots: {bots}");
        if (Runtime.Round is not { } round)
        {
            lines.Add("round: none");
            return lines;
        }
        var mandates = round.Ownership.Mandates.Select(m => $"{Trace.NameOf(m.Key.MedicId)} → {Trace.NameOf(m.Key.PatientId)}{(m.Suspended ? " (suspended)" : "")}").ToList();
        lines.Add($"ownership: {(mandates.Count == 0 ? "none" : string.Join("; ", mandates))}");
        var assigned = round.Assignments.Select(a => $"{Trace.NameOf(a.Key)} ← {Trace.NameOf(a.Value)}").ToList();
        lines.Add($"assignments: {(assigned.Count == 0 ? "none" : string.Join("; ", assigned))}");
        if (round.ActingMedics.Count > 0)
            lines.Add($"acting medic: {string.Join(", ", round.ActingMedics.Values.Select(Trace.NameOf))}");
        var disabled = round.Report.DisabledConditions.Concat(round.Report.DisabledInterventions).ToList();
        lines.Add($"catalog: {round.ActiveCatalog.Interventions.Count} active interventions{(disabled.Count == 0 ? "" : $"; disabled: {string.Join(", ", disabled)}")}");
        if (round.ModUnresponsive) lines.Add("NT unresponsive: interventions that depend on the NT handler disabled");
        if (Settings.Options.Conserve)
            foreach (var team in new[] { CharacterTeamType.Team1, CharacterTeamType.Team2 })
            {
                var stock = round.Supplies.Of((int)team).ToList();
                if (stock.Count == 0) continue;
                var short_ = stock.Where(s => s.Tier != SupplyTier.Plenty).Select(s => $"{s.ItemId} {s.Count} ({s.Tier.ToString().ToLowerInvariant()})").ToList();
                lines.Add($"supplies, {team}: {(short_.Count == 0 ? "all plenty" : string.Join(", ", short_))}");
            }
        if (Runtime.DebugNtSilent) lines.Add("debug: nt-silent on (evidence ignored)");
        lines.Add($"average tick: {round.AverageTickMs:0.000} ms");
        return lines;
    }

    /// <summary>The patient's readings, findings, category, last selection and dose attempts.</summary>
    private static string YesNo(bool value) => value ? "yes" : "no";

    internal static List<string> PatientLines(string name)
    {
        var patient = Character.CharacterList.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (patient is null) return [$"character \"{name}\" not found"];
        if (Runtime.Round is not { } round || round.AssessmentOf(patient.ID) is not { } assessment) return ["no patient reading this round"];
        var lines = new List<string> { $"{patient.Name}: category {assessment.Category}, max threat {assessment.MaxThreat:0.00}" };
        if (assessment.Prognosis is { SecondsToDeath: < float.PositiveInfinity } prognosis)
            lines.Add($"prognosis: death in ~{prognosis.SecondsToDeath:0} s untreated; reversing takes ~{prognosis.ReversalSeconds:0} s{(prognosis.Expectant ? "; expectant (attended after the salvageable)" : "")}");
        var readings = assessment.Snapshot.Readings.Where(r => r.Strength >= 0.1f).OrderBy(r => r.Site).Select(r => $"{r.Id} {r.Strength:0.#} ({r.Site})");
        lines.Add($"readings: {string.Join(", ", readings)}");
        foreach (var finding in assessment.Findings) lines.Add($"finding: {finding.ConditionId} on {finding.Site}, threat {finding.Threat:0.00} ({finding.Tier})");
        foreach (var state in round.Observations.Of(patient.ID).Values)
            lines.Add($"{(state.Status == ObservationStatus.Pending ? "observation pending" : "observing")}: {state.ConditionId} on {state.Site} for "
                + $"{RoundCoordinator.Now - state.Since:0} s ({state.Reason})"
                + (state.SavedSeconds > 0 ? $"; treating would save ~{state.SavedSeconds / 60:0.0} min" : ""));
        if (round.LastSelection.TryGetValue(patient.ID, out var selection))
        {
            lines.Add($"last choice: {(selection.Chosen is { } c ? $"{c.Intervention.Id} on {c.Site}, score {c.Score:0.000}" : "none")}");
            foreach (var (id, reason) in selection.Rejected.Distinct().Take(6)) lines.Add($"rejected: {id} ({reason})");
        }
        foreach (var session in round.Sessions.Where(x => x.Outcome is null && x.Key.PatientId == patient.ID && x.Surgery is not null))
        {
            var surgery = session.Surgery!;
            var plan = round.ActiveCatalog.FindProcedure(surgery.ProcedureId) is { } procedure ? ProcedurePlanner.Next(procedure, assessment.Snapshot, surgery.Site) : default;
            lines.Add($"surgery: {surgery.ProcedureId} on {surgery.Site} by {Trace.NameOf(session.Key.MedicId)}; next step {plan.Step?.Id ?? "-"} ({plan.Kind})"
                + (surgery.Closing is { } closing ? $"; closing: {closing}" : "") + (surgery.PausedStages is not null ? "; paused (player)" : ""));
        }
        if (round.LastProcedureSelection.TryGetValue(patient.ID, out var procedures))
            foreach (var (id, reason) in procedures.Rejected.Distinct().Take(4)) lines.Add($"surgery declined: {id} ({reason})");
        foreach (var attempt in round.Doses.For(patient.ID).TakeLast(6))
            lines.Add($"attempt: {attempt.InterventionId} on {attempt.Site}, {attempt.State}, recorded at {attempt.RecordedAt:0.0} s");
        return lines;
    }

    /// <summary>The open session and the bot's last 10 decisions.</summary>
    internal static List<string> WhyLines(string name)
    {
        var bot = Character.CharacterList.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (bot is null) return [$"character \"{name}\" not found"];
        if (Runtime.Round is not { } round) return ["no round in progress"];
        var lines = new List<string> { $"{bot.Name}:" };
        if (bot.AIController is HumanAIController ai)
        {
            var manager = ai.ObjectiveManager;
            foreach (var rescue in manager.Objectives.Concat(manager.CurrentOrders.Select(o => o.Objective)).OfType<MedicRescueAllObjective>().Distinct())
                lines.Add($"instance: {(rescue.IsOrderInstance ? "order" : "autonomous")}, priority {rescue.Priority:0}, canonical {(rescue.IsCanonical ? "yes" : "no")}");
            lines.Add($"mandate: {DutyReader.Mandate(bot, manager)}");
        }
        foreach (var s in round.Sessions.Where(s => s.Key.MedicId == bot.ID && s.Outcome is null))
            lines.Add($"session: {Trace.NameOf(s.Key.PatientId)}, step {s.Step}, ownership {(round.Ownership.IsOwner(s.Key) ? "yes" : "no")}");
        lines.AddRange(round.Trace.ForMedic(bot.ID).TakeLast(10));
        return lines;
    }
}
