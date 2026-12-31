using NtcsBotAi.Core;

namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>
/// Surgery, phases A and B (surgery design §5): the findings that only surgery resolves and the recipes that resolve them.
/// Progress comes from NT's steps at the operated site, so any surgeon resumes where the other left off.
/// </summary>
public sealed class SurgeryPack : IProtocolPack
{
    /// <summary>The step exists: the tool acted (NT adds 1 + skill/2).</summary>
    private const float Started = 1;

    /// <summary>Hemostat, retractors, drill, implants, drain and the repairing suture require the previous step ≥ 99.</summary>
    private const float Mature = 99;

    /// <summary>The suture and the drain only cure an affliction with strength ≥ 1 (<c>HF.HasAffliction(…, 1)</c>).</summary>
    private const float Present = 1;

    /// <summary>Internal bleeding that indicates surgery (03 §10) and the level that already threatens life.</summary>
    private const float InternalBleedingIndication = 20;
    private const float InternalBleedingSevere = 40;

    /// <summary>
    /// NTCS Bot Logistics — crush injury: blunt trauma (with internal damage) at 100 or more on one site no longer heals on its own in NT
    /// and keeps the patient's vitality under zero until he dies of it («Сильный ушиб»). Only the tweezers through an open, retracted
    /// site take it down (3–10 a pull). The surgeon pulls until it is under 60, where ice and ointment can finish the work.
    /// </summary>
    private const float CrushIndication = 100;
    private const float CrushDone = 60;
    private const float CrushInternalDone = 50;

    /// <summary>Decompression needle in use (the airway pack's threshold).</summary>
    private const float NeedleActive = 20;

    /// <summary>Gangrene that indicates amputation: necrosis, 15 to 25 vitality per limb (design §10).</summary>
    // NTCS Bot Logistics (Семинар): "гангрену сильнее пятнадцати процентов лечит только ампутация".
    private const float NecroticGangrene = 15;

    /// <summary>Sawed bone at which the suture amputates the limb.</summary>
    private const float Sawn = 100;

    // Threats (03 §7): aorta and carotid bleed 8 internally and 4 in loss every 1 to 3 s; an abandoned incision bleeds and causes shock.
    private const float LethalBleed = 0.95f;
    private const float SevereBleed = 0.85f;
    private const float AbandonedIncision = 0.85f;
    private const float UrgentRepair = 0.6f;
    private const float SkullFracture = 0.5f;
    private const float SpinalInjury = 0.4f;
    private const float NeckFracture = 0.3f;
    private const float DrainNeeded = 0.3f;
    private const float RibFracture = 0.25f;
    private const float Necrosis = 0.4f;

    /// <summary>Infected cavity: antibiotics bring it down only up to this level; from the second one, sepsis comes.</summary>
    private const float CavityAntibioticLimit = 20;
    private const float CavitySepsis = 70;

    // Seconds of expected shock with the patient conscious (design §7.1): the retracted skin maturing, the drill and each consumable
    // applied with the skin retracted.
    private const float RetractShock = 10;
    private const float DrillShock = 7;
    private const float SawShock = 10;
    private const float ConsumableShock = 3;

    private static readonly BodySite[] Extremities = [BodySite.LeftArm, BodySite.RightArm, BodySite.LeftLeg, BodySite.RightLeg];
    private static readonly BodySite[] Limbs = [BodySite.Head, BodySite.Torso, .. Extremities];
    private static readonly string[] Stages = [NtIds.SurgeryIncision, NtIds.ClampedBleeding, NtIds.RetractedSkin, NtIds.DrilledBones, NtIds.SawedBones];

    public string Id => "surgery";

    public IReadOnlyList<string> SurgicalStageIds => Stages;

    public IReadOnlyList<InterventionDef> Interventions => [];

    public IReadOnlyList<ProcedureDef> Procedures => All;

