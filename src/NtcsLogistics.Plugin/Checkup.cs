using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The check-up at the start of every stop. The bots of the crew wait by the doctor's door — on a sub with a medical department (the Legat) in
/// the trauma room, otherwise by the medbay — and he calls them in one at a time: into the surgery (or the medbay), onto the couch; he takes
/// a drop of blood, tells the man his group and what is wrong with him in plain words (<see cref="BloodTalk"/>), to his face and not over
/// the radio, has the dangerous treated, and lets him go. He no longer walks the sub after the bots; to the players he comes himself.
/// Six wait at the door, the others work until there is room: the whole crew would not fit, and somebody has to stand by the machines.
/// </summary>
internal static class Checkup
{
    private const int AtTheDoor = 6;
    /// <summary>Between two things the doctor says.</summary>
    internal const float LineSeconds = 3.5f;
    private const float WalkTimeout = 35, TreatTimeout = 60, NobodyComes = 20;

    private enum Stage { Coming, Blood, Talking, Treating }

    private static readonly Random random = new();
    private static readonly HashSet<ushort> done = new();
    private static readonly Dictionary<ushort, int> missed = new();
    private static float since, untilStage;
    private static double stageAt, noMedicSince;
    private static Stage stage;
    private static Character? doctor, patient;
    private static bool announced, noAnalyzer, over, noDrugSaid;
    /// <summary>The surgery is taken by somebody who lies there: seen in the waiting room meanwhile.</summary>
    private static bool elsewhere;
    private static double takenSince = -1, awaySince = -1;
    private static List<BloodTalk.Finding> findings = new();

    internal static void Reset()
    {
        done.Clear();
        missed.Clear();
        since = 0;
        doctor = patient = null;
        announced = noAnalyzer = over = elsewhere = false;
        awaySince = -1;
        takenSince = -1;
        findings = new();
    }

    /// <summary>The player has been told of his blood this round.</summary>
    internal static bool Seen(Character c) => done.Contains(c.ID);

    internal static void MarkSeen(Character c) => done.Add(c.ID);

    internal static bool IsDoctor(Character c) => c == doctor && patient is not null;
    /// <summary>He has the check-up to hold till it is over: nothing else is found for him meanwhile.</summary>
    internal static bool Holds(Character c) => c == doctor && !over && Level.IsLoadedOutpost && Outpost.Docked();
    /// <summary>The meeting, or the guard's line-up: the queue waits.</summary>
    internal static bool Pause(Character c) => Collective.Meeting || c.HasJob("securityofficer") && Captain.SecondsToDepart is < Guard.FormationFrom + 15;
    internal static bool IsPatient(Character c) => c == patient;
    internal static bool LiesDown(Character c) => c == patient;

    /// <summary>Where they wait, and where he sees them.</summary>
    internal static Hull? DoorRoom(Character c)
    {
        if (Submarine.MainSub is not { } sub) return null;
        if (NtcsBotAi.MedicTeam.TraumaRoomOf(sub) is { } trauma) return trauma;
        if (Logistics.FindMedbay(c) is not { } bay) return null;
        // By the medbay: the biggest dry room with a door into it.
        return Gap.GapList.Where(g => g.Submarine == sub && g.IsRoomToRoom && g.IsHorizontal && g.linkedTo.Contains(bay))
            .SelectMany(g => g.linkedTo.OfType<Hull>()).Where(h => h != bay && !h.IsWetRoom && h.WaterPercentage < 20 && h.FireSources.Count == 0)
            .OrderByDescending(h => h.Volume).FirstOrDefault() ?? bay;
    }

    internal static Hull? ExamRoom(Character c)
    {
        if (Submarine.MainSub is not { } sub) return null;
        // One room for both, and it goes by the doctor's card: asked for each by his own, the doctor stood in the surgery while the man lay
        // waiting in the trauma room, and on 30 Dec eleven of nineteen «did not get to the doctor».
        if (elsewhere && NtcsBotAi.MedicTeam.TraumaRoomOf(sub) is { } trauma) return trauma;
        if (NtcsBotAi.MedicTeam.SurgeryRoomOf(sub) is { } surgery && (IsDoctor(c) || doctor is null ? Access.CanReach(c, surgery) : Access.CanReach(doctor, surgery))) return surgery;
        return Logistics.FindMedbay(c);
    }

