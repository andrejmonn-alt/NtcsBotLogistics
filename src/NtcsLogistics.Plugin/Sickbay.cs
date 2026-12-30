using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The wounded, by the medical service's seminar («Вступление и самопомощь», «Травматолог», triage after an attack):
/// <list type="bullet">
/// <item>Self-help first: a bleeding wound gets a bandage, an arterial bleed on an arm or leg a tourniquet — from his own pockets.</item>
/// <item>Signs that cannot wait (arterial bleeding; pale — much blood lost or pressure halved; breathing trouble, air in the chest;
/// bleeding in the chest or belly; head injury with headache and confusion; a broken leg; a bullet in the torso or head; sepsis,
/// poisoning, radiation): he does not walk — he stops where he is and calls the medic on the radio until one comes.</item>
/// <item>Medium injuries, the traumatologist's work (fractures and dislocations of the arms, burns, deep cuts and bites, bleeding, a
/// bullet in a limb, a foreign body, an infected wound): he walks to the medbay at once.</item>
/// <item>Light ones (scratches, small burns, pain): to the medbay when he has nothing else to do.</item>
/// </list>
/// He says what happened and what hurts, in his own words. In the medbay he waits for the medic until treated (at most 4 minutes).
/// </summary>
internal static class Sickbay
{
    private const float Interval = 5;
    private static float timer;
    /// <summary>After a visit, no new one for 3 minutes (so nobody shuttles back and forth over a scratch).</summary>
    private static readonly Dictionary<Character, double> lastVisit = new();

    /// <summary>
    /// The medic could not help (nothing to treat with, or nobody came): back to work, and no new visit for 10 minutes — by then the
    /// medic's requests are bought at the outpost or made on board.
    /// </summary>
    internal static void GaveUp(Character c) => lastVisit[c] = Timing.TotalTime + 420;

    /// <summary>
    /// Immediate: the seminar's first triage group — dies within minutes without help; never goes back to work, keeps calling, and the
    /// captain raises the alarm when no medic comes. Critical: cannot wait but stable; calls, waits 3 minutes. Medium and Light: the
    /// traumatologist's and self-help cases.
    /// </summary>
    internal enum Severity { None, Light, Medium, Critical, Immediate }

    internal readonly record struct Assessment(Severity Severity, string Complaint);

    private static float S(Character c, string id) => c.CharacterHealth.GetAfflictionStrengthByIdentifier(id.ToIdentifier());

    private static IEnumerable<(Affliction A, Limb? Limb)> On(Character c, string id) =>
        c.CharacterHealth.GetAllAfflictions(a => a.Prefab.Identifier == id && a.Strength > 0).Select(a => (a, (Limb?)c.CharacterHealth.GetAfflictionLimb(a)));

    private static bool IsLeg(Limb? l) => l?.type is LimbType.LeftLeg or LimbType.RightLeg or LimbType.LeftFoot or LimbType.RightFoot
        or LimbType.LeftThigh or LimbType.RightThigh;
    private static bool IsArm(Limb? l) => l?.type is LimbType.LeftArm or LimbType.RightArm or LimbType.LeftHand or LimbType.RightHand
        or LimbType.LeftForearm or LimbType.RightForearm;
    private static bool IsCore(Limb? l) => l?.type is LimbType.Torso or LimbType.Waist or LimbType.Head;

    private static bool Has(Character c, string id, Limb? limb) => limb is not null && c.CharacterHealth.GetAffliction(id.ToIdentifier(), limb) is { Strength: > 0 };