    public IReadOnlyList<ConditionDef> Conditions { get; } =
    [
        // NTCS Bot Logistics: before, a crushed patient lay with «nothing actionable (no findings)» until he died of the bruise.
        new("crush_injury", Tier.C, Limbs, [NtIds.BluntTrauma, NtIds.InternalDamage], (ctx, site) =>
            Crushed(ctx.Patient, site) ? ctx.Patient.Get(NtIds.BluntTrauma, site) + ctx.Patient.Get(NtIds.InternalDamage, site) >= 150 ? SevereBleed : UrgentRepair : 0),
        new("aortic_rupture", Tier.C, [BodySite.Torso], [NtIds.AorticRupture], (ctx, _) => Aorta(ctx.Patient) ? LethalBleed : 0),
        new("internal_bleeding", Tier.C, [BodySite.Torso], [NtIds.InternalBleeding], (ctx, _) =>
            ctx.Patient.Max(NtIds.InternalBleeding) is var v && v >= InternalBleedingIndication ? v >= InternalBleedingSevere ? SevereBleed : UrgentRepair : 0),
        new("carotid_cut", Tier.M, [BodySite.Head], [NtIds.CarotidArterialCut], (ctx, _) => Carotid(ctx.Patient) ? LethalBleed : 0),
        // Tourniquet holding the cut: without repair, the limb necroses.
        new("vascular_repair", Tier.M, Extremities, [NtIds.ArterialCut, NtIds.Tourniqueted], (ctx, site) =>
            ArteryUnderTourniquet(ctx.Patient, site) ? UrgentRepair : 0),
        new("skull_fracture", Tier.D, [BodySite.Head], [NtIds.FracturedSkull], (ctx, _) => ctx.Patient.Max(NtIds.FracturedSkull) >= Present ? SkullFracture : 0),
        new("neck_fracture_surgical", Tier.D, [BodySite.Head], [NtIds.FracturedNeck], (ctx, _) => ctx.Patient.Max(NtIds.FracturedNeck) >= Present ? NeckFracture : 0),
        new("rib_fracture_surgical", Tier.O, [BodySite.Torso], [NtIds.FracturedRibs], (ctx, _) => ctx.Patient.Max(NtIds.FracturedRibs) >= Present ? RibFracture : 0),
        new("spinal_injury", Tier.D, [BodySite.Head], [NtIds.SpinalCordInjury], (ctx, _) => Spinal(ctx.Patient) ? SpinalInjury : 0),
        new("stroke_surgical", Tier.D, [BodySite.Head], [NtIds.Stroke], (ctx, _) => Stroke(ctx.Patient) ? UrgentRepair : 0),
        // NTCS Bot Logistics — the addon «NT Chronic»: an aneurysm seen at 98%, minutes before it bursts; in the head also what it bursts into.
        new("chronic_aorta", Tier.C, [BodySite.Torso], [ChronicPack.Aorta], (ctx, _) => ChronicAorta(ctx.Patient) ? SevereBleed : 0),
        new("chronic_brain", Tier.C, [BodySite.Head], [ChronicPack.Brain, ChronicPack.BrainBleed, ChronicPack.MassiveStroke], (ctx, _) => ChronicBrain(ctx.Patient) ? SevereBleed : 0),
        new("chronic_thrombosis", Tier.C, [BodySite.Torso], [ChronicPack.Ischemia], (ctx, s) => StentThrombosis(ctx.Patient, s) ? SevereBleed : 0),
        new("chronic_ischemia", Tier.O, [BodySite.Torso], [ChronicPack.Ischemia], (ctx, s) => StentNarrowed(ctx.Patient, s) ? SkullFracture : 0),
        new("chronic_lung_clot", Tier.C, [BodySite.Torso], [ChronicPack.LungsId], (ctx, s) => LungClot(ctx.Patient, s) ? SevereBleed : 0),
        new("chronic_leg_clot", Tier.C, [BodySite.LeftLeg, BodySite.RightLeg], [ChronicPack.Clot], (ctx, s) => LegClot(ctx.Patient, s) ? UrgentRepair : 0),
        new("chronic_varices", Tier.C, [BodySite.Torso], [ChronicPack.Varices], (ctx, _) => ctx.Patient.Max(ChronicPack.Varices) >= Present ? SevereBleed : 0),
        new("chronic_block", Tier.C, [BodySite.Torso], [ChronicPack.Block, ChronicPack.Pacemaker], (ctx, _) => Blocked(ctx.Patient) ? SevereBleed : 0),
        // Necrotic limb: amputating avoids losing more vitality (phase B, irreversible; the design requires the indication).
        new("necrosis", Tier.O, Extremities, [NtIds.Gangrene], (ctx, site) => Necrotic(ctx.Patient, site) ? Necrosis : 0),
        // Cardiac tamponade threatens life (NT's default: only the drain during an open surgery cures it); pneumothorax under the needle can wait.
        new("drainage_needed", Tier.R, [BodySite.Torso], [NtIds.NeedleCatheter, NtIds.Pneumothorax, NtIds.Tamponade], (ctx, _) =>
            ctx.Patient.Max(NtIds.Tamponade) >= Present ? UrgentRepair : NeedsDrain(ctx.Patient) ? DrainNeeded : 0),
        // NTCS Bot Logistics — infected abdominal cavity (NT: a torso gunshot of 2+ adds 5 at 50% chance, unless it hit the heart). It grows
        // on its own 0.1–0.4/s eating immunity, from 70% throws sepsis; antibiotics only hold it below 20% and cost the kidneys and liver,
        // so it is not treated with them: washing the open cavity with saline removes it whole, at any level.
        new("infected_cavity", Tier.O, [BodySite.Torso], [NtIds.InfectedCavity], (ctx, _) => ctx.Patient.Max(NtIds.InfectedCavity) switch
        {
            >= CavitySepsis => SevereBleed,
            > CavityAntibioticLimit => UrgentRepair,
            >= Present => DrainNeeded,
            _ => 0,
        }),
        // NTCS Bot Logistics: a lost arm or leg (torn off, or amputated) — replaced with a donor limb or a prosthesis once the patient is stable.
        new("severed_limb", Tier.O, Extremities, [NtIds.SawedBones], (ctx, site) => Severed(ctx.Patient, site) ? RibFracture : 0),
        // NTCS Bot Logistics — third-degree burn (above 50 on a site): Neurotrauma does not heal it on its own nor with the ointment; it
        // infects and brings sepsis fast. Antibiotic glue takes it down 15 at a time (HemorrhagePack); in surgery the elastic bandage
        // (plastiseal) on the retracted skin replaces the skin and removes the whole burn — the steam-scalded mechanics of Legat-3 died untreated.
        new("third_degree_burn", Tier.O, Limbs, [NtIds.Burn], (ctx, site) => ThirdDegree(ctx.Patient, site) ? Necrosis : 0),
        // NTCS Bot Logistics — a dead organ. From 99 Neurotrauma holds it at 100 for good: a dead heart stops within seconds of every shock,
        // dead lungs never breathe; a dead liver or kidneys poison the brain slowly. Only a donor's organ helps.
        new("dead_heart", Tier.C, [BodySite.Torso], ["heartdamage"], (ctx, _) => ctx.Patient.Max("heartdamage") >= DeadOrgan || ChronicPack.NeedsOrgan(ctx.Patient, "heart") ? LethalBleed : 0),
        new("dead_lungs", Tier.R, [BodySite.Torso], ["lungdamage"], (ctx, _) => ctx.Patient.Max("lungdamage") >= DeadOrgan || ChronicPack.NeedsOrgan(ctx.Patient, "lungs") ? LethalBleed : 0),
        new("dead_liver", Tier.O, [BodySite.Torso], ["liverdamage"], (ctx, _) => ChronicPack.NeedsOrgan(ctx.Patient, "liver") ? UrgentRepair : ctx.Patient.Max("liverdamage") >= DeadOrgan ? Necrosis : 0),
        new("dead_kidneys", Tier.O, [BodySite.Torso], ["kidneydamage"], (ctx, _) => ctx.Patient.Max("kidneydamage") >= DeadOrgan ? Necrosis : 0),
        // Open with nothing left to operate on there: the surgeon went down after the repair, or a player abandoned the surgery. Only close.
        new("open_incision", Tier.M, Limbs, Stages, (ctx, site) =>
            Opened(ctx.Patient, site) && !All.Any(p => p.Indicated(ctx.Patient, site)) ? AbandonedIncision : 0),
    ];