    /// <summary>The door between the waiting room and the surgery stands open for the one called in, and till the last without the card is out again.</summary>
    internal static bool HoldsDoor(Barotrauma.Items.Components.Door door, Hull surgery)
    {
        if (!Outpost.Docked() || doctor is null || !door.LinkedGap.linkedTo.Contains(surgery)) return false;
        if (door.LinkedGap.linkedTo.OfType<Hull>().Any(h => h.WaterPercentage > 15 || h.FireSources.Count > 0)) return false;
        if (DoorRoom(doctor) is not { } hall || !door.LinkedGap.linkedTo.Contains(hall)) return false;
        return patient is { } man && man.CurrentHull != surgery && doctor.CurrentHull == surgery
            || Life.Bots().Any(c => c != patient && c.CurrentHull == surgery && !c.IsIncapacitated && !c.HasJob("medicaldoctor") && !door.HasAccess(c));
    }

    private static bool Fit(Character c) => !c.IsDead && !c.Removed && !c.IsIncapacitated && !c.IsHandcuffed && !c.LockHands && c.Submarine == Submarine.MainSub
        && c.AIController is HumanAIController && !Sobering.IsHeld(c) && !Security.IsSentenced(c);

    /// <summary>At something that cannot be left: an errand ashore, a patient, a fight, a fire. A standing order (the helm, the guns) can.</summary>
    private static bool Busy(Character c)
    {
        var manager = ((HumanAIController)c.AIController).ObjectiveManager;
        if (manager.Objectives.Any(o => o is ErrandObjective or EvacuateObjective or InspectObjective)) return true;
        return manager.CurrentObjective is { } now && now is not (AIObjectiveIdle or CheckupObjective) && now != manager.CurrentOrder
            && now is AIObjectiveCombat or AIObjectiveFindSafety or AIObjectiveExtinguishFire or AIObjectiveFixLeak or NtcsBotAi.TreatPatientObjective or SickbayObjective;
    }

    private static void Say(Character who, string text, float delay = 0) => who.Speak(text, ChatMessageType.Default, delay,
        $"ntcslogistics.checkup.{who.ID}.{random.Next(1000000)}".ToIdentifier(), 0.1f);

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        // The stop itself: the sub starts the round at a station. (A sub that has just come to one ends its round there.)
        if (over || !Level.IsLoadedOutpost || !Outpost.Docked() || !Blood.GameHasBloodTypes) { if (patient is not null) Dismiss(); return; }
        since += step;
        if (since < 15) return;
        if (Readiness.Current >= Readiness.Grade.Повышенная) { if (patient is not null) Dismiss(); SendHome(); return; }
        if (Collective.Meeting) { if (patient is not null && stage != Stage.Treating) Dismiss(); if (patient is null) return; }
        if (patient is not null) { See(sub, print); return; }

        if (Census.CountOwnSub(["bloodanalyzer"])?.Count("bloodanalyzer") is not > 0)
        {
            if (!noAnalyzer) print("медосмотр: анализатора крови на борту нет — осмотра не будет, пока его не купят", Color.Orange);
            noAnalyzer = true;
            return;
        }
        var medics = Life.Bots().Where(c => c.HasJob("medicaldoctor") && Fit(c)).ToList();
        if (medics.Count == 0) return;
        if (doctor is null || !Fit(doctor) || Busy(doctor))
            // The surgeon first: it is his room. Whoever is ashore or with a patient is let be.
            doctor = medics.Where(m => !Busy(m)).OrderBy(m => NtcsBotAi.MedicTeam.Has(m.ID, NtcsBotAi.MedicRole.Surgeon) ? 0 : 1)
                .ThenByDescending(m => m.GetSkillLevel("medical".ToIdentifier())).FirstOrDefault();
        if (doctor is not { } doc) return;
        Hold(doc, print);
        if (done.Add(doc.ID) && Blood.TypeOf(doc) is { } own) Blood.Known[doc.Name] = own;

