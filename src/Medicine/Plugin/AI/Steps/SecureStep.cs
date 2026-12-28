using System.Collections.Immutable;
using Barotrauma;
using Barotrauma.Items.Components;
using NtcsBotAi.Core;
using Microsoft.Xna.Framework;

namespace NtcsBotAi;

/// <summary>
/// Secures the incapacitated patient before treating (same logic as the base game's rescue). Suit without oxygen: puts in the tank
/// at hand; with no tank and air to breathe, removes the suit; otherwise, after the drag, fetches a tank from the submarine.
/// Dangerous hull: drags the patient to the safest one nearby.
/// </summary>
internal sealed class SecureStep : IStepHandler
{
    /// <summary>Below this the hull is dangerous (same cutoff as the base game).</summary>
    private const float UnsafeHullSafety = 40;

    private const float PatientReach = 100;

    /// <summary>How many connections away to search for a safe hull.</summary>
    private const int SafeHullSearchDepth = 5;

    /// <summary>Water on the floor, in %, that already drowns someone lying unconscious.</summary>
    private const float ProneWaterPercent = 10;

    /// <summary>After securing, how often to check the site again (water may rise).</summary>
    internal const double SecureRetrySeconds = 15;

    /// <summary>Ratio of Farseer's ConvertUnits (simulation units → display units), which NTCS Bot AI Support does not reference.</summary>
    private const float SimToDisplayUnits = 100;
    private const float ProgressBucket = 100;

    /// <summary>Hull oxygen from which the base game removes the patient's empty suit.</summary>
    private const float BreathableOxygen = 30;

    private const string OxygenTankId = "oxygentank";

    /// <summary>After a fetch with no tank, how long to wait before trying again.</summary>
    private const double SuitRetrySeconds = 30;

    /// <summary>Minimum charge, in %, of the tank fetched from the submarine.</summary>
    private const float MinTankPercent = 10;

    public SessionStep Step => SessionStep.Secure;

    /// <summary>Patient oxygen below which the suit without air already suffocates them, conscious or not.</summary>
    private const float SuffocatingOxygen = 50;

    /// <summary>Incapacitated patient in a dangerous hull, or suffocating in a suit without oxygen.</summary>
    internal static bool Needed(Character medic, Character patient) =>
        patient != medic && (Incapacitated(patient) && (HullUnsafe(medic, patient) || ToMedbay(medic, patient) || ToTable(medic, patient)) || SuitNeedsHelp(patient));

    // NTCS Bot Logistics — not breathing and no BVM to breathe for him: NT's operating table ventilates everyone within 200 of it
    // ("artificialventilation"). Without it the oxygen falls 15 a second, CPR and the AED only restart a heart that stops again, and
    // the brain dies — the last fight: five AED shocks in four minutes in the control room, no table, no BVM, and the patient died.
    // So he is dragged next to the nearest working table first, even in cardiac arrest (CPR there, not here). Gives up for two minutes
    // after a failed carry.
    private const float TableNear = 150;
    private const double TableGiveUpSeconds = 120;
    private static readonly Dictionary<ushort, double> tableGiveUp = new();

    private static float Strength(Character c, string id) => c.CharacterHealth.GetAfflictionStrengthByIdentifier(id.ToIdentifier());

    /// <summary>Breathing stopped and nothing breathes for him.</summary>
    internal static bool Unventilated(Character patient) =>
        Strength(patient, "respiratoryarrest") > 0.1f && Strength(patient, "artificialventilation") <= 0.1f;

    /// <summary>A BVM with a tank that still has gas, anywhere on the submarine.</summary>
    private static bool BvmReady(Submarine sub) => Scan().Bvms.Any(i => i.Submarine == sub && !i.Removed
        && i.OwnInventory?.AllItems.Any(t => t.Prefab.Identifier.Value is "oxygentank" or "oxygenitetank" && t.Condition > 0) == true);