    // Failures: scalpel bleeds +15 and lacerates +10; retractors, internal damage +10; drill, burn +12 and damage +10;
    // implants, bleeding and damage +5; suture, internal damage +6. The hemostat and the drain do not test skill.
    private static readonly ProcedureStep Incise = new()
    {
        Id = "incise", Action = StepAction.KitTool, Tools = [NtIds.AdvScalpel], RequiredSkill = 30, FailureHarm = 0.3f,
        Done = (p, s) => p.Get(NtIds.SurgeryIncision, s) >= Started,
    };

    private static readonly ProcedureStep Clamp = new()
    {
        Id = "clamp", Action = StepAction.KitTool, Tools = [NtIds.AdvHemostat], RequiredSkill = 0, FailureHarm = 0,
        Done = (p, s) => p.Get(NtIds.ClampedBleeding, s) >= Started, Ready = (p, s) => p.Get(NtIds.SurgeryIncision, s) >= Mature,
    };

    private static readonly ProcedureStep Retract = new()
    {
        Id = "retract", Action = StepAction.KitTool, Tools = [NtIds.AdvRetractors], RequiredSkill = 30, FailureHarm = 0.2f,
        Done = (p, s) => p.Get(NtIds.RetractedSkin, s) >= Started, Ready = (p, s) => p.Get(NtIds.ClampedBleeding, s) >= Mature,
        ShockSeconds = RetractShock,
    };