        var left = Life.Bots().Where(c => !done.Contains(c.ID)).ToList();
        if (left.Count == 0)
        {
            over = true;
            SendHome();
            Say(doc, "Все осмотрены. Свободны, товарищи.");
            print($"медосмотр: закончен, осмотрено {done.Count}", Color.LightGreen);
            return;
        }
        if (!announced)
        {
            announced = true;
            var where = NtcsBotAi.MedicTeam.TraumaRoomOf(sub) is not null ? "в неотложной травматологии" : "у медотсека";
            // Once for all: the crew is all over the sub. Everything after it is said to a man's face.
            doc.Report($"Медосмотр. Ждите {where}, вызываю по одному.", channel: Channel.Medic, identifier: "ntcslogistics.checkup".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"медосмотр: врач {doc.Name}, в очереди {left.Count}", Color.LightBlue);
        }

        // The queue at the door kept full, those with nothing to do first.
        var waiting = left.Where(c => Fit(c) && Of(c) is not null).ToList();
        foreach (var c in left.Where(c => Fit(c) && !Busy(c) && !Pause(c) && Of(c) is null)
                     // The guard first: it has the line-up before undocking.
                     .OrderBy(c => missed.GetValueOrDefault(c.ID)).ThenBy(c => c.HasJob("securityofficer") ? 0 : 1).ThenBy(c => c.HasJob("medicaldoctor") || c.HasJob("captain") ? 1 : 0)
                     .ThenBy(c => ((HumanAIController)c.AIController).ObjectiveManager.CurrentObjective is null or AIObjectiveIdle ? 0 : 1).Take(Math.Max(0, AtTheDoor - waiting.Count)))
        {
            var manager = ((HumanAIController)c.AIController).ObjectiveManager;
            manager.AddObjective(new CheckupObjective(c, manager));
            waiting.Add(c);
        }