    private static Item? Table(Character patient) => patient.Submarine is not { } sub ? null : Scan().Tables
        .Where(i => i.Submarine == sub && !i.Removed && i.Condition > 0)
        .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, patient.WorldPosition)).FirstOrDefault();

    // The BVMs and operating tables of the level, gathered once a second (not the whole item list at every check).
    private static (double At, List<Item> Bvms, List<Item> Tables) scan = (-1, [], []);
    private static (double At, List<Item> Bvms, List<Item> Tables) Scan()
    {
        var now = Timing.TotalTime;
        if (scan.At >= 0 && now - scan.At < 1 && now >= scan.At) return scan;
        var operatingTable = "operatingtable".ToIdentifier();
        var bvms = new List<Item>();
        var tables = new List<Item>();
        foreach (var i in Item.ItemList)
        {
            if (i.Removed) continue;
            if (i.Prefab.Identifier == "bvm") bvms.Add(i);
            else if (i.HasTag(operatingTable)) tables.Add(i);
        }
        return scan = (now, bvms, tables);
    }

    private static bool ToTable(Character medic, Character patient) =>
        !NtcsLogistics.PlayerSurgery.On(patient) && Unventilated(patient) && patient.Submarine is { } sub && medic.Submarine == sub && !BvmReady(sub)
        && !(tableGiveUp.TryGetValue(patient.ID, out var until) && RoundCoordinator.Now < until)
        && Table(patient) is { } table && Vector2.Distance(table.WorldPosition, patient.WorldPosition) > TableNear;

    private static StepResult DragToTable(StepContext ctx)
    {
        var patient = ctx.Patient;
        var table = Table(patient)!;
        FullPhysics.Hold(ctx.Medic);
        if (ctx.Medic.SelectedCharacter != patient)
        {
            if (!ctx.Medic.CanInteractWith(patient)) return ReachPatient(ctx);
            if (NtcsLogistics.Beds.InBed(patient)) NtcsLogistics.Beds.Release(patient);
            ctx.Medic.SelectCharacter(patient);
            ctx.Round.Trace.Add(ctx.Medic.ID, patient.ID, $"secure: not breathing, no BVM — carry to the operating table ({table.CurrentHull?.DisplayName})");
            return StepResult.Running();
        }
        ctx.Round.Ownership.ReportProgress(ctx.Session.Key, $"vent-table:{(int)(Vector2.Distance(ctx.Medic.WorldPosition, table.WorldPosition) / ProgressBucket)}", ctx.Now);
        var walk = ctx.RunChild($"goto-vent-table:{table.ID}", () => new AIObjectiveGoTo(table, ctx.Medic, ctx.Manager, repeat: false,
            getDivingGearIfNeeded: true, ctx.PriorityModifier, minimumCloseEnoughDistance: 100));
        if (walk == ChildState.Running) return StepResult.Running();
        ctx.CancelChildren();
        // Left next to the table (not in it): CPR and the AED still reach him there, and the table already breathes for him.
        ctx.Medic.DeselectCharacter();
        if (walk == ChildState.Failed || Vector2.Distance(table.WorldPosition, patient.WorldPosition) > TableNear)
        {
            tableGiveUp[patient.ID] = RoundCoordinator.Now + TableGiveUpSeconds;
            ctx.Round.Trace.Add(ctx.Medic.ID, patient.ID, "secure: could not bring him to the operating table");
        }
        else ctx.Round.Trace.Add(ctx.Medic.ID, patient.ID, "secure: next to the operating table — ventilated");
        return StepResult.Running();
    }

    // NTCS Bot Logistics (Семинар медслужбы): someone unconscious is carried to the medbay first and treated there; the conscious are
    // treated where they are. Not in cardiac arrest (CPR cannot wait for the walk), not when the medbay itself is dangerous, and
    // after a failed carry (no path, patient left behind) the patient is treated where he lies for two minutes.
    private const double MedbayGiveUpSeconds = 120;
    private const float ArrestFrom = 0.1f;
    private static readonly Dictionary<ushort, double> medbayGiveUp = new();

    internal static Hull? Medbay(Character medic, Character patient)
    {
        if (patient.Submarine is not { } sub || sub != Submarine.MainSub || medic.Submarine != sub) return null;
        if (medbayGiveUp.TryGetValue(patient.ID, out var until) && RoundCoordinator.Now < until) return null;
        // NTCS Bot Logistics: the room of the trade (reanimation, surgery, trauma), where the sub has one; else the medbay.
        if (MedicTeam.RoomFor(medic, patient, surgery: false, Runtime.Round) is not { } medbay) return null;
        return UnsafeFor(patient, medbay, here: false) ? null : medbay;
    }

    private static bool ToMedbay(Character medic, Character patient) =>
        !NtcsLogistics.PlayerSurgery.On(patient) && patient.CharacterHealth.GetAfflictionStrengthByIdentifier("cardiacarrest".ToIdentifier()) < ArrestFrom
        && Medbay(medic, patient) is { } medbay && patient.CurrentHull is not null && MedicTeam.ShouldCarry(patient, medbay);

    /// <summary>Carrying him was given up a moment ago (<see cref="GiveUpMedbay"/>): dispatch must not call for a carrier either.</summary>
    internal static bool CarryGivenUp(Character patient) => medbayGiveUp.TryGetValue(patient.ID, out var until) && RoundCoordinator.Now < until;

    private static void GiveUpMedbay(Character patient) => medbayGiveUp[patient.ID] = RoundCoordinator.Now + MedbayGiveUpSeconds;

    /// <summary>Time to secure: danger outside the wait after an attempt, or suit without air (the criterion of the fetch step and of surgery).</summary>
    internal static bool Due(StepContext ctx) =>
        Needed(ctx.Medic, ctx.Patient) && (!ctx.Session.Secured || ctx.Now >= ctx.Session.SecureRetryAt) || SuitNeedsAir(ctx);

    /// <summary>Suit without oxygen with the patient unconscious or already suffocating, outside the wait after a fetch with no tank.</summary>
    internal static bool SuitNeedsAir(StepContext ctx) =>
        ctx.Patient != ctx.Medic && ctx.Now >= ctx.Session.SuitRetryAt && SuitNeedsHelp(ctx.Patient);

    // Under NT, a patient in fibrillation counts as awake in the base game and does not remove the suit alone: falling oxygen is enough.
    private static bool SuitNeedsHelp(Character patient) =>
        SuitWithoutOxygen(patient) is not null && (Incapacitated(patient) || patient.Oxygen < SuffocatingOxygen);

    /// <summary>With the coordinator's tolerance: a patient in arrest does not leave the step just because they "woke up" for a moment.</summary>
    private static bool Incapacitated(Character patient) =>
        Runtime.Round?.RecentlyIncapacitated(patient, RoundCoordinator.Now) ?? patient.IsIncapacitated;

    public void Enter(StepContext ctx)
    {
        ctx.Session.SafeHullId = null;
        ctx.Session.UnreachableHulls.Clear();
        ctx.Session.FetchingTank = false;
        ctx.Session.SecureSince = ctx.Now;
        ctx.Session.SecureFromHull = ctx.Patient.CurrentHull?.ID;
    }

    /// <summary>
    /// NTCS Bot Logistics: carrying that has not moved him out of his room in 15 s (a bed that would not let go, a doorway, a path the
    /// game keeps losing) is given up — he is treated where he lies, and nobody tries to carry him for two minutes. Rosina Hoffman lay
    /// seven minutes while one medic after another stood over her in this step and timed out, until she died.
    /// </summary>
    private const double CarryStallSeconds = 15;

    public StepResult Tick(StepContext ctx)
    {
        if (!Needed(ctx.Medic, ctx.Patient))
            return StepResult.Advance(SessionStep.Acquire, $"patient in a safe place (incapacitated {Incapacitated(ctx.Patient)}, suit without air {SuitWithoutOxygen(ctx.Patient) is not null}, oxygen {ctx.Patient.Oxygen:0})");
        var session = ctx.Session;
        var suit = SuitWithoutOxygen(ctx.Patient);

        // Fetching the tank takes the medic away from the patient: continues before anything that would bring the medic back.
        if (session.FetchingTank) return FetchTank(ctx, suit);
        // The clock of the stall watchdog runs from reaching him, not from setting out.
        if (ctx.Medic.SelectedCharacter != ctx.Patient && !ctx.Medic.CanInteractWith(ctx.Patient)) { session.SecureSince = ctx.Now; return ReachPatient(ctx); }
        if (ctx.Now - session.SecureSince > CarryStallSeconds && suit is null && !HullUnsafe(ctx.Medic, ctx.Patient)
            && ctx.Patient.CurrentHull?.ID == session.SecureFromHull)
        {
            GiveUpMedbay(ctx.Patient);
            tableGiveUp[ctx.Patient.ID] = RoundCoordinator.Now + TableGiveUpSeconds;
            ctx.CancelChildren();
            if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
            return StepResult.Advance(SessionStep.Acquire, $"carry stalled {CarryStallSeconds:0} s — treating where he lies");
        }

        if (suit is not null)
        {
            if ((FindOxygenTank(ctx.Patient) ?? FindOxygenTank(ctx.Medic)) is { } tank
                && !ctx.Round.Failures.Has(FailureMemory.UnreachableItem(ctx.Medic.ID, tank.ID), ctx.Now)
                && SwapTank(ctx, suit, tank) is { } swapping) return swapping;
            // As in the base game: with no tank at hand and air to breathe, the empty suit only suffocates the patient.
            if (BreathableWithoutGear(ctx.Patient))
            {
                suit.Drop(ctx.Medic);
                ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"{suit.Name} without oxygen removed");
                return StepResult.Running();
            }
        }

        if (Incapacitated(ctx.Patient) && ToTable(ctx.Medic, ctx.Patient)) return DragToTable(ctx);

        // Drags to a safer hull; when there is none (or the drag ended), the current one stays. The game only drags
        // someone who is unconscious.
        if (Incapacitated(ctx.Patient) && (HullUnsafe(ctx.Medic, ctx.Patient) || ToMedbay(ctx.Medic, ctx.Patient))
            && session.SafeHullId != ctx.Patient.CurrentHull?.ID) return Drag(ctx);

        // NTCS Bot Logistics: already in his room but on the floor (brought in, or taken off the bed for CPR and the heart going again):
        // onto a free bed here.
        if (Incapacitated(ctx.Patient) && !HullUnsafe(ctx.Medic, ctx.Patient) && ctx.Patient.CurrentHull is { } here
            && here == Medbay(ctx.Medic, ctx.Patient) && MedicTeam.ShouldCarry(ctx.Patient, here) && LayOnBed(ctx, here) is { } laying) return laying;

        if (suit is not null)
        {
            session.FetchingTank = true;
            return FetchTank(ctx, suit);
        }
        return StepResult.Advance(SessionStep.Acquire, "no safer hull nearby");
    }

    public void Exit(StepContext ctx)
    {
        ctx.Session.Secured = true;
        ctx.Session.SecureRetryAt = ctx.Now + SecureRetrySeconds;
        FullPhysics.Release(ctx.Medic);
        ctx.CancelChildren();
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
    }

    private static StepResult ReachPatient(StepContext ctx) =>
        ctx.RunChild("goto-patient-secure", () =>
                new AIObjectiveGoTo(ctx.Patient, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier) { CloseEnough = PatientReach }) switch
        {
            ChildState.Failed => StepResult.Fail("unreachable to secure"),
            // Arrived, but the patient moved out of reach (e.g. floating): the next call creates another walk.
            ChildState.Completed => Restart(ctx),
            _ => StepResult.Running(),
        };

    private static StepResult Restart(StepContext ctx)
    {
        ctx.CancelChildren();
        return StepResult.Running();
    }

    /// <summary>Puts into the suit the tank that is already with the patient or the medic; null when finished (successfully or not).</summary>
    private static StepResult? SwapTank(StepContext ctx, Item suit, Item tank)
    {
        if (suit.GetComponent<ItemContainer>() is not { } container) return null;
        AIController.UnequipEmptyItems(ctx.Medic, suit);
        var refill = ctx.RunChild($"oxygen:{tank.ID}", () => new AIObjectiveContainItem(ctx.Medic, tank, container, ctx.Manager));
        if (refill == ChildState.Running) return StepResult.Running();
        if (refill == ChildState.Completed)
        {
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, "suit tank swapped");
            return StepResult.Running();
        }
        // Does not try the same tank again so soon: moves on to removing the suit, dragging or fetching another tank.
        ctx.Round.Failures.Remember(FailureMemory.UnreachableItem(ctx.Medic.ID, tank.ID), ctx.Now, FailureMemory.TtlSeconds);
        ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, "could not swap the suit tank");
        return null;
    }

    /// <summary>No tank at hand and no air to breathe without the suit: fetches a tank from the submarine (the game's fetch does not take from anyone).</summary>
    private static StepResult FetchTank(StepContext ctx, Item? suit)
    {
        var session = ctx.Session;
        if (suit?.GetComponent<ItemContainer>() is not { } container)
        {
            // The suit gained oxygen or left the patient.
            session.FetchingTank = false;
            return StepResult.Running();
        }
        if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
        // Each new 1 m band of the path is a milestone, so the fetch does not expire from "no progress".
        ctx.Round.Ownership.ReportProgress(session.Key, $"tank:{(int)(ctx.Medic.WorldPosition.X / ProgressBucket)}:{(int)(ctx.Medic.WorldPosition.Y / ProgressBucket)}", ctx.Now);
        var fetch = ctx.RunChild($"oxygen-fetch:{suit.ID}", () => new AIObjectiveContainItem(ctx.Medic, Tags.OxygenSource, container, ctx.Manager, ctx.PriorityModifier)
        {
            // Never a suit's tank (nor the medic's own, who would be left without air).
            ignoredContainerIdentifiers = ImmutableHashSet.Create(Tags.DivingGear),
            ConditionLevel = MinTankPercent,
        });
        if (fetch == ChildState.Running) return StepResult.Running();
        session.FetchingTank = false;
        if (fetch == ChildState.Completed)
        {
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, "suit tank swapped (fetched from the submarine)");
            return StepResult.Running();
        }
        Speech.MissingItem(ctx.Medic, OxygenTankId);
        session.SuitRetryAt = ctx.Now + SuitRetrySeconds;
        return StepResult.Advance(SessionStep.Acquire, "no oxygen tank for the suit");
    }

    private static StepResult Drag(StepContext ctx)
    {
        // Far from the players the rescuer is in simplified physics and cannot drag: full physics until leaving the step.
        FullPhysics.Hold(ctx.Medic);
        // NTCS Bot Logistics: lying on a bed that holds him — off the bed first, or he cannot be carried.
        if (NtcsLogistics.Beds.InBed(ctx.Patient)) NtcsLogistics.Beds.Release(ctx.Patient);
        var session = ctx.Session;
        // Before starting, the medic enters the patient's hull: "go to the safe hull" finishes as soon as the medic is
        // inside, and from outside the door the drag ended immediately, without moving the patient.
        if (session.SafeHullId is null && ctx.Patient.CurrentHull is { } patientHull && ctx.Medic.CurrentHull != patientHull)
        {
            if (ctx.Medic.SelectedCharacter == ctx.Patient) ctx.Medic.DeselectCharacter();
            var enter = ctx.RunChild($"enter:{patientHull.ID}", () =>
                new AIObjectiveGoTo(patientHull, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier));
            // If unable to enter, treats where the patient is.
            if (enter == ChildState.Failed) session.SafeHullId = patientHull.ID;
            return StepResult.Running();
        }
        if (ctx.Medic.SelectedCharacter != ctx.Patient)
        {
            ctx.Medic.SelectCharacter(ctx.Patient);
            return StepResult.Running();
        }

        if (session.SafeHullId is null)
        {
            var medbay = ToMedbay(ctx.Medic, ctx.Patient) ? Medbay(ctx.Medic, ctx.Patient) : null;
            if (medbay is not null && session.UnreachableHulls.Contains(medbay.ID)) medbay = null;
            var target = medbay ?? NearestSafeHull(ctx.Medic, ctx.Patient, session.UnreachableHulls) ?? ctx.Patient.CurrentHull;
            session.SafeHullId = target?.ID;
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"secure: carry to {target?.DisplayName}");
        }
        if (Entity.FindEntityByID((ushort)session.SafeHullId!.Value) is not Hull safeHull)
        {
            session.SafeHullId = ctx.Patient.CurrentHull?.ID;
            return StepResult.Running();
        }

        // The destination became dangerous on the way (fire, breach): picks another.
        if (safeHull != ctx.Patient.CurrentHull && UnsafeFor(ctx.Patient, safeHull, here: false))
        {
            ctx.CancelChildren();
            session.SafeHullId = null;
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"secure: {safeHull.DisplayName} became dangerous, another destination");
            return StepResult.Running();
        }
        var bucket = (int)(Vector2.Distance(ctx.Medic.WorldPosition, safeHull.WorldPosition) / ProgressBucket);
        ctx.Round.Ownership.ReportProgress(session.Key, $"secure:{bucket}", ctx.Now);
        var drag = ctx.RunChild($"goto-safe:{safeHull.ID}", () => new AIObjectiveGoTo(safeHull, ctx.Medic, ctx.Manager, repeat: false, getDivingGearIfNeeded: true, ctx.PriorityModifier));
        // No path to this destination (locked door), tries the next safe one; with none, or if the medic arrived and the patient was left
        // behind, the patient's hull counts as safe, as in the base game.
        if (drag == ChildState.Failed && safeHull == MedicTeam.RoomFor(ctx.Medic, ctx.Patient, false, ctx.Round)) GiveUpMedbay(ctx.Patient);
        if (drag == ChildState.Failed && safeHull != ctx.Patient.CurrentHull && session.UnreachableHulls.Add(safeHull.ID))
        {
            ctx.CancelChildren();
            session.SafeHullId = null;
            ctx.Round.Trace.Add(ctx.Medic.ID, ctx.Patient.ID, $"secure: no path to {safeHull.DisplayName}, another destination");
            return StepResult.Running();
        }
        if (drag != ChildState.Running)
        {
            // NTCS Bot Logistics: brought into the room unconscious — onto a free bed there, so he does not lie on the floor.
            if (safeHull == ctx.Patient.CurrentHull && LayOnBed(ctx, safeHull) is { } laying) return laying;
            // Arrived but the patient did not come along: no more carrying to the medbay for a while, treat him here.
            if (safeHull != ctx.Patient.CurrentHull && safeHull == MedicTeam.RoomFor(ctx.Medic, ctx.Patient, false, ctx.Round)) GiveUpMedbay(ctx.Patient);
            session.SafeHullId = ctx.Patient.CurrentHull?.ID;
        }
        return StepResult.Running();
    }

    /// <summary>
    /// NTCS Bot Logistics: lays an unconscious patient on a free bed (or operating table) of the room: walks there still dragging him and
    /// selects the bed, which takes him in (<see cref="NtcsLogistics.Beds"/>). <c>null</c> when done or when there is no bed.
    /// </summary>
    private static StepResult? LayOnBed(StepContext ctx, Hull room)
    {
        var patient = ctx.Patient;
        if (!Incapacitated(patient) || NtcsLogistics.Beds.InBed(patient) || NtcsLogistics.Beds.FreeIn(room) is not { } bed) return null;
        if (ctx.Medic.SelectedCharacter != patient)
        {
            if (!ctx.Medic.CanInteractWith(patient)) return null;
            ctx.Medic.SelectCharacter(patient);
        }
        var walk = ctx.RunChild($"goto-bed:{bed.ID}", () => new AIObjectiveGoTo(bed, ctx.Medic, ctx.Manager, repeat: false,
            getDivingGearIfNeeded: false, ctx.PriorityModifier, minimumCloseEnoughDistance: 100));
        if (walk == ChildState.Running) return StepResult.Running();
        if (walk == ChildState.Completed) bed.GetComponent<Barotrauma.Items.Components.Controller>()?.Select(ctx.Medic);
        ctx.Medic.DeselectCharacter();
        ctx.Round.Trace.Add(ctx.Medic.ID, patient.ID, NtcsLogistics.Beds.InBed(patient) ? $"laid on {bed.Name} in {room.DisplayName}" : $"could not lay on {bed.Name}");
        return null;
    }

    /// <summary>Air to breathe without a suit: no lethal pressure, no fire, oxygen at 30% or above (the base game's cutoff) and head out of the water.</summary>
    private static bool BreathableWithoutGear(Character patient) =>
        patient.CurrentHull is { } hull && hull.LethalPressure <= 0 && hull.FireSources.Count == 0 && hull.OxygenPercentage >= BreathableOxygen
        && !patient.AnimController.HeadInWater;

    private static bool HullUnsafe(Character medic, Character patient) => medic.Submarine is not null && UnsafeHere(patient);

    /// <summary>The patient's hull is dangerous for someone lying in it (the same criterion as the <c>unsafe_unconscious</c> finding).</summary>
    internal static bool UnsafeHere(Character patient) => patient.CurrentHull is { } hull && UnsafeFor(patient, hull, here: true);

    // Base game factors (CalculateHullSafety, private) calculated for the patient. The safety cache does not work: the medic's
    // holds the medic's own value (in a suit, the hull without oxygen looks safe) and the unconscious patient's never expires.
    private static bool UnsafeFor(Character patient, Hull hull, bool here)
    {
        // A suit without oxygen does not protect: the patient will have to remove it to breathe.
        var pressureProof = patient.IsProtectedFromPressure && SuitWithoutOxygen(patient) is null;
        if ((hull.LethalPressure > 0 && !pressureProof) || hull.FireSources.Count > 0) return true;
        // Unconscious and lying down: the base game formula (made for someone swimming to the surface) accepted half a hull of
        // water. Here, without a suit, head in the water, water on the floor or a hull that floods by nature (ballast, bilge, airlock)
        // is already danger; the destination must be dry.
        if (!pressureProof && (hull.IsWetRoom || hull.WaterPercentage >= ProneWaterPercent || here && patient.AnimController.HeadInWater)) return true;
        var oxygen = !patient.NeedsOxygen || patient.CharacterHealth.OxygenLowResistance >= 1 ? 1 : MathHelper.Lerp(0.39f, 1, MathUtils.InverseLerp(30, 70, hull.OxygenPercentage));
        var water = pressureProof ? 1 : MathHelper.Lerp(1, 0.2f, hull.WaterVolume / hull.Volume);
        return oxygen * water * 100 < UnsafeHullSafety;
    }

    // Instead of the base game's FindBestHull: it evaluates safety for the medic and shares its search state with the medic's own flight.
    // As there, hulls too low for the medic standing and those wet by nature (ballast, bilge,
    // airlock), which fill with water, are left out.
    private static Hull? NearestSafeHull(Character medic, Character patient, IReadOnlySet<int> unreachable)
    {
        var minHeight = medic.AnimController.ColliderHeightFromFloor * SimToDisplayUnits * 2;
        return patient.CurrentHull?.GetConnectedHulls(includingThis: false, SafeHullSearchDepth)
            .Where(h => !unreachable.Contains(h.ID) && !h.IsWetRoom && h.Rect.Height >= minHeight && !UnsafeFor(patient, h, here: false))
            // NTCS Bot Logistics: the guardhouse last — Mckinley Carey was carried into the «Концлагерь» as the nearest dry room.
            .OrderBy(h => h == NtcsLogistics.Brig.Room() ? 1 : 0)
            .ThenBy(h => Vector2.DistanceSquared(h.WorldPosition, patient.WorldPosition)).FirstOrDefault();
    }

    /// <summary>Worn diving suit without any charged oxygen source.</summary>
    internal static Item? SuitWithoutOxygen(Character patient)
    {
        if (!HumanAIController.HasItem(patient, Tags.HeavyDivingGear, out var suits, requireEquipped: true)
            && !HumanAIController.HasItem(patient, Tags.LightDivingGear, out suits, requireEquipped: true)) return null;
        return suits.FirstOrDefault(s => s.OwnInventory?.AllItems.Any(i => i.HasTag(Tags.OxygenSource) && i.ConditionPercentage > 0) != true);
    }

    /// <summary>Charged tank that is not inside a suit.</summary>
    private static Item? FindOxygenTank(Character character) =>
        character.Inventory.FindItem(i => i.HasTag(Tags.OxygenSource) && i.ConditionPercentage > 1
            && !(i.ParentInventory?.Owner is Item owner && owner.HasTag(Tags.DivingGear)), recursive: true);
}