    private static readonly ProcedureStep Drill = new()
    {
        Id = "drill", Action = StepAction.KitTool, Tools = [NtIds.SurgicalDrill], RequiredSkill = 45, FailureHarm = 0.3f,
        Done = (p, s) => p.Get(NtIds.DrilledBones, s) >= Started, Ready = Retracted, ShockSeconds = DrillShock,
    };

    // The saw does not mature: each use adds 1 + skill/2 up to 100, and the suture then amputates. Never on the torso.
    private static readonly ProcedureStep Saw = new()
    {
        Id = "saw", Action = StepAction.KitTool, Tools = [NtIds.SurgerySaw], RequiredSkill = 50, FailureHarm = 0.3f,
        Done = (p, s) => p.Get(NtIds.SawedBones, s) >= Sawn, Ready = Retracted, Repeat = true, Progress = (p, s) => p.Get(NtIds.SawedBones, s),
        ShockSeconds = SawShock,
    };

    // Implants, spinal implant and drain have no "done" of their own: they cure the indication, and then the planner closes.
    private static readonly ProcedureStep Implant = new()
    {
        Id = "implant", Action = StepAction.Item, Tools = [NtIds.OsteosynthesisImplants], RequiredSkill = 45, FailureHarm = 0.15f,
        Done = Never, Ready = (p, s) => p.Get(NtIds.DrilledBones, s) >= Mature, ShockSeconds = ConsumableShock,
    };

    private static readonly ProcedureStep SpinalImplant = new()
    {
        Id = "spinal_implant", Action = StepAction.Item, Tools = [NtIds.SpinalImplant], RequiredSkill = 45, FailureHarm = 0.15f,
        Done = Never, Ready = Retracted, ShockSeconds = ConsumableShock,
    };

    private static readonly ProcedureStep Drain = new()
    {
        Id = "drain", Action = StepAction.Item, Tools = [NtIds.Drainage], RequiredSkill = 0, FailureHarm = 0,
        Done = Never, Ready = Retracted, ShockSeconds = ConsumableShock, NeedsAnesthesia = false,
    };

    // NTCS Bot Logistics: the tweezers through the retracted site take 3–10 blunt trauma and internal damage a pull (NT, "surgery" use;
    // each pull adds 5 lacerations, which the closing suture takes care of). Repeats until the site is out of the crush range.
    private static readonly ProcedureStep Debride = new()
    {
        Id = "debride", Action = StepAction.Item, Tools = [NtIds.Tweezers], RequiredSkill = 30, FailureHarm = 0.1f,
        Done = (p, s) => p.Get(NtIds.BluntTrauma, s) < CrushDone && p.Get(NtIds.InternalDamage, s) < CrushInternalDone,
        Ready = Retracted, Repeat = true, Progress = (p, s) => -(p.Get(NtIds.BluntTrauma, s) + p.Get(NtIds.InternalDamage, s)),
        ShockSeconds = ConsumableShock,
    };

    // Closes everything; with the retracted skin mature, it also repairs what the suture cures. Suture and drain do not require the
    // patient to be operable in NT: closing never waits for anesthesia.
    private static readonly ProcedureStep Suture = new()
    {
        Id = "suture", Action = StepAction.Item, Tools = [NtIds.Suture], RequiredSkill = 30, FailureHarm = 0.2f,
        Done = Never, Ready = Retracted, NeedsAnesthesia = false,
    };

    // NT's antiseptic sprayer loaded with saline, on the torso with the skin retracted: uses the saline up and washes the cavity
    // ("очистка полости" rises 10/s from max(10, skill/2)); at 100 the infection is gone. Its "done": the washing has started.
    private static readonly ProcedureStep Wash = new()
    {
        Id = "wash_cavity", Action = StepAction.Item, Tools = [NtIds.AntisepticSpray], Content = [NtIds.AntiBloodLoss1], RequiredSkill = 0, FailureHarm = 0,
        Done = (p, s) => p.Get(NtIds.CaviClean, s) > 0 || p.Max(NtIds.InfectedCavity) < Present, Ready = Retracted, ShockSeconds = ConsumableShock,
    };