    internal static Assessment Assess(Character c)
    {
        // Cannot wait.
        // The first triage group: dies within minutes without help.
        if (S(c, "arterialcut") > 0 || S(c, "carotidarterialcut") > 0 || S(c, "aorticrupture") > 0)
            return new(Severity.Immediate, "Кровь бьёт толчками!");
        if (S(c, "bloodloss") >= 30 || S(c, "bloodpressure") is > 0 and < 55)
            return new(Severity.Immediate, "Голова кружится, в глазах темнеет, весь бледный.");
        if (S(c, "pneumothorax") > 0 || S(c, "hypoxemia") >= 20 || S(c, "respiratoryarrest") > 0)
            return new(Severity.Immediate, "Дышать не могу, грудь сдавило.");
        if (S(c, "tamponade") > 0 || S(c, "internalbleeding") >= 10)
            return new(Severity.Immediate, "Грудь и живот болят, слабость, кашляю.");
        if (On(c, "gunshotwound").Any(x => IsCore(x.Limb)))
            return new(Severity.Immediate, "Меня подстрелили — в корпус.");
        // Cannot wait, but stable.
        if (S(c, "neurotrauma") >= 10 || S(c, "concussion") > 0 || S(c, "fracturedskull") > 0 || S(c, "stroke") > 0)
            return new(Severity.Critical, "Получил по голове — раскалывается, тошнит, путаюсь.");
        if (S(c, "spinalcordinjury") > 0 || S(c, "fracturedneck") > 0)
            return new(Severity.Critical, "Спину не чувствую, не двигаюсь.");
        if (On(c, "fracturedextremity").Any(x => IsLeg(x.Limb) && !Has(c, "plastercast", x.Limb)))
            return new(Severity.Critical, "Нога сломана, идти не могу.");
        if (S(c, "sepsis") >= 5) return new(Severity.Critical, "Жар, трясёт, рана воспалилась.");
        // Infected abdominal cavity above 20%: antibiotics no longer help, only the cavity wash in surgery.
        if (S(c, "infectedcavity") > 20) return new(Severity.Critical, "Живот болит, жар — после ранения в живот.");
        if (S(c, "cyanidepoisoning") > 0 || S(c, "sufforinpoisoning") > 0 || S(c, "morbusinepoisoning") > 0 || S(c, "deliriuminepoisoning") > 0)
            return new(Severity.Critical, "Отравился, мутит, всё плывёт.");
        if (S(c, "radiationsickness") >= 40) return new(Severity.Critical, "Облучился, рвёт.");

        // The traumatologist's work: walk now.
        if (On(c, "gunshotwound").Any()) return new(Severity.Medium, "Пуля в руку или ногу.");
        if (On(c, "fracturedextremity").Any()) return new(Severity.Medium, "Кажется, кость сломана.");
        if (S(c, "dislocation") > 0) return new(Severity.Medium, "Сустав вывихнул, рука не слушается.");
        if (S(c, "fracturedribs") > 0) return new(Severity.Medium, "Рёбра болят, похоже, треснули.");
        if (S(c, "burn") >= 20) return new(Severity.Medium, "Сильно обжёгся.");
        if (S(c, "bitewounds") >= 20) return new(Severity.Medium, "Тварь покусала, глубоко.");
        if (S(c, "lacerations") >= 20 || S(c, "explosiondamage") >= 20) return new(Severity.Medium, "Сильно порезало.");
        if (S(c, "bleeding") >= 10) return new(Severity.Medium, "Кровь идёт, не останавливается.");
        if (S(c, "foreignbody") > 0) return new(Severity.Medium, "Осколок сидит в теле.");
        if (S(c, "infectedwound") > 0) return new(Severity.Medium, "Рана загноилась.");
        if (S(c, "severepain") >= 30) return new(Severity.Medium, "Болит, сил нет.");

        // Light.
        if (Diagnosis.Findings(c).Count > 0) return new(Severity.Light, "Царапины да ушибы, пусть глянут.");
        return new(Severity.None, "");
    }

