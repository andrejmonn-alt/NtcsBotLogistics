using Barotrauma;
using NtcsBotAi.Core;
using NtcsBotAi.Profiles.Neurotrauma;

namespace NtcsBotAi;

/// <summary>The three medical trades (NTCS Bot Logistics). A medic may hold several.</summary>
[Flags]
internal enum MedicRole { None = 0, Resus = 1, Surgeon = 2, Trauma = 4, All = Resus | Surgeon | Trauma }

/// <summary>
/// NTCS Bot Logistics: the medical team. Each medic bot of a crew takes a trade once and keeps it; the trades are dealt again only when
/// the number of medics on duty changes (one falls, one comes to, one is hired):
/// <list type="bullet">
/// <item>one medic — all three: he is reanimator, surgeon and traumatologist at once;</item>
/// <item>two — the more skilled is surgeon and traumatologist, the other reanimator and traumatologist;</item>
/// <item>three — surgeon (the most skilled), reanimator, traumatologist; a fourth and fifth — traumatologist, then reanimator.</item>
/// </list>
/// The reanimator keeps the heart, the breath and the blood (CPR, defibrillator, adrenaline, BVM, transfusion, needle) and runs to a light
/// case when the traumatologist is busy; the surgeon operates, and takes other work only when nobody else is free — dropping it the moment
/// an operation waits; the traumatologist carries everyone to the room he needs and takes everything else (bleeding, wounds, fractures,
/// burns, pain). A patient of another trade is handed over to a free medic of it (<c>AcquireStep.Handover</c>). Dispatch spreads the medics over the
/// patients first — each to the one whose trade he holds; only a medic left with nobody of his own joins another for his part, and only
/// at a patient in danger (<see cref="RoundCoordinator"/>'s assists), so the surgeon is not torn from the table by every stop of the
/// heart. A patient as bad or worse with nobody takes that spare hand away at once. Each trade has its room where the sub has one (a hull named
/// «реанимация», «хирургия», «травматология»), otherwise everything is done in the medbay.
/// </summary>
internal static class MedicTeam
{
    private static readonly Dictionary<int, MedicRole> roles = new();
    private static readonly Dictionary<int, string> signatures = new();
    private static readonly Dictionary<(Catalog, MedicRole), Catalog> catalogs = new();

    /// <summary>Conditions of the reanimator: the heart, the breath, the blood, the brain.</summary>
    private static readonly HashSet<string> ResusConditions =
    [
        NtIds.ArrestCondition, "fibrillation", "increased_heart_rate", "blood_loss", "pneumothorax", "tamponade", "respiratory_arrest",
        "low_pressure", "heart_attack", "transfusion_shock", "brain_injury",
        "pulmonary_embolism", "pulmonary_edema",   // the addon «NTCS Thermal»: a clot or water in the lungs
        // the addon «NTCS Hematology»: the blood itself
        "anemia", "low_platelets", "low_clotting", "low_fibrinogen", "high_potassium", "low_potassium", "low_calcium", "acidosis",
        "diluted_blood", "thrombosis", "heparin_overdose", "dic", "great_bleed",
    ];

    internal static MedicRole Of(int medicId) => roles.TryGetValue(medicId, out var r) ? r : MedicRole.All;

    internal static bool Has(int medicId, MedicRole role) => (Of(medicId) & role) != 0;

    /// <summary>Medics on duty of the team (bots by job, alive, on their feet).</summary>
    private static List<Character> OnDuty(int team)
    {
        // At a station its own medics are of the same care, but not of our service: with them counted in, the trades and the rooms of ours were
        // dealt to «Lynwood Breeki — хирург», and our surgeon sat in somebody else's.
        var all = Medics(team);
        var ours = all.Where(NtcsLogistics.Ustav.IsOurCrew).ToList();
        return ours.Count > 0 ? ours : all;
    }

    private static List<Character> Medics(int team) => Character.CharacterList
        .Where(c => !c.IsDead && !c.Removed && c.IsBot && !c.IsIncapacitated && c.AIController is HumanAIController && DutyReader.IsMedicByJob(c)
            && RoundCoordinator.CareTeam(c) == team)
        .ToList();