    // Closes only once the washing has finished (closing while it runs is not covered by NT).
    private static readonly ProcedureStep SutureAfterWash = Suture with
    {
        Id = "suture_after_wash", Ready = (p, s) => Retracted(p, s) && p.Get(NtIds.CaviClean, s) <= 0,
    };

    private static readonly ProcedureStep[] Opening = [Incise, Clamp, Retract];

    // The skin replacement: the elastic bandage (plastiseal) on a site with the skin retracted 99+ takes the whole burn away (NT, up to 200).
    private static readonly ProcedureStep Graft = new()
    {
        Id = "skin_graft", Action = StepAction.Item, Tools = [NtIds.AntiBleeding2], RequiredSkill = 22, FailureHarm = 0.05f,
        Done = (p, s) => !ThirdDegree(p, s), Ready = Retracted, ShockSeconds = ConsumableShock,
    };

    // Limb replacement (Семинар: "после пилы, до швов, можно присоединить новую конечность: донорскую или бионическую"). NT reattaches
    // only on bone sawn to 99+ and with that hand or foot slot free, and then clears the saw; the new limb ends the "severed" reading.
    private static readonly ProcedureStep SawStump = Saw with { Id = "saw_stump", Done = (p, s) => !Severed(p, s) || p.Get(NtIds.SawedBones, s) >= Sawn };

    private static ProcedureStep Attach(string donor, string prosthesis) => new()
    {
        Id = "attach_limb", Action = StepAction.Item, Tools = [donor, prosthesis], RequiredSkill = 40, FailureHarm = 0.1f,
        Done = (p, s) => !Severed(p, s), Ready = (p, s) => p.Get(NtIds.SawedBones, s) >= Mature, ShockSeconds = ConsumableShock,
    };

    private static ProcedureDef ReplaceLimb(BodySite site, string donor, string prosthesis) => new()
    {
        Id = $"replace_limb_{site.ToString().ToLowerInvariant()}", Treats = ["severed_limb"], Site = f => f.Site,
        Indicated = (p, s) => s == site && Severed(p, s), Open = (p, s) => s == site && Opened(p, s),
        Steps = [.. Opening, SawStump, Attach(donor, prosthesis), Suture], RequiredAfflictionIds = [NtIds.SawedBones, .. Stages],
    };

    // The stent, the balloon and the pacemaker go in through the cut alone, no skin retracted: half a minute instead of two, and no shock.
    private static ProcedureStep ThroughCut(string id, string item, Func<PatientSnapshot, BodySite, bool> done) => new()
    {
        Id = id, Action = StepAction.Item, Tools = [item], RequiredSkill = 0, FailureHarm = 0,
        Done = done, Ready = (p, s) => p.Get(NtIds.SurgeryIncision, s) >= Started, NeedsAnesthesia = false,
    };

    private static ProcedureDef Stent(string id, string treats, Func<PatientSnapshot, BodySite, bool> indicated, bool lifeSaving, params string[] afflictions) => new()
    {
        Id = id, Treats = [treats], Site = f => f.Site, LifeSaving = lifeSaving, Indicated = indicated, Open = Opened,
        Steps = [Incise, ThroughCut("stent", MedStent, (p, s) => !indicated(p, s)), Suture], RequiredAfflictionIds = [.. afflictions, .. Stages],
    };

    private const string MedStent = "medstent", Balloon = "endovascballoon", Ballooned = "balloonedaorta";

    private static bool Severed(PatientSnapshot p, BodySite s) => p.Get(NtIds.Severed, s) >= 1;