    /// <summary>Self-help from his own pockets: a tourniquet on an arterial bleed of a limb, a bandage on any bleeding or open wound.</summary>
    private static void SelfHelp(Character c)
    {
        var tourniquet = c.Inventory?.FindItem(i => i.Prefab.Identifier == "tourniquet", recursive: true);
        foreach (var (_, limb) in On(c, "arterialcut").Where(x => (IsArm(x.Limb) || IsLeg(x.Limb)) && !Has(c, "tourniqueted", x.Limb)))
            if (tourniquet is not null && limb is not null) { tourniquet.ApplyTreatment(c, c, limb); return; }
        var bandage = c.Inventory?.FindItem(i => i.Prefab.Identifier == "antibleeding1", recursive: true);
        // In the medbay with no bandage of his own: one from a cabinet there (bandages only — the drugs are the medics').
        if (bandage is null && Logistics.FindMedbay(c) is { } medbay && c.CurrentHull == medbay)
        {
            bandage = Item.ItemList.FirstOrDefault(i => !i.Removed && i.Prefab.Identifier == "antibleeding1" && i.CurrentHull == medbay
                && i.GetRootInventoryOwner() is not Character);
            if (bandage is not null && !c.Inventory!.TryPutItem(bandage, c, CharacterInventory.AnySlot)) bandage = null;
        }
        if (bandage is null) return;
        foreach (var id in new[] { "bleeding", "lacerations", "bitewounds", "burn", "fracturedextremity", "dislocation" })
            foreach (var (_, limb) in On(c, id).Where(x => x.Limb is not null && !Has(c, "bandaged", x.Limb) && !Has(c, "bandageddirty", x.Limb)))
            {
                bandage.ApplyTreatment(c, c, limb!);
                return;
            }
    }

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew()
                     && !c.HasJob("medicaldoctor") && c.Submarine == sub))
        {
            if (c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            var (severity, complaint) = Assess(c);
            if (severity == Severity.None) continue;
            SelfHelp(c);
            if (manager.Objectives.Any(o => o is SickbayObjective)) continue;
            if (lastVisit.TryGetValue(c, out var last) && now - last < 180) continue;
            // Light wounds wait for a free moment — unless the medic is respected: then everyone goes to him at once.
            if (severity == Severity.Light && manager.CurrentObjective is not (null or AIObjectiveIdle)
                && !Character.CharacterList.Any(m => m.HasJob("medicaldoctor") && m.IsOurCrew() && Esteem.Respected(m))) continue;
            var medbay = Logistics.FindMedbay(c);
            var lying = severity >= Severity.Critical;
            if (!lying && (medbay is null || c.CurrentHull == medbay)) continue;
            lastVisit[c] = now;
            manager.AddObjective(new SickbayObjective(c, manager, medbay, severity));
            var tail = severity switch
            {
                Severity.Immediate or Severity.Critical => "Медика сюда! Сам не дойду.",
                Severity.Medium => "Иду в медблок.",
                _ => "Загляну в медблок, пока есть минута.",
            };
            c.Report($"{complaint} {tail}", channel: lying ? Channel.Emergency : Channel.Medic,
                identifier: $"ntcslogistics.sickbay.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        }
        lastVisit.Keys.Where(k => k.Removed).ToList().ForEach(k => lastVisit.Remove(k));
    }
}

/// <summary>
/// Critical: stays where he is and keeps calling the medic. Otherwise: walks to the medbay and waits there until treated (4 minutes at most).
/// </summary>
internal sealed class SickbayObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics sickbay".ToIdentifier();

    private readonly Hull? medbay;
    private readonly Sickbay.Severity severity;
    private AIObjectiveGoTo? walk;
    private float elapsed, callTimer = 60, unattended;
    private Item? couch;
    private bool settled;
    private int couchTries;
    private float couchWait;

    /// <summary>Waiting with no medic assigned to him for this long: the medic cannot help now (light and medium cases).</summary>
    private const float GiveUpAfter = 75;
    /// <summary>A critical but stable case waits longer: 3 minutes.</summary>
    private const float CriticalWait = 180;
    private float alarmTimer;

    /// <summary>Is a medic (the medical engine's dispatch) on his case right now?</summary>
    private bool Attended => NtcsBotAi.Runtime.Round?.AssignedMedic(character.ID) is not null;

    /// <summary>The medical engine assigned him to himself: self-care is on.</summary>
    private bool SelfCaring => NtcsBotAi.Runtime.Round?.AssignedMedic(character.ID) == character.ID;

    internal SickbayObjective(Character character, AIObjectiveManager manager, Hull? medbay, Sickbay.Severity severity)
        : base(character, manager, priorityModifier: 1)
    {
        this.medbay = medbay;
        this.severity = severity;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Critical and medium: above orders and chores, below the game's emergencies (fire, flooding, combat — 80 and up). Light: just above idling.
        // Self-care first (the seminar's «Вступление и самопомощь»): while the medical engine has him as his own medic, waiting for
        // the medic gives way — before, this wait (72–78) outranked self-care (45–65), the self-care session never took a step and
        // expired with "no progress" every 20 s, and the wounded lay unbandaged for minutes beside a cabinet full of bandages.
        Priority = Abandon || IsCompleted || SelfCaring ? 0 : severity switch
        {
            Sickbay.Severity.Immediate => 78,
            Sickbay.Severity.Critical => 76,
            Sickbay.Severity.Medium => 72,
            _ => 22,
        };
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        var now = Sickbay.Assess(character);
        var lying = severity >= Sickbay.Severity.Critical;
        if (now.Severity == Sickbay.Severity.None || (!lying && elapsed > 240)) { IsCompleted = true; return; }
        // Where he waits (in place when he cannot walk, in the medbay otherwise), nobody coming: the medic cannot help now.
        var waiting = lying || character.CurrentHull == medbay;
        unattended = waiting && !Attended ? unattended + deltaTime : 0;
        if (severity == Sickbay.Severity.Immediate)
        {
            // Never back to work: no medic within 75 s — the captain raises the alarm for everyone (every 3 minutes while it lasts).
            alarmTimer -= deltaTime;
            if (unattended > GiveUpAfter && alarmTimer <= 0)
            {
                alarmTimer = 180;
                (Captain.Bot() ?? Navigator.Bot())?.Report($"Тяжёлый раненый {character.Name}{(character.CurrentHull is { } h ? $" ({h.DisplayName.Value})" : "")}: {now.Complaint} Медик помочь не может — всем, кто рядом: жгут, бинт, стазис-мешок!",
                    channel: Channel.Emergency, identifier: $"ntcslogistics.casualty.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 150);
            }
        }
        else if (unattended > (severity == Sickbay.Severity.Critical ? CriticalWait : GiveUpAfter))
        {
            character.Report(lying ? "Медик не идёт — держусь сам, работаю." : "Медик помочь не может — нечем лечить. Вернусь к работе.",
                channel: Channel.Medic, identifier: $"ntcslogistics.gaveup.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 120);
            Sickbay.GaveUp(character);
            IsCompleted = true;
            return;
        }
        if (lying)
        {
            // Lies low and calls until the medic comes (the medic's own engine sends him to whoever cannot wait).
            if (now.Severity < Sickbay.Severity.Critical) { IsCompleted = true; return; }
            character.AIController.SteeringManager.Reset();
            callTimer -= deltaTime;
            if (callTimer <= 0)
            {
                callTimer = 60;
                character.Report($"Медика! {now.Complaint}", channel: Channel.Emergency,
                    identifier: $"ntcslogistics.callmedic.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 50);
            }
            return;
        }
        if (subObjectives.Any() || medbay is null) return;
        if (character.CurrentHull == medbay) { LieDown(deltaTime); return; }   // waits for the medic
        TryAddSubObjective(ref walk,
            constructor: () => new AIObjectiveGoTo(medbay, character, objectiveManager) { CloseEnough = 150 },
            onCompleted: () => RemoveSubObjective(ref walk),
            onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
    }

    /// <summary>
    /// Onto the couch of the trauma room (the medbay), and the medic treats him there. Whoever finds them all taken as he comes in stays on his feet:
    /// he does not wait for one to come free.
    /// </summary>
    private void LieDown(float deltaTime)
    {
        if (settled || medbay is null) return;
        if (Seats.Sitting(character) || Beds.InBed(character)) { settled = true; character.AIController.SteeringManager.Reset(); return; }
        // The medic is at work on him already: not pulled away from under his hands.
        if (character.SelectedBy is not null) return;
        if (couch is null || couch.Removed || Character.CharacterList.Any(c => c != character && !c.Removed && (c.IsAnySelectedItem(couch) || Beds.Of(c) == couch))) couch = Seats.Couch(medbay, character);
        if (couch is null || couchTries >= 3 || Beds.TooSteep(character.Submarine)) { settled = true; return; }
        if (Math.Abs(character.WorldPosition.X - couch.WorldPosition.X) > 80)
        {
            var to = couch;
            TryAddSubObjective(ref walk,
                constructor: () => new AIObjectiveGoTo(to, character, objectiveManager) { CloseEnough = 50 },
                onCompleted: () => RemoveSubObjective(ref walk),
                onAbandon: () => { RemoveSubObjective(ref walk); settled = true; });
            return;
        }
        character.AIController.SteeringManager.Reset();
        if ((couchWait -= deltaTime) > 0) return;
        couchWait = 1;
        couchTries++;
        couch.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    private void GetUp()
    {
        if (character.IsIncapacitated) return;   // who has lost his senses there stays lying
        if (Beds.InBed(character)) Beds.Release(character);
        Seats.Release(character);
        couch = null;
        settled = false;
    }

    public override void OnDeselected()
    {
        // Treated, or called to a fire: up from the couch.
        GetUp();
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