        // Somebody is on the table or lies there: not now.
        if (ExamRoom(doc) is not { } room) return;
        if (room.WaterPercentage > 30 || room.FireSources.Count > 0 || Character.CharacterList.Any(c => !c.Removed && !c.IsDead && c.CurrentHull == room && c.IsIncapacitated))
        {
            if (takenSince < 0) takenSince = Timing.TotalTime;
            else if (Timing.TotalTime - takenSince > 20) { elsewhere = !elsewhere; takenSince = -1; }
            return;
        }
        takenSince = -1;
        // He calls from his own room. Men called while he was still on the ladder «did not get to the doctor», three at one stop.
        if (doc.CurrentHull != room)
        {
            // Three quarters of a minute, and he is still not there: the other room.
            if (awaySince < 0) awaySince = Timing.TotalTime;
            else if (Timing.TotalTime - awaySince > 45) { elsewhere = !elsewhere; awaySince = -1; }
            return;
        }
        awaySince = -1;
        var door = DoorRoom(doc);
        if (waiting.Where(c => !Pause(c)).Where(c => c.CurrentHull == door || c.CurrentHull == room).OrderBy(c => missed.GetValueOrDefault(c.ID))
                .ThenBy(c => Vector2.DistanceSquared(c.WorldPosition, doc.WorldPosition)).FirstOrDefault() is not { } next) return;
        patient = next;
        Enter(Stage.Coming);
        Hold(doc, print);
        Say(doc, string.Format(Talk.Pick(random, Calls), Ranks.Bare(next)));
    }

    /// <summary>The doctor at his work (another chore may have pushed it out: the blood drawn from a donor clears them all).</summary>
    private static void Hold(Character doc, Action<string, Color?> print)
    {
        if (doc.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is ExamObjective)) return;
        ai.ObjectiveManager.Objectives.RemoveAll(o => o is StayInMedbayObjective);
        ai.ObjectiveManager.AddObjective(new ExamObjective(doc, ai.ObjectiveManager, m => print(m, Color.LightBlue)));
    }

    private static CheckupObjective? Of(Character c) => (c.AIController as HumanAIController)?.ObjectiveManager.Objectives.OfType<CheckupObjective>().FirstOrDefault();

    private static void Enter(Stage next, float until = 0)
    {
        stage = next;
        stageAt = Timing.TotalTime;
        untilStage = until;
        noMedicSince = 0;
        noDrugSaid = false;
    }

    /// <summary>The man in the room.</summary>
    private static void See(Submarine sub, Action<string, Color?> print)
    {
        if (patient is not { } man || doctor is not { } doc) { Dismiss(); return; }
        var now = Timing.TotalTime;
        var elapsed = now - stageAt;
        if (!Fit(man) || Of(man) is null) { missed[man.ID] = missed.GetValueOrDefault(man.ID) + 1; Dismiss(); return; }
        // Called away to somebody dying: the man goes back to the door and is called again.
        if (stage != Stage.Treating && (!Fit(doc) || Busy(doc)))
        {
            if (elapsed > 40 || !Fit(doc)) { Say(man, "Ладно, подожду за дверью."); Dismiss(); }
            return;
        }
        Hold(doc, print);
        var room = ExamRoom(man);
        switch (stage)
        {
            case Stage.Coming:
                // The doctor himself is out: not the man's fault.
                if (doc.CurrentHull != room) { if (elapsed > 25) Dismiss(); return; }
                if (elapsed > WalkTimeout)
                {
                    missed[man.ID] = missed.GetValueOrDefault(man.ID) + 1;
                    print($"медосмотр: {man.Name} не дошёл до врача", Color.Orange);
                    // Twice is enough: some door is not for him, and the others wait.
                    if (missed[man.ID] >= 2) done.Add(man.ID);
                    Dismiss();
                    return;
                }
                if (man.CurrentHull != room || doc.CurrentHull != room || Vector2.Distance(man.WorldPosition, doc.WorldPosition) > 250) return;
                // On the couch, or, where there is none to be had, on his feet.
                if (Of(man)?.Settled != true) return;
                Say(doc, Talk.Pick(random, Draws));
                Sound(man);
                Enter(Stage.Blood, 2.5f);
                return;

            case Stage.Blood:
                if (elapsed < untilStage) return;
                Blood.AddAffliction(man, "bloodloss", 1, doc);
                Enter(Stage.Talking, Tell(doc, man, print, out findings));
                return;

            case Stage.Talking:
                if (elapsed < untilStage) return;
                if (findings.Any(f => f.Treated)) { Enter(Stage.Treating); return; }
                Release(doc, man, treated: false, print);
                return;

            case Stage.Treating:
                // The medics' own dispatch treats him where he lies; the doctor only keeps him here.
                var round = NtcsBotAi.Runtime.Round;
                var still = BloodTalk.Of(man).Any(f => f.Treated);
                if (!still) { Release(doc, man, treated: true, print); return; }
                if (round?.AssignedMedic(man.ID) is { } id && id != man.ID) noMedicSince = 0;
                else if (noMedicSince <= 0) noMedicSince = now;
                if (noMedicSince > 0 && now - noMedicSince > NobodyComes && !noDrugSaid)
                {
                    noDrugSaid = true;
                    Say(doc, "Нужного лекарства сейчас нет. Впишу в закупку, а ты сразу ко мне, если станет хуже.");
                    print($"медосмотр: {man.Name} — лечить нечем: {string.Join(", ", findings.Where(f => f.Treated).Select(f => f.Id))}", Color.Orange);
                    stageAt = now - TreatTimeout + 6;
                }
                else if (elapsed > TreatTimeout) Release(doc, man, treated: true, print);
                return;
        }
    }

    /// <summary>The group and the findings, one after another, to his face. Returns how long the telling takes.</summary>
    internal static float Tell(Character doc, Character man, Action<string, Color?> print, out List<BloodTalk.Finding> findings)
    {
        var type = Blood.TypeOf(man);
        if (type is not null) Blood.Known[man.Name] = type;
        findings = BloodTalk.Of(man);
        var lines = new List<string> { BloodTalk.Group(type) };
        // Nothing wrong with him: said in one breath, there are nineteen in the queue.
        if (findings.Count == 0) lines[0] += " " + BloodTalk.AllGood();
        // The worst first; more than five he would not remember.
        else lines.AddRange(findings.Take(5).Select(f => f.Text));
        if (findings.Count > 5) lines.Add("По мелочи есть ещё, но это не страшно.");
        else if (findings.Count > 0 && findings.All(f => f.Grade == BloodTalk.Grade.Slight)) lines.Add("Остальное в порядке. Лечить тут нечего.");
        for (var i = 0; i < lines.Count; i++) Say(doc, lines[i], i * LineSeconds);
        print($"медосмотр: {man.Name} — {(type is null ? "группа ?" : Blood.Label(type))}; {(findings.Count == 0 ? "норма" : string.Join(", ", findings.Select(f => $"{f.Id} {f.Value:0}{(f.Grade == BloodTalk.Grade.Danger ? "!" : "")}")))}", null);
        done.Add(man.ID);
        return lines.Count * LineSeconds;
    }

    private static void Release(Character doc, Character man, bool treated, Action<string, Color?> print)
    {
        Say(doc, Talk.Pick(random, treated ? FreedTreated : Freed));
        Dismiss();
    }

    /// <summary>The man off the couch and back to his own business; the doctor stays for the next.</summary>
    private static void Dismiss()
    {
        if (patient is { } man)
        {
            if (done.Contains(man.ID)) Of(man)?.Finish(); else Of(man)?.GetUp();
        }
        patient = null;
        findings = new();
    }

    private static void SendHome()
    {
        foreach (var c in Life.Bots()) Of(c)?.Finish();
    }

    /// <summary>The scanner's own sound, Neurotrauma's: an invisible item that sounds once and is gone, heard by every player near.</summary>
    internal static void Sound(Character at)
    {
        if (ItemPrefab.Prefabs.TryGet("ntsfx_selfscan".ToIdentifier(), out var sound) && at.Inventory is { } inventory)
            Entity.Spawner?.AddItemToSpawnQueue(sound, inventory);
    }

    private static readonly string[] Calls = ["{0}, заходи!", "Следующий! {0}, проходи, ложись.", "{0}, твоя очередь. Заходи.", "{0}, ко мне, на кушетку."];
    private static readonly string[] Draws = ["Ложись. Возьму каплю крови, комар больнее кусает.", "Руку сюда. Сейчас кольну, и всё.", "Не напрягайся, беру кровь.", "Так, капля крови на анализ. Лежи спокойно."];
    private static readonly string[] Freed = ["Свободен. Следующий!", "Всё, вставай, можешь идти.", "Иди работай. Береги себя."];
    private static readonly string[] FreedTreated = ["Ну вот, другое дело. Вставай потихоньку, свободен.", "Подлечили. Иди, но сегодня без подвигов.", "Можешь идти. Станет плохо, сразу ко мне."];
}