    private static readonly ProcedureDef[] All =
    [
        new()
        {
            Id = "debride_crush", Treats = ["crush_injury"], Site = f => f.Site, LifeSaving = true, Indicated = Crushed, Open = Opened,
            Steps = [.. Opening, Debride, Suture], RequiredAfflictionIds = [NtIds.BluntTrauma, NtIds.InternalDamage, NtIds.Lacerations, .. Stages],
        },
        Repair("repair_artery", "vascular_repair", ArteryUnderTourniquet, [NtIds.ArterialCut, NtIds.Tourniqueted], lifeSaving: true),
        Repair("repair_carotid", "carotid_cut", At(BodySite.Head, Carotid), [NtIds.CarotidArterialCut], lifeSaving: true),
        // First where there is a balloon and a stent: quicker than the open repair, and the only cure in Neurotrauma's hard mode of the rupture.
        new()
        {
            Id = "stent_rupture", Treats = ["aortic_rupture"], Site = f => f.Site, LifeSaving = true, Indicated = At(BodySite.Torso, Aorta), Open = Opened,
            Steps =
            [
                Incise,
                ThroughCut("balloon", Balloon, (p, _) => p.Max(Ballooned) >= Present || !Aorta(p)),
                ThroughCut("stent", MedStent, (p, _) => !Aorta(p)) with { Ready = (p, _) => p.Max(Ballooned) >= Present },
                Suture,
            ],
            RequiredAfflictionIds = [NtIds.AorticRupture, Ballooned, .. Stages],
        },
        Repair("repair_aorta", "aortic_rupture", At(BodySite.Torso, Aorta), [NtIds.AorticRupture], lifeSaving: true),
        Repair("repair_internal_bleeding", "internal_bleeding", At(BodySite.Torso, InternalBleeding), [NtIds.InternalBleeding], lifeSaving: true),
        Repair("repair_stroke", "stroke_surgical", At(BodySite.Head, Stroke), [NtIds.Stroke], lifeSaving: false),
        // «NT Cardiology»: a stent first, the open operation where there is none.
        Stent("stent_coronary", "chronic_thrombosis", StentThrombosis, lifeSaving: true, ChronicPack.Ischemia),
        Stent("stent_ischemia", "chronic_ischemia", StentNarrowed, lifeSaving: false, ChronicPack.Ischemia),
        Stent("stent_aneurysm", "chronic_aorta", At(BodySite.Torso, ChronicAorta), lifeSaving: true, ChronicPack.Aorta),
        Repair("repair_lung_clot", "chronic_lung_clot", LungClot, [ChronicPack.LungsId], lifeSaving: true),
        Repair("repair_leg_clot", "chronic_leg_clot", LegClot, [ChronicPack.Clot], lifeSaving: true),
        Repair("repair_varices", "chronic_varices", At(BodySite.Torso, p => p.Max(ChronicPack.Varices) >= Present), [ChronicPack.Varices], lifeSaving: true),
        new()
        {
            Id = "pacemaker", Treats = ["chronic_block"], Site = f => f.Site, LifeSaving = true, Indicated = At(BodySite.Torso, Blocked), Open = Opened,
            Steps = [Incise, ThroughCut("pacemaker", ChronicPack.Pacemaker, (p, _) => !Blocked(p)), Suture],
            RequiredAfflictionIds = [ChronicPack.Block, ChronicPack.Pacemaker, .. Stages],
        },
        Repair("repair_aneurysm_aorta", "chronic_aorta", At(BodySite.Torso, ChronicAorta), [ChronicPack.Aorta], lifeSaving: true),
        Repair("repair_aneurysm_brain", "chronic_brain", At(BodySite.Head, ChronicBrain), [ChronicPack.Brain, ChronicPack.BrainBleed, ChronicPack.MassiveStroke], lifeSaving: true),
        new()
        {
            Id = "osteosynthesis", Treats = ["fractured_extremity", "skull_fracture", "neck_fracture_surgical", "rib_fracture_surgical"],
            Site = f => f.Site, Indicated = Fractured, Open = Opened, Steps = [.. Opening, Drill, Implant, Suture],
            RequiredAfflictionIds = [NtIds.FracturedExtremity, NtIds.FracturedSkull, NtIds.FracturedNeck, NtIds.FracturedRibs, .. Stages],
        },
        new()
        {
            Id = "spinal_implant", Treats = ["spinal_injury"], Site = f => f.Site, Indicated = At(BodySite.Head, Spinal), Open = Opened,
            Steps = [.. Opening, SpinalImplant, Suture], RequiredAfflictionIds = [NtIds.SpinalCordInjury, .. Stages],
        },
        new()
        {
            Id = "drain_chest", Treats = ["drainage_needed"], Site = f => f.Site, LifeSaving = true, Indicated = At(BodySite.Torso, NeedsDrain), Open = Opened,
            Steps = [.. Opening, Drain, Suture], RequiredAfflictionIds = [NtIds.NeedleCatheter, NtIds.Pneumothorax, NtIds.Tamponade, .. Stages],
        },
        Transplant("heart", "dead_heart", vital: true),
        Transplant("lungs", "dead_lungs", vital: true),
        Transplant("liver", "dead_liver", vital: false),
        Transplant("kidney", "dead_kidneys", vital: false),
        ReplaceLimb(BodySite.RightArm, "rarm", "rarmp"),
        ReplaceLimb(BodySite.LeftArm, "larm", "larmp"),
        ReplaceLimb(BodySite.RightLeg, "rleg", "rlegp"),
        ReplaceLimb(BodySite.LeftLeg, "lleg", "llegp"),
        new()
        {
            Id = "cavity_wash", Treats = ["infected_cavity"], Site = f => f.Site, LifeSaving = true,
            Indicated = At(BodySite.Torso, p => p.Max(NtIds.InfectedCavity) >= Present), Open = Opened,
            Steps = [.. Opening, Wash, SutureAfterWash], RequiredAfflictionIds = [NtIds.InfectedCavity, NtIds.CaviClean, .. Stages],
        },
        new()
        {
            Id = "skin_graft", Treats = ["third_degree_burn"], Site = f => f.Site, LifeSaving = true, Indicated = ThirdDegree, Open = Opened,
            Steps = [.. Opening, Graft, Suture], RequiredAfflictionIds = [NtIds.Burn, .. Stages],
        },
        new()
        {
            Id = "amputation", Treats = ["necrosis"], Site = f => f.Site, Irreversible = true, Indicated = Necrotic, Open = Opened,
            Steps = [.. Opening, Saw, Suture], RequiredAfflictionIds = [NtIds.Gangrene, .. Stages],
        },
        new()
        {
            Id = "close_incision", Treats = ["open_incision"], Site = f => f.Site, LifeSaving = true, Indicated = Never, Open = Opened,
            Steps = [Suture], RequiredAfflictionIds = Stages,
        },
    ];