    internal static int Count(int team) => roles.Count(r => Entity.FindEntityByID((ushort)r.Key) is Character c && RoundCoordinator.CareTeam(c) == team);

    /// <summary>At each dispatch: deals the trades again when the team's medics on duty changed.</summary>
    internal static void Refresh(RoundCoordinator round)
    {
        foreach (var team in Character.CharacterList.Where(c => c.IsBot && DutyReader.IsMedicByJob(c)).Select(RoundCoordinator.CareTeam).Distinct().ToList())
        {
            var medics = OnDuty(team);
            // The trades the players took for themselves are not dealt to the bots.
            var taken = NtcsLogistics.MedicChoice.Taken(team);
            var signature = string.Join(",", medics.Select(m => m.ID).OrderBy(i => i)) + "|" + (int)taken;
            if (signatures.TryGetValue(team, out var old) && old == signature) continue;
            var previousCount = old?.Split('|')[0].Split(',', StringSplitOptions.RemoveEmptyEntries).Length ?? -1;
            var sameTaken = old?.EndsWith("|" + (int)taken, StringComparison.Ordinal) == true;
            signatures[team] = signature;
            // The same number with one replaced (fell and another got up at once): the newcomer takes the free trade, the others keep theirs.
            var kept = previousCount == medics.Count && medics.Count > 0 && sameTaken
                ? medics.Where(m => roles.ContainsKey(m.ID)).ToDictionary(m => (int)m.ID, m => roles[m.ID]) : null;
            foreach (var id in roles.Keys.Where(id => Entity.FindEntityByID((ushort)id) is not Character c || RoundCoordinator.CareTeam(c) == team).ToList())
                roles.Remove(id);
            var ordered = medics.OrderByDescending(DutyReader.MedicalSkillOf).ThenBy(m => m.ID).ToList();
            var deal = Deal(ordered.Count, taken);
            if (kept is not null)
            {
                var free = deal.Where(r => !kept.ContainsValue(r)).ToList();
                foreach (var m in ordered)
                    roles[m.ID] = kept.TryGetValue(m.ID, out var r) ? r : free.Count > 0 ? Take(free) : MedicRole.Trauma;
            }
            else
                for (var i = 0; i < ordered.Count; i++) roles[ordered[i].ID] = deal[i];
            foreach (var m in ordered)
            {
                round.Trace.Add(m.ID, m.ID, $"medical team: {Name(roles[m.ID])} ({ordered.Count} on duty)");
                if (previousCount != -1 || medics.Count > 1)
                    NtcsLogistics.Ustav.Report(m, Announce(roles[m.ID], ordered.Count), NtcsLogistics.Channel.Medic,
                        identifier: $"ntcslogistics.medrole.{m.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            }
            if (ordered.Count > 0) NtcsLogistics.Rkkf.Log($"медслужба: {string.Join(", ", ordered.Select(m => $"{m.Name} — {Name(roles[m.ID])}"))}", null);
        }
    }

    private static MedicRole Take(List<MedicRole> free)
    {
        var r = free[0];
        free.RemoveAt(0);
        return r;
    }

    private static List<MedicRole> Deal(int count, MedicRole taken)
    {
        var deal = new List<MedicRole>();
        if (taken != MedicRole.None)
        {
            var free = new[] { MedicRole.Surgeon, MedicRole.Resus, MedicRole.Trauma }.Where(r => (taken & r) == 0).ToList();
            // Players hold all three: the bots help everywhere.
            if (free.Count == 0) deal.AddRange(Enumerable.Repeat(MedicRole.All, count));
            else if (count == 1) deal.Add(free.Aggregate((a, b) => a | b));
            else for (var i = 0; i < count; i++) deal.Add(i < free.Count ? free[i] : free[free.Count - 1 - (i - free.Count) % free.Count]);
            return deal;
        }
        if (count == 1) deal.Add(MedicRole.All);
        else if (count == 2) deal.AddRange([MedicRole.Surgeon | MedicRole.Trauma, MedicRole.Resus | MedicRole.Trauma]);
        else
        {
            deal.AddRange([MedicRole.Surgeon, MedicRole.Resus, MedicRole.Trauma]);
            for (var i = 3; i < count; i++) deal.Add(i % 2 == 1 ? MedicRole.Trauma : MedicRole.Resus);
        }
        return deal;
    }

    internal static string Name(MedicRole r) => r switch
    {
        MedicRole.All => "реаниматолог, хирург и травматолог",
        MedicRole.Resus => "реаниматолог",
        MedicRole.Surgeon => "хирург",
        MedicRole.Trauma => "травматолог",
        MedicRole.Surgeon | MedicRole.Trauma => "хирург и травматолог",
        MedicRole.Resus | MedicRole.Trauma => "реаниматолог и травматолог",
        MedicRole.Resus | MedicRole.Surgeon => "реаниматолог и хирург",
        _ => "медик",
    };

    private static string Announce(MedicRole r, int count) => r switch
    {
        MedicRole.All => "медиков на борту — один я. Беру всё: реанимацию, хирургию, травмы.",
        MedicRole.Resus => $"медиков {count}. Беру реанимацию: сердце, дыхание, кровь.",
        MedicRole.Surgeon => $"медиков {count}. Беру хирургию — оперирую я.",
        MedicRole.Trauma => $"медиков {count}. Беру травмы: кровотечения, раны, переломы.",
        _ => $"медиков {count}. Я — {Name(r)}.",
    };

    // ---------------------------------------------------------------- what each trade does

    /// <summary>The trade an intervention belongs to: the reanimator's (heart, breath, blood) or the traumatologist's (everything else).</summary>
    internal static MedicRole TradeOf(InterventionDef i) => i.Treats.Any(ResusConditions.Contains) ? MedicRole.Resus : MedicRole.Trauma;

    internal static bool Covers(MedicRole role, InterventionDef i) => (role & TradeOf(i)) != 0;

    /// <summary>The catalog restricted to the trades given (cached).</summary>
    internal static Catalog Only(Catalog catalog, MedicRole role)
    {
        if ((role & (MedicRole.Resus | MedicRole.Trauma)) == (MedicRole.Resus | MedicRole.Trauma)) return catalog;
        if (catalogs.TryGetValue((catalog, role), out var c)) return c;
        if (catalogs.Count > 32) catalogs.Clear();
        return catalogs[(catalog, role)] = catalog.WithoutInterventions(i => !Covers(role, i));
    }

    /// <summary>The catalog without the trades given (for an owner whose assistants are at the patient).</summary>
    internal static Catalog Without(Catalog catalog, MedicRole role) => role == MedicRole.None ? catalog : Only(catalog, MedicRole.All & ~role & (MedicRole.Resus | MedicRole.Trauma));

    /// <summary>What the patient needs first: the heart or the breath at stake — the reanimator; a life-saving operation — the surgeon; else the traumatologist.</summary>
    internal static MedicRole NeedOf(Assessment assessment, Catalog catalog)
    {
        // A dead heart is stopped, and no shock keeps it going: with a donor's aboard, it is the surgeon's from the start.
        if (assessment.Findings.Any(f => NtcsLogistics.Donors.CanReplace(f.ConditionId))) return MedicRole.Surgeon;
        if (assessment.Findings.Any(f => f.Threat >= TreatmentSelector.ImmediateThreat && ResusConditions.Contains(f.ConditionId))) return MedicRole.Resus;
        if (assessment.Findings.Any(f => catalog.Procedures.Any(p => p.LifeSaving && p.Treats.Contains(f.ConditionId)))) return MedicRole.Surgeon;
        if (assessment.Findings.Any(f => ResusConditions.Contains(f.ConditionId) && f.Threat >= 0.3f)) return MedicRole.Resus;
        return MedicRole.Trauma;
    }

    /// <summary>
    /// The trade dispatch calls for: the heart stopped — the reanimator; an operation — the surgeon; lying unconscious outside the room he
    /// needs — the traumatologist, who carries everyone; then what the injuries call for.
    /// </summary>
    internal static MedicRole DispatchNeed(Character patient, Assessment assessment, Catalog catalog)
    {
        var clinical = NeedOf(assessment, catalog);
        if (clinical == MedicRole.Surgeon) return clinical;
        if (clinical == MedicRole.Resus && assessment.Findings.Any(f => f.Threat >= TreatmentSelector.ImmediateThreat && ResusConditions.Contains(f.ConditionId))) return clinical;
        return NeedsCarrying(patient, clinical) ? MedicRole.Trauma : clinical;
    }

    /// <summary>Unconscious, heart going, and not yet lying where he should (<see cref="ShouldCarry"/>).</summary>
    private static bool NeedsCarrying(Character patient, MedicRole clinical) =>
        patient.Submarine is { } sub && sub == Submarine.MainSub && !SecureStep.CarryGivenUp(patient) && ShouldCarry(patient, TargetRoom(sub, patient, clinical));

    /// <summary>Operated on this round and still unconscious: after the surgery he goes to the reanimation, to be watched.</summary>
    private static readonly HashSet<int> postOp = new();

    internal static void OperatedOn(Character patient) => postOp.Add(patient.ID);

    /// <summary>Where he should lie: after an operation — the reanimation; otherwise the room of what he needs.</summary>
    private static Hull? TargetRoom(Submarine sub, Character patient, MedicRole clinical) =>
        postOp.Contains(patient.ID) && clinical != MedicRole.Surgeon && Named(sub, ResusRoom) is { } resus ? resus : RoomOf(sub, clinical, patient);

    /// <summary>
    /// Whether to carry him (or lay him down): unconscious, his heart going (a stopped heart is pumped where he lies — in the surgery too,
    /// the reanimator comes to him), and either not in that room yet, or there on the floor with a free bed. Once on a bed he stays — only
    /// the operated is taken on to the reanimation — so a reading wavering between two trades does not carry him back and forth.
    /// </summary>
    internal static bool ShouldCarry(Character patient, Hull? room)
    {
        if (!patient.IsIncapacitated) { postOp.Remove(patient.ID); return false; }
        if (room is null || patient.CharacterHealth.GetAfflictionStrengthByIdentifier("cardiacarrest".ToIdentifier()) >= 0.1f) return false;
        if (NtcsLogistics.Beds.InBed(patient))
            return postOp.Contains(patient.ID) && patient.CurrentHull != room && patient.Submarine is { } sub && room == Named(sub, ResusRoom);
        return patient.CurrentHull != room || NtcsLogistics.Beds.FreeIn(room) is not null;
    }

    private static Hull? RoomOf(Submarine sub, MedicRole need, Character anyone) => (need switch
    {
        MedicRole.Surgeon => Named(sub, SurgeryRoom),
        MedicRole.Resus => Named(sub, ResusRoom),
        _ => Named(sub, TraumaRoom),
    }) ?? NtcsLogistics.Logistics.FindMedbay(anyone);

    /// <summary>A medic of this trade, on duty, with no patient of his own, who could take this one.</summary>
    internal static Character? FreeOf(MedicRole trade, Character medic, Character patient, RoundCoordinator round)
    {
        var team = RoundCoordinator.CareTeam(medic);
        var owners = round.Assignments.Where(a => a.Key != a.Value).Select(a => a.Value).ToHashSet();
        return Character.CharacterList.FirstOrDefault(c => c != medic && c != patient && !c.IsDead && !c.Removed && !c.IsIncapacitated && c.IsBot
            && DutyReader.IsMedicByJob(c) && RoundCoordinator.CareTeam(c) == team && Has(c.ID, trade) && Of(c.ID) != MedicRole.All
            && !owners.Contains(c.ID) && round.AssessmentOf(c.ID)?.Category is not TriageCategory.Immediate
            && !round.Failures.Has(FailureMemory.Unreachable(c.ID, patient.ID), RoundCoordinator.Now)
            && !round.Failures.Has(FailureMemory.Expired(c.ID, patient.ID), RoundCoordinator.Now));
    }

    /// <summary>
    /// A patient elsewhere waiting for this medic's own trade with nobody of it beside him: an operation nobody performs (for a surgeon),
    /// a stopped heart nobody of the reanimation keeps (for a reanimator).
    /// </summary>
    private static readonly Dictionary<(int Medic, int Patient), double> leftFor = new();

    /// <summary>He left his patient for this one (<see cref="PrimaryWaiting"/>): not again for a minute.</summary>
    internal static void LeftFor(Character medic, Character patient) => leftFor[(medic.ID, patient.ID)] = RoundCoordinator.Now;

    private static bool LeftRecently(int medic, int patient) => leftFor.TryGetValue((medic, patient), out var at) && RoundCoordinator.Now - at < 60;

    internal static Character? PrimaryWaiting(Character medic, RoundCoordinator round)
    {
        var role = Of(medic.ID);
        var team = RoundCoordinator.CareTeam(medic);
        foreach (var id in round.BoardIds.ToList())
        {
            if (Entity.FindEntityByID((ushort)id) is not Character p || p.IsDead || p == medic || RoundCoordinator.CareTeam(p) != team) continue;
            if (round.AssessmentOf(id) is not { } a || a.Category == TriageCategory.None) continue;
            // Only one he could actually be given: not a sentenced man, nobody he cannot reach or has nothing for, nobody he left for a
            // minute ago and was not given — Karyn walked off Rosina «к andrejmonn» thirty times over, to a patient dispatch never deals her.
            if (NtcsLogistics.Security.IsSentenced(p) || LeftRecently(medic.ID, id)
                || round.Failures.Has(FailureMemory.Unreachable(medic.ID, id), RoundCoordinator.Now)
                || round.Failures.Has(FailureMemory.NothingActionable(medic.ID, id), RoundCoordinator.Now)
                || round.Failures.Has(FailureMemory.Expired(medic.ID, id), RoundCoordinator.Now)) continue;
            var owner = round.AssignedMedic(id);
            if (owner == medic.ID) continue;
            var need = DispatchNeed(p, a, round.ActiveCatalog);
            var ownerHolds = owner is { } o && o != id && Has(o, need);
            if (need == MedicRole.Surgeon && role.HasFlag(MedicRole.Surgeon) && !ownerHolds && !(owner is { } op && round.Operating(op))) return p;
            if (need == MedicRole.Resus && role.HasFlag(MedicRole.Resus) && a.Category == TriageCategory.Immediate && !ownerHolds
                && (round.AssistedAt(p) & MedicRole.Resus) == 0) return p;
        }
        return null;
    }

    /// <summary>Whether the patient has work of this trade (for an assistant): the reanimator for a real threat, the traumatologist for any of his.</summary>
    internal static bool HasWork(Assessment assessment, Catalog catalog, MedicRole trade) => trade switch
    {
        MedicRole.Resus => assessment.Findings.Any(f => ResusConditions.Contains(f.ConditionId) && f.Threat >= 0.3f
            && catalog.Interventions.Any(i => i.Treats.Contains(f.ConditionId))),
        MedicRole.Trauma => assessment.Findings.Any(f => !ResusConditions.Contains(f.ConditionId) && f.Threat >= 0.15f
            && catalog.Interventions.Any(i => i.Treats.Contains(f.ConditionId) && TradeOf(i) == MedicRole.Trauma)),
        _ => false,
    };

    /// <summary>A surgeon of the team other than this medic, on duty and not at another table.</summary>
    internal static Character? FreeSurgeon(Character medic, Character patient, RoundCoordinator round)
    {
        var team = RoundCoordinator.CareTeam(medic);
        return Character.CharacterList.FirstOrDefault(c => c != medic && c != patient && !c.IsDead && !c.Removed && !c.IsIncapacitated && c.IsBot
            && DutyReader.IsMedicByJob(c) && RoundCoordinator.CareTeam(c) == team && Has(c.ID, MedicRole.Surgeon) && Of(c.ID) != MedicRole.All
            && !round.Operating(c.ID) && !round.Assignments.Any(a => a.Value == c.ID && a.Key != c.ID)
            && round.AssessmentOf(c.ID)?.Category != TriageCategory.Immediate
            && !round.Failures.Has(FailureMemory.Unreachable(c.ID, patient.ID), RoundCoordinator.Now)
            && !round.Failures.Has(FailureMemory.Expired(c.ID, patient.ID), RoundCoordinator.Now));
    }

    // ---------------------------------------------------------------- rooms

    /// <summary>The trauma room by name (the Legat's «Отделение Неотложной Травматологии»), or <c>null</c>: where the dead are brought.</summary>
    internal static Hull? TraumaRoomOf(Submarine sub) => Named(sub, TraumaRoom);

    /// <summary>The reanimation by name (the Legat's «Реанимация»), or <c>null</c>.</summary>
    internal static Hull? ResusRoomOf(Submarine sub) => Named(sub, ResusRoom);

    /// <summary>The surgery by name, or <c>null</c>.</summary>
    internal static Hull? SurgeryRoomOf(Submarine sub) => Named(sub, SurgeryRoom);

    /// <summary>One of the medical department's rooms by name (reanimation, surgery, trauma).</summary>
    internal static bool IsMedicalRoom(Hull? hull) => hull?.Submarine is { } sub && (hull == Named(sub, ResusRoom) || hull == Named(sub, SurgeryRoom) || hull == Named(sub, TraumaRoom));

    private static readonly string[] ResusRoom = ["реаним", "resus", "icu", "intensive"];
    private static readonly string[] SurgeryRoom = ["хирург", "операц", "surg", "operat"];
    private static readonly string[] TraumaRoom = ["травм", "trauma", "неотлож", "emergency"];

    private static Hull? Named(Submarine sub, string[] words) => Hull.HullList.FirstOrDefault(h => h.Submarine == sub
        && words.Any(w => (h.RoomName ?? "").Contains(w, StringComparison.OrdinalIgnoreCase) || h.DisplayName.Value.Contains(w, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// The room for this patient with this medic: the surgeon's patient — the surgery, the reanimator's — the reanimation, the
    /// traumatologist's — the trauma room; where the sub has none of them, the medbay.
    /// </summary>
    internal static Hull? RoomFor(Character medic, Character patient, bool surgery, RoundCoordinator? round)
    {
        if (Submarine.MainSub is not { } sub) return null;
        // By what the patient needs, whoever carries him; after an operation, the reanimation.
        // A surgeon who is operating on him, or whose patient needs the operation, keeps him in the surgery: the heart stopping
        // mid-operation is the reanimator's to fix at the table, not a reason to carry him off (Melany Rolfe, 13:28).
        var operating = round is not null && (round.Operating(medic.ID) || round.AssignedMedic(patient.ID) == medic.ID && Has(medic.ID, MedicRole.Surgeon)
            && round.AssessmentOf(patient.ID) is { } sa && NeedOf(sa, round.ActiveCatalog) is MedicRole.Surgeon or MedicRole.Resus
            && sa.Findings.Any(f => round.ActiveCatalog.Procedures.Any(p => p.LifeSaving && p.Treats.Contains(f.ConditionId))));
        var need = surgery || operating ? MedicRole.Surgeon
            : round?.AssessmentOf(patient.ID) is { } a ? NeedOf(a, round.ActiveCatalog) : MedicRole.Trauma;
        return TargetRoom(sub, patient, need);
    }

    /// <summary>For a helper dragging someone without a medic: the reanimation for one with a stopped heart or no breath, else the trauma room, else the medbay.</summary>
    internal static Hull? RoomForDown(Character patient)
    {
        if (Submarine.MainSub is not { } sub) return null;
        var round = Runtime.Round;
        var need = round?.AssessmentOf(patient.ID) is { } a ? NeedOf(a, round.ActiveCatalog) : MedicRole.Trauma;
        return TargetRoom(sub, patient, need);
    }

    internal static void Reset()
    {
        postOp.Clear();
        leftFor.Clear();
        roles.Clear();
        signatures.Clear();
        catalogs.Clear();
    }

    internal static IEnumerable<string> Describe() => roles.Select(r => $"{(Entity.FindEntityByID((ushort)r.Key) as Character)?.Name ?? r.Key.ToString()}: {Name(r.Value)}");
}