/// <summary>A bot at the check-up: waits by the doctor's door until called, then into his room and onto the couch, and lies there till he is let go.</summary>
internal sealed class CheckupObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics checkup".ToIdentifier();
    private AIObjectiveGoTo? walk;
    private Item? couch;
    private int tries;
    private float retry, elapsed;
    private Hull? goal;

    /// <summary>He lies, or there is nothing to lie on.</summary>
    internal bool Settled { get; private set; }

    internal CheckupObjective(Character character, AIObjectiveManager manager) : base(character, manager, priorityModifier: 1) { }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Above standing orders and leisure, below what cannot wait: fire, leaks, a fight, one's own wounds.
        Priority = Abandon || IsCompleted ? 0 : Checkup.IsPatient(character) ? 73 : Checkup.Pause(character) ? 3 : 71;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    internal void Finish() { GetUp(); IsCompleted = true; }

    internal void GetUp()
    {
        Settled = false;
        tries = 0;
        if (Beds.InBed(character)) Beds.Release(character);
        Seats.Release(character);
        couch = null;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        // The whole stop, and no longer.
        if (elapsed > 660 || !Outpost.Docked()) { Finish(); return; }
        var to = Checkup.IsPatient(character) ? Checkup.ExamRoom(character) : Checkup.DoorRoom(character);
        if (to is null) { Finish(); return; }
        if (to != goal) { goal = to; RemoveSubObjective(ref walk); }
        if (character.CurrentHull != to)
        {
            Walk(to, 60);
            return;
        }
        if (!Checkup.LiesDown(character)) { if (walk is not null) RemoveSubObjective(ref walk); character.AIController.SteeringManager.Reset(); return; }
        if (Settled || Seats.Sitting(character) || Beds.InBed(character))
        {
            Settled = true;
            if (walk is not null) RemoveSubObjective(ref walk);
            character.AIController.SteeringManager.Reset();
            return;
        }
        // The couch first, a chair after it; nothing, or it does not take him — he stands.
        couch ??= Couch(to);
        if (couch is null || tries >= 3) { Settled = true; return; }
        if (Math.Abs(character.WorldPosition.X - couch.WorldPosition.X) > 80) { Walk(couch, 50); return; }
        if (walk is not null) RemoveSubObjective(ref walk);
        character.AIController.SteeringManager.Reset();
        if ((retry -= deltaTime) > 0) return;
        retry = 1;
        tries++;
        couch.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    private Item? Couch(Hull room) => Item.ItemList
        .Where(i => !i.Removed && i.CurrentHull == room && (Beds.IsBed(i) || Seats.IsSeat(i)) && !Character.CharacterList.Any(c => c != character && (c.IsAnySelectedItem(i) || Beds.Of(c) == i)))
        .OrderBy(i => i.Prefab.Identifier == "opdeco_hospitalbed" ? 0 : i.Prefab.Identifier.Value.Contains("bed") || i.Prefab.Identifier.Value.Contains("bunk") ? 1 : Beds.IsBed(i) ? 2 : 3)
        .FirstOrDefault();

    private void Walk(ISpatialEntity target, float close)
    {
        if (subObjectives.Any()) return;
        TryAddSubObjective(ref walk,
            constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = close },
            onCompleted: () => RemoveSubObjective(ref walk),
            // To the couch he gets no nearer: on his feet, then.
            onAbandon: () => { RemoveSubObjective(ref walk); if (target is Item) tries = 3; });
    }

    public override void OnDeselected()
    {
        // Called away (a fire): up from the couch first.
        if (!IsCompleted) GetUp();
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}