    /// <summary>From here Neurotrauma holds an organ at 100: it does not heal any more.</summary>
    private const float DeadOrgan = 99;

    // Neurotrauma: the scalpel's organ cut on the retracted torso frees the organ («removed» for a dead one, «swap» for one still living),
    // the transplant takes its place, the suture closes. The cut is a mode of the scalpel, no item of its own: the scalpel stands beside it.
    private static ProcedureDef Transplant(string organ, string treats, bool vital)
    {
        var (id, cut) = organ switch { "lungs" => ("lung", "organscalpel_lungs"), "kidney" => ("kidney", "organscalpel_kidneys"), _ => (organ, "organscalpel_" + organ) };
        string damage = id + "damage", removed = id + "removed", swap = id + "swap";
        bool Dead(PatientSnapshot p) => p.Max(damage) >= DeadOrgan || ChronicPack.NeedsOrgan(p, organ);
        bool Free(PatientSnapshot p) => p.Max(removed) >= 1 || p.Max(swap) >= 1;
        return new ProcedureDef
        {
            Id = "transplant_" + organ, Treats = [treats], Site = f => f.Site, LifeSaving = vital, ReplacesVitalOrgan = vital, Irreversible = true,
            Indicated = At(BodySite.Torso, Dead), Open = Opened,
            Steps =
            [
                .. Opening,
                new ProcedureStep
                {
                    Id = "cut_" + organ, Action = StepAction.KitTool, Tools = [cut, NtIds.AdvScalpel], RequiredSkill = 40, FailureHarm = 0.2f,
                    Done = (p, _) => Free(p), Ready = Retracted, ShockSeconds = ConsumableShock,
                },
                new ProcedureStep
                {
                    Id = "implant_" + organ, Action = StepAction.Item, Tools = [id + "transplant_q1"], RequiredSkill = 40, FailureHarm = 0.1f,
                    Done = (p, _) => !Dead(p), Ready = (p, s) => Retracted(p, s) && Free(p), ShockSeconds = ConsumableShock,
                },
                Suture,
            ],
            RequiredAfflictionIds = [damage, removed, swap, .. Stages],
        };
    }

    /// <summary>Open → suture with the retracted skin mature, which repairs and closes.</summary>
    private static ProcedureDef Repair(string id, string treats, Func<PatientSnapshot, BodySite, bool> indicated, string[] afflictions, bool lifeSaving) => new()
    {
        Id = id, Treats = [treats], Site = f => f.Site, LifeSaving = lifeSaving, Indicated = indicated, Open = Opened,
        Steps = [.. Opening, Suture], RequiredAfflictionIds = [.. afflictions, .. Stages],
    };

    /// <summary>A whole-body affliction operated on at the limb NT indicates.</summary>
    private static Func<PatientSnapshot, BodySite, bool> At(BodySite site, Func<PatientSnapshot, bool> present) => (p, s) => s == site && present(p);

    private static bool Never(PatientSnapshot p, BodySite s) => false;
    private static bool Opened(PatientSnapshot p, BodySite s) => Stages.Any(id => p.Get(id, s) > 0);
    private static bool Retracted(PatientSnapshot p, BodySite s) => p.Get(NtIds.RetractedSkin, s) >= Mature;

    private static bool Crushed(PatientSnapshot p, BodySite s) => p.Get(NtIds.BluntTrauma, s) >= CrushIndication;

    /// <summary>A third-degree burn: above 50 on the site (Neurotrauma's own threshold, burnmanager).</summary>
    private static bool ThirdDegree(PatientSnapshot p, BodySite s) => p.Get(NtIds.Burn, s) > 50;

    private static bool Necrotic(PatientSnapshot p, BodySite s) => s.IsExtremity() && p.Get(NtIds.Gangrene, s) >= NecroticGangrene;
    private static bool ArteryCut(PatientSnapshot p, BodySite s) => p.Get(NtIds.ArterialCut, s) >= Present;

    /// <summary>Arterial repair is for a cut already held by the tourniquet; without it, tourniquet first (and an open site is closed first).</summary>
    private static bool ArteryUnderTourniquet(PatientSnapshot p, BodySite s) => ArteryCut(p, s) && p.Get(NtIds.Tourniqueted, s) >= 1;
    private static bool Carotid(PatientSnapshot p) => p.Max(NtIds.CarotidArterialCut) >= Present;
    private static bool Aorta(PatientSnapshot p) => p.Max(NtIds.AorticRupture) >= Present;
    private static bool InternalBleeding(PatientSnapshot p) => p.Max(NtIds.InternalBleeding) >= InternalBleedingIndication;
    private static bool Stroke(PatientSnapshot p) => p.Max(NtIds.Stroke) >= Present
        // «NT Cardiology»: an irreversible stroke holds it there, whatever is sewn.
        && !(p.Max(ChronicPack.MassiveStroke) > 0 && ChronicPack.Lost(p));
    private static bool ChronicAorta(PatientSnapshot p) => p.Max(ChronicPack.Aorta) >= ChronicPack.SeenAt;
    private static bool ChronicBrain(PatientSnapshot p) =>
        p.Max(ChronicPack.Brain) >= ChronicPack.SeenAt || p.Max(ChronicPack.BrainBleed) >= Present
        // Irreversible: the sutures do nothing any more.
        || p.Max(ChronicPack.MassiveStroke) >= Present && !ChronicPack.Lost(p);

    /// <summary>Not while streptokinase works on the clot by itself (and would bleed the cut); a site already open is gone through with.</summary>
    private static bool Cuttable(PatientSnapshot p, BodySite s) => !ChronicPack.Dissolving(p) || Opened(p, s);
    private static bool StentThrombosis(PatientSnapshot p, BodySite s) => s == BodySite.Torso && ChronicPack.Thrombosed(p) && Cuttable(p, s);
    private static bool StentNarrowed(PatientSnapshot p, BodySite s) => s == BodySite.Torso && ChronicPack.Narrowed(p) && Cuttable(p, s);
    private static bool LungClot(PatientSnapshot p, BodySite s) => s == BodySite.Torso && ChronicPack.LungClot(p) && Cuttable(p, s);
    private static bool LegClot(PatientSnapshot p, BodySite s) => ChronicPack.LegClot(p, s) && Cuttable(p, s);
    private static bool Blocked(PatientSnapshot p) => p.Max(ChronicPack.Block) >= ChronicPack.FaintsFrom && p.Max(ChronicPack.Pacemaker) <= 0;
    private static bool Spinal(PatientSnapshot p) => p.Max(NtIds.SpinalCordInjury) >= Present;
    // Tamponade: nothing but the drain cures it, so it never waited for a needle (which treats only the pneumothorax). Pneumothorax: the needle first.
    private static bool NeedsDrain(PatientSnapshot p) =>
        p.Max(NtIds.Tamponade) >= Present || p.Max(NtIds.NeedleCatheter) > NeedleActive && p.Max(NtIds.Pneumothorax) >= Present;

    /// <summary>The implants cure the fracture of the operated limb; the body's, only at the indicated limb (skull and neck on the head, ribs on the torso).</summary>
    private static bool Fractured(PatientSnapshot p, BodySite s) => s switch
    {
        BodySite.Head => p.Max(NtIds.FracturedSkull) >= Present || p.Max(NtIds.FracturedNeck) >= Present,
        BodySite.Torso => p.Max(NtIds.FracturedRibs) >= Present,
        _ => p.Get(NtIds.FracturedExtremity, s) >= Present,
    };
}