/// <summary>The doctor at the check-up: in his room, beside whoever is on the couch; a real patient comes before it.</summary>
internal sealed class ExamObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics exam".ToIdentifier();
    internal override string About => "медосмотр";
    internal override Character Target => character;
    private float idle;

    internal ExamObjective(Character character, AIObjectiveManager manager, Action<string> report) : base(character, manager, report) { }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Below any treatment (45 and up), above his other chores, his standing at the post and the errands' waiting.
        Priority = Abandon || IsCompleted ? 0 : Collective.Meeting && !Checkup.IsDoctor(character) ? 4 : 44;
        return Priority;
    }

    protected override void Act(float deltaTime)
    {
        // Between two men he stays where he is.
        idle = Checkup.IsDoctor(character) || Checkup.Holds(character) ? 0 : idle + deltaTime;
        if (idle > 25 || !Outpost.Docked()) { IsCompleted = true; return; }
        if (subObjectives.Any()) return;
        if (Checkup.ExamRoom(character) is not { } room) { IsCompleted = true; return; }
        Seats.Release(character);
        var man = Character.CharacterList.FirstOrDefault(Checkup.IsPatient);
        if (character.CurrentHull != room) { Go(room, 60); return; }
        if (man is not null && man.CurrentHull == room && Vector2.Distance(man.WorldPosition, character.WorldPosition) > 150) { Go(man, 100); return; }
        character.AIController.SteeringManager.Reset();
        if (man is not null && character.AIController is HumanAIController ai) ai.FaceTarget(man);
    }

    private void Go(ISpatialEntity to, float close) => TryAddSubObjective(ref gotoObjective,
        constructor: () => new AIObjectiveGoTo(to, character, objectiveManager) { CloseEnough = close },
        onCompleted: () => RemoveSubObjective(ref gotoObjective),
        onAbandon: () => RemoveSubObjective(ref gotoObjective));
}
