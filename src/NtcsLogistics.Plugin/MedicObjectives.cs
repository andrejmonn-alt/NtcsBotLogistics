using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>Shared plumbing of the medic's chores: low priority, a report line on failure.</summary>
internal abstract class MedicChore : AIObjective
{
    protected readonly Action<string> report;
    protected AIObjectiveGoTo? gotoObjective;

    protected MedicChore(Character character, AIObjectiveManager manager, Action<string> report)
        : base(character, manager, priorityModifier: 1) => this.report = report;

    /// <summary>What the chore is about, for "занят: …".</summary>
    internal abstract string About { get; }

    /// <summary>The person the chore is about (a body, a patient, a donor).</summary>
    internal abstract Character Target { get; }

    /// <summary>People a chore failed for this round: not tried again until the next round, so a stuck case does not repeat every 15 s.</summary>
    internal static readonly HashSet<Character> GivenUp = new();

    /// <summary>Bodies that got a bag from the medic: never bagged twice, even if the bag ended up elsewhere.</summary>
    internal static readonly HashSet<Character> Bagged = new();

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : Committed ? CommittedPriority : FabricateObjective.Sticky(this, objectiveManager, FabricateObjective.JobPriority);
        return Priority;
    }

    /// <summary>
    /// Once the medic has taken hold of a body he finishes the job: above the treatment the other medical mod gives patients (as the
    /// harvest does), so he does not drop it halfway and come back for it later.
    /// </summary>
    protected virtual bool Committed => false;
    protected const float CommittedPriority = 92;

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    /// <summary>Walks to <paramref name="target"/>; true once it can be reached with the hands.</summary>
    protected bool Reach(ISpatialEntity target, Func<bool> inReach, string cannot)
    {
        if (inReach()) return true;
        TryAddSubObjective(ref gotoObjective,
            constructor: () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 100 },
            onCompleted: () => RemoveSubObjective(ref gotoObjective),
            onAbandon: () => Fail(cannot));
        return false;
    }

    protected void Fail(string why)
    {
        if (Abandon) return;
        report($"{character.Name}: бросил «{About}» — {why}");
        GivenUp.Add(Target);
        Abandon = true;
    }

    public override void Reset()
    {
        base.Reset();
        gotoObjective = null;
    }
}

/// <summary>
/// Carries a dead crewmate to the medical bay and puts a body bag on them (taken from the crew's stock).
/// Without a body bag the body is still carried; the bag is added later when one is made.
/// A stranger's body (pirate, outpost people, a wreck's dead brought aboard) is taken apart there instead: organs and limbs come
/// off, the sound ones go into a medicine cabinet, the damaged ones (or with no room) into the deconstructor, and the body is gone.
/// </summary>
internal sealed class CorpseObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics corpse".ToIdentifier();
    internal override string About => $"тело {Corpse.Name}";
    internal override Character Target => Corpse;
    internal Character Corpse { get; }

    private readonly Hull medbay;

    internal CorpseObjective(Character character, AIObjectiveManager manager, Character corpse, Hull medbay, Action<string> report)
        : base(character, manager, report)
    {
        Corpse = corpse;
        this.medbay = medbay;
    }

    /// <summary>Set the first time he picks the body up; stays until it is in the medical bay (and bagged).</summary>
    private bool carrying;
    /// <summary>
    /// Holding the body he finishes the job — unless a living patient of his waits: the body chore (priority 92) outranked the
    /// treatment, and Jan Terry carried a corpse while Rosina Hoffman lay untreated (13:36). The living come first.
    /// </summary>
    protected override bool Committed => carrying && !HasLivePatient(character);

    internal static bool HasLivePatient(Character medic) => NtcsBotAi.Runtime.Round is { } round
        && (round.Assignments.Any(a => a.Value == medic.ID && a.Key != medic.ID && Entity.FindEntityByID((ushort)a.Key) is Character { IsDead: false })
            || round.IsAssistantAnywhere(medic.ID));

    /// <summary>Where in the room the body is laid: by the medicine cabinet, not at the doorway (bodies left at the hull edge were carried again and again).</summary>
    private ISpatialEntity Spot => medbay == Brig.Room() ? Brig.Spot(medbay)
        : Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == medbay && i.Prefab.Identifier.Value is "medcabinet" or "medicalfabricator")
        as ISpatialEntity ?? medbay;

    /// <summary>Is this body still work for the medic: not in the medical bay yet, or without a bag while a bag is on board?</summary>
    internal static bool NeedsCare(Character corpse, Hull medbay, bool bagAvailable) =>
        corpse.CurrentHull != medbay || !corpse.IsOurCrew() || (bagAvailable && !HasBag(corpse) && !Bagged.Contains(corpse));

    /// <summary>An organ damaged above this is no good for a transplant: into the deconstructor.</summary>
    private const float SoundOrganDamage = 50;

    /// <summary>A stranger's body: the parts off (as Neurotrauma's afflictions, like the harvest), into the cabinet or the deconstructor; the body gone.</summary>
    private void Dismantle()
    {
        // What the body carries would vanish with it: to the floor first.
        foreach (var item in Corpse.Inventory?.AllItems.ToList() ?? []) item.Drop(character);
        var deconstructor = CorpseParts.FindDeconstructor(medbay);
        var stored = new List<string>();
        var scrapped = new List<string>();
        var toScrap = new List<(ItemPrefab Prefab, float Condition)>();
        foreach (var part in Harvest.Parts)
        {
            if (!ItemPrefab.Prefabs.TryGet(part.ItemId.ToIdentifier(), out var prefab)) continue;
            float damage;
            if (part.RemovedAffliction is { } removed)
            {
                if (Blood.Strength(Corpse, removed) > 0) continue;
                damage = part.DamageAffliction is { } d ? Blood.Strength(Corpse, d) : 0;
                Blood.AddAffliction(Corpse, removed, 100, character);
            }
            else if (part.Limb is { } limbName && Enum.TryParse<LimbType>(limbName, out var limbType)
                     && Corpse.AnimController.GetLimb(limbType) is { } limb
                     && Corpse.CharacterHealth.GetAffliction("amputation_nt".ToIdentifier(), limb) is null)
                damage = 0;
            else continue;
            var condition = Math.Clamp(100 - damage, 1, 100);
            for (var k = 0; k < part.Count; k++)
            {
                if (damage < SoundOrganDamage && CorpseParts.Cabinet(medbay, prefab) is { OwnInventory: { } cabinet })
                {
                    Entity.Spawner?.AddItemToSpawnQueue(prefab, cabinet, condition);
                    stored.Add(prefab.Name.Value);
                }
                else toScrap.Add((prefab, condition));
            }
        }
        for (var k = 0; k < toScrap.Count; k++)
        {
            var (prefab, condition) = toScrap[k];
            scrapped.Add(prefab.Name.Value);
            if (deconstructor is { InputContainer.Inventory: { } input } && input.CanProbablyBePut(prefab))
            {
                var last = k == toScrap.Count - 1;
                var who = character;
                Entity.Spawner?.AddItemToSpawnQueue(prefab, input, condition,
                    onSpawned: _ => { if (last && !deconstructor.IsActive) deconstructor.SetActive(active: true, user: who, createNetworkEvent: true); });
            }
            // No deconstructor (or it is full): on the floor next to the body, for the crew.
            else Entity.Spawner?.AddItemToSpawnQueue(prefab, Corpse.WorldPosition, condition);
        }
        Entity.Spawner?.AddEntityToRemoveQueue(Corpse);
        character.Report($"Тело {Corpse.Name} разобрано.", identifier: "ntcslogistics.dismantle".ToIdentifier(), minDurationBetweenSimilar: 10);
        report($"{character.Name}: тело {Corpse.Name} разобрано — в медшкаф: {(stored.Count > 0 ? string.Join(", ", stored) : "ничего")}; "
            + $"{(deconstructor is null ? "на пол (деконструктора нет)" : "в деконструктор")}: {(scrapped.Count > 0 ? string.Join(", ", scrapped) : "ничего")}");
    }

    internal static bool HasBag(Character corpse) =>
        corpse.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes)?.Prefab.Identifier.Value == "bodybag";

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Corpse.Removed || !Corpse.IsDead)
        {
            IsCompleted = true;
            return;
        }

        if (HasLivePatient(character) && !Committed)
        {
            // A living patient of his: the body waits (picked up again later, when he is free).
            if (character.SelectedCharacter == Corpse) character.DeselectCharacter();
            Abandon = true;
            return;
        }
        // In a bed: off it first — the bed holds whoever lies in it.
        if (Beds.InBed(Corpse)) Beds.Release(Corpse);

        if (Corpse.CurrentHull != medbay)
        {
            if (character.SelectedCharacter != Corpse)
            {
                if (Reach(Corpse, () => character.CanInteractWith(Corpse), "не могу подойти к телу"))
                {
                    character.SelectCharacter(Corpse);
                    carrying = true;
                }
                return;
            }
            // Dragging: walk to the medical bay (the morgue) with the body selected; the morgue's hatch opens for him.
            if (medbay == Brig.Room()) Brig.Expect(medbay);
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(Spot, character, objectiveManager) { CloseEnough = 120 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => Fail("не могу донести до медотсека"));
            return;
        }

        if (character.SelectedCharacter == Corpse) character.DeselectCharacter();

        if (!Corpse.IsOurCrew())
        {
            if (!Reach(Corpse, () => character.CanInteractWith(Corpse), "не могу подойти к телу")) return;
            Dismantle();
            IsCompleted = true;
            return;
        }

        var bagged = false;
        if (!HasBag(Corpse) && !Bagged.Contains(Corpse) && Census.FindOwnUnits(["bodybag"], character).FirstOrDefault() is { } bag
            && ItemPrefab.Prefabs.TryGet("bodybag".ToIdentifier(), out var bagPrefab))
        {
            if (!Reach(Corpse, () => character.CanInteractWith(Corpse), "не могу подойти к телу")) return;
            // Whatever the body wears on top (a diving suit) goes to the floor; the bag from the stock goes on.
            Corpse.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes)?.Drop(character);
            Entity.Spawner?.AddItemToRemoveQueue(bag);
            Entity.Spawner?.AddItemToSpawnQueue(bagPrefab, Corpse.Inventory, slot: InvSlotType.OuterClothes);
            bagged = true;
            Bagged.Add(Corpse);
            character.Report($"{Corpse.Name}… покойся с миром.", identifier: "ntcslogistics.bodybag".ToIdentifier(), minDurationBetweenSimilar: 10);
        }
        report($"{character.Name}: тело {Corpse.Name} в медотсеке{(bagged ? ", мешок надет" : HasBag(Corpse) ? "" : ", мешка нет")}");
        IsCompleted = true;
    }
}

internal static class CorpseParts
{
    /// <summary>A medicine cabinet in the room with room for this part.</summary>
    internal static Item? Cabinet(Hull medbay, ItemPrefab prefab) => Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == medbay
        && i.Prefab.Identifier.Value is "medcabinet" && i.OwnInventory is { } inv && inv.CanProbablyBePut(prefab));

    /// <summary>A deconstructor on the main sub with power, the nearest to the room.</summary>
    internal static Deconstructor? FindDeconstructor(Hull medbay) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == Submarine.MainSub)
        .Select(i => i.GetComponent<Deconstructor>())
        .Where(d => d is { InputContainer: not null } && d.HasPower)
        .OrderBy(d => Vector2.DistanceSquared(d!.Item.WorldPosition, medbay.WorldPosition))
        .FirstOrDefault();
}

/// <summary>
/// Goes to a player, takes a drop of blood with the blood analyzer (Neurotrauma) and tells him his group and what is wrong with it, to his face:
/// once a round at a stop, and whenever his group is unknown. The bots come to the doctor themselves (<see cref="Checkup"/>).
/// </summary>
internal sealed class BloodTestObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics blood test".ToIdentifier();
    internal override string About => $"анализ крови: {Patient.Name}";
    internal override Character Target => Patient;
    internal Character Patient { get; }
    private float told = -1, until;

    internal BloodTestObjective(Character character, AIObjectiveManager manager, Character patient, Action<string> report)
        : base(character, manager, report) => Patient = patient;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Patient.Removed || Patient.IsDead)
        {
            IsCompleted = true;
            return;
        }
        if (!Reach(Patient, () => character.CanInteractWith(Patient), $"не могу подойти к {Patient.Name}")) return;

        var type = Blood.TypeOf(Patient);
        if (type is null)
        {
            Fail("группа крови не определяется");
            return;
        }
        // Stays beside him while he tells it: the words are for him alone.
        if (told < 0)
        {
            character.Speak($"{Ranks.Bare(Patient)}, постой минутку. Возьму каплю крови на анализ.", Barotrauma.Networking.ChatMessageType.Default,
                identifier: $"ntcslogistics.bloodask.{Patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
            Checkup.Sound(Patient);
            told = 0;
            return;
        }
        told += deltaTime;
        if (told < 4) return;
        if (until <= 0)
        {
            Blood.AddAffliction(Patient, "bloodloss", 1, character); // a drop of blood, as the analyzer takes
            until = told + Checkup.Tell(character, Patient, (m, _) => report(m), out _);
        }
        if (told >= until) IsCompleted = true;
    }
}

/// <summary>
/// At an outpost: takes one blood pack (O−) from a universal donor for the blood bank, the way Neurotrauma's empty blood pack does
/// (bloodloss 30). In multiplayer the donor is paid the blood's price from the crew's bank.
/// </summary>
internal sealed class BloodDonationObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics blood donation".ToIdentifier();
    internal override string About => $"сдача крови: {Donor.Name}";
    internal override Character Target => Donor;
    internal Character Donor { get; }

    private readonly Action<Character, int> pay;

    internal BloodDonationObjective(Character character, AIObjectiveManager manager, Character donor, Action<Character, int> pay, Action<string> report)
        : base(character, manager, report)
    {
        Donor = donor;
        this.pay = pay;
    }

    /// <summary>Important: above every other chore and job of the medic (treatment by NTCS still comes first).</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.Sticky(this, objectiveManager, 40);
        return Priority;
    }

    /// <summary>Neurotrauma refuses to draw blood at bloodloss 31 and above; the medic waits for a donor in good shape.</summary>
    internal static bool CanDonate(Character donor) => !donor.IsDead && !donor.IsIncapacitated && Blood.Strength(donor, "bloodloss") < 1;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (!CanDonate(Donor))
        {
            Fail($"{Donor.Name} сейчас не может сдать кровь");
            return;
        }
        if (Census.FindOwnUnits(["emptybloodpack"], character).FirstOrDefault() is not { } emptyPack)
        {
            Fail("нет пустого пакета для крови");
            return;
        }
        if (!ItemPrefab.Prefabs.TryGet("antibloodloss2".ToIdentifier(), out var bloodPack))
        {
            Fail("в игре нет пакета крови O−");
            return;
        }
        if (!Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) return;

        Blood.AddAffliction(Donor, "bloodloss", 30, character);
        Entity.Spawner?.AddItemToRemoveQueue(emptyPack);
        Outpost.Deliver(bloodPack, character);

        var price = bloodPack.DefaultPrice?.Price ?? 0;
        pay(Donor, price);
        character.Report($"Спасибо, {Donor.Name}! Пакет O− — в банк крови.", identifier: "ntcslogistics.donation".ToIdentifier(), minDurationBetweenSimilar: 60);
        report($"{character.Name}: {Donor.Name} сдал(а) 1 пакет крови O−, цена {price} мк");
        IsCompleted = true;
    }
}

/// <summary>
/// Nothing to do: the medic goes to the medical bay and stays there, examining whoever comes in (<see cref="Diagnosis"/>).
/// Never completes by itself; the logistics loop removes it when there is work.
/// </summary>
internal sealed class StayInMedbayObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics stay in medbay".ToIdentifier();
    internal override string About => "дежурство в медотсеке";
    internal override Character Target => character;
    internal Hull Medbay { get; private set; }
    private float look;

    internal StayInMedbayObjective(Character character, AIObjectiveManager manager, Hull medbay, Action<string> report)
        : base(character, manager, report) => Medbay = medbay;

    /// <summary>Just above idling (wandering), below every real job.</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon ? 0 : 5;
        return Priority;
    }

    /// <summary>
    /// His own department: the surgeon in the surgery, the reanimator in the reanimation, the traumatologist in the trauma room; whoever has several
    /// trades, or finds no chair free in his own, where there is one. Without departments, the medbay as before.
    /// </summary>
    internal static Hull PostOf(Character medic, Hull medbay)
    {
        if (medbay.Submarine is not { } sub || NtcsBotAi.MedicTeam.TraumaRoomOf(sub) is not { } trauma) return medbay;
        var role = NtcsBotAi.MedicTeam.Of(medic.ID);
        var rooms = new[]
        {
            (Room: NtcsBotAi.MedicTeam.SurgeryRoomOf(sub), Trade: NtcsBotAi.MedicRole.Surgeon), (Room: NtcsBotAi.MedicTeam.ResusRoomOf(sub), Trade: NtcsBotAi.MedicRole.Resus),
            (Room: trauma, Trade: NtcsBotAi.MedicRole.Trauma),
        }.Where(r => r.Room is { } h && h.WaterPercentage < 30 && h.FireSources.Count == 0 && (medic.CurrentHull == h || Access.CanReach(medic, h)))
            .OrderBy(r => (role & r.Trade) != 0 ? 0 : 1).Select(r => r.Room!).ToList();
        bool Another(Hull h) => Character.CharacterList.Any(c => c != medic && !c.IsDead && c.AIController is HumanAIController ai
            && ai.ObjectiveManager.Objectives.OfType<StayInMedbayObjective>().Any(o => !o.Abandon && o.Medbay == h));
        return rooms.FirstOrDefault(h => !Another(h) && (Seats.Chair(h, medic) is not null || Seats.Sitting(medic) && medic.CurrentHull == h)) ?? rooms.FirstOrDefault() ?? medbay;
    }

    protected override void Act(float deltaTime)
    {
        // The trades are dealt anew when a medic falls out: his room with them.
        if ((look -= deltaTime) <= 0) { look = 20; Medbay = PostOf(character, Medbay); }
        if (subObjectives.Any()) return;
        if (character.CurrentHull != Medbay)
        {
            Seats.Release(character);
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(Medbay, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => { RemoveSubObjective(ref gotoObjective); Abandon = true; });
            return;
        }
        // Someone hurt or down in the medbay: on his feet, not on a chair (sitting down and being pulled up for treatment over and over
        // was the "jumping on the chair"); and after being pulled up, 30 s before sitting again.
        var patientHere = Character.CharacterList.Any(c => c != character && c.IsHuman && !c.IsDead && c.CurrentHull == Medbay
            && (c.IsIncapacitated || NtcsBotAi.Runtime.Round?.AssignedMedic(c.ID) == character.ID));
        if (patientHere || Timing.TotalTime - stoodUpAt < 30)
        {
            Seats.Release(character);
            return;
        }
        // Nothing to do: sits down on a chair of his department. The beds are the patients'.
        if (Seats.Sitting(character)) return;
        if (Seats.Chair(Medbay, character) is not { } seat) return;
        if (Vector2.Distance(character.WorldPosition, seat.WorldPosition) > 80)
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(seat, character, objectiveManager) { CloseEnough = 50 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => RemoveSubObjective(ref gotoObjective));
            return;
        }
        seat.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    private double stoodUpAt = double.MinValue;

    /// <summary>Called to work: up from the chair first.</summary>
    public override void OnDeselected()
    {
        if (Seats.Sitting(character)) stoodUpAt = Timing.TotalTime;
        Seats.Release(character);
        base.OnDeselected();
    }
}

/// <summary>Chairs, stools, benches, sofas, bunks and beds: items one sits or lies on (they have a controller that holds the body).</summary>
internal static class Seats
{
    private static readonly string[] Words = ["chair", "stool", "bench", "sofa", "couch", "bunk", "bed", "seat"];

    internal static bool IsSeat(Item? item) => item is not null && item.GetComponent<Controller>() is not null
        && (Words.Any(w => item.Prefab.Identifier.Value.Contains(w, StringComparison.OrdinalIgnoreCase)) || item.HasTag("chair".ToIdentifier()) || item.HasTag("bed".ToIdentifier()));

    // The game seats a character through SelectedSecondaryItem (chairs and ladders), not SelectedItem: checking only SelectedItem,
    // the medic "was not sitting" on the next tick, interacted with the chair again — which stood him up — and so on: the jumping.
    internal static bool Sitting(Character c) => IsSeat(c.SelectedItem) || IsSeat(c.SelectedSecondaryItem);

    internal static Item? Free(Hull room, Character who) => Item.ItemList
        .Where(i => !i.Removed && i.CurrentHull == room && IsSeat(i) && !Character.CharacterList.Any(c => c != who && c.IsAnySelectedItem(i)))
        .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, who.WorldPosition)).FirstOrDefault();

    /// <summary>To sit on, not to lie: no bed, bunk or operating table.</summary>
    internal static bool IsChair(Item i) => IsSeat(i) && !Beds.IsBed(i) && !i.Prefab.Identifier.Value.Contains("bed", StringComparison.OrdinalIgnoreCase)
        && !i.Prefab.Identifier.Value.Contains("bunk", StringComparison.OrdinalIgnoreCase);

    internal static Item? Chair(Hull room, Character who) => Pick(room, who, IsChair);

    /// <summary>A couch for a patient: a bed; where the room has none at all, a chair.</summary>
    internal static Item? Couch(Hull room, Character who) =>
        Item.ItemList.Any(i => !i.Removed && i.CurrentHull == room && (Beds.IsBed(i) || IsSeat(i)) && !IsChair(i))
            ? Pick(room, who, i => (Beds.IsBed(i) || IsSeat(i)) && !IsChair(i)) : Chair(room, who);

    private static Item? Pick(Hull room, Character who, Func<Item, bool> what) => Item.ItemList
        .Where(i => !i.Removed && i.CurrentHull == room && what(i) && !Character.CharacterList.Any(c => c != who && !c.Removed && (c.IsAnySelectedItem(i) || Beds.Of(c) == i)))
        .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, who.WorldPosition)).FirstOrDefault();

    internal static void Release(Character c)
    {
        if (IsSeat(c.SelectedItem)) c.SelectedItem = null;
        if (IsSeat(c.SelectedSecondaryItem)) c.ReleaseSecondaryItem();
    }
}

/// <summary>What the medic on duty says to someone who comes into the medical bay.</summary>
internal static class Diagnosis
{
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "o_negative", "o_positive", "a_negative", "a_positive", "b_negative", "b_positive", "ab_negative", "ab_positive",
    };

    /// <summary>Harmful afflictions a scanner would show (strongest of each kind), strongest first.</summary>
    internal static List<Affliction> Findings(Character patient) => patient.CharacterHealth.GetAllAfflictions()
        .Where(a => !a.Prefab.IsBuff && !Hidden.Contains(a.Prefab.Identifier.Value)
            && a.Strength >= Math.Max(5f, a.Prefab.ShowInHealthScannerThreshold) && a.ShouldShowIcon(patient))
        .GroupBy(a => a.Prefab.Identifier)
        .Select(g => g.OrderByDescending(a => a.Strength).First())
        .OrderByDescending(a => a.Strength)
        .ToList();

    internal static string Of(Character patient)
    {
        var found = Findings(patient)
            .Take(4)
            .Select(a => $"{a.Prefab.Name.Value} ({(int)a.Strength})")
            .ToList();
        return found.Count == 0 ? $"{patient.Name}, вы здоровы." : $"{patient.Name}, у вас: {string.Join(", ", found)}.";
    }
}

/// <summary>Puts what the medic bought from crewmates into medicine cabinets, one item at a time.</summary>
internal sealed class StashObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics stash".ToIdentifier();
    internal override string About => "разложить скупленное по медшкафам";
    internal override Character Target => character;

    private AIObjectiveMoveItem? moveObjective;

    internal StashObjective(Character character, AIObjectiveManager manager, Action<string> report)
        : base(character, manager, report) { }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        Ledger.ToStash.RemoveWhere(i => i.Removed || i.GetRootInventoryOwner() != character);
        var item = Ledger.ToStash.FirstOrDefault();
        if (item is null)
        {
            IsCompleted = true;
            return;
        }
        if (Census.FindCabinet(item, character) is not { } cabinet)
        {
            // No room anywhere: it goes on the floor of the medical bay, where the census counts it.
            item.Drop(character);
            Ledger.ToStash.Remove(item);
            return;
        }
        TryAddSubObjective(ref moveObjective,
            constructor: () => new AIObjectiveMoveItem(character, item, objectiveManager, sourceContainer: null, targetContainer: cabinet) { Equip = false },
            onCompleted: () =>
            {
                Ledger.ToStash.Remove(item);
                RemoveSubObjective(ref moveObjective);
            },
            onAbandon: () =>
            {
                item.Drop(character);
                Ledger.ToStash.Remove(item);
                RemoveSubObjective(ref moveObjective);
            });
    }

    public override void Reset()
    {
        base.Reset();
        moveObjective = null;
    }
}

/// <summary>
/// The addon «NTCS Thermal»: a warm rag or a warm drip works only while warm, and outside a heating container it is cold in a minute and a
/// half. The traumatologist puts those lying in cabinets or on the floor into the heating container, one at a time, while it has room.
/// </summary>
internal sealed class WarmersObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics warmers".ToIdentifier();
    internal override string About => "грелки в термоконтейнер";
    internal override Character Target => character;

    /// <summary>What could not be moved this round.</summary>
    internal static readonly HashSet<Item> Failed = new();
    private static readonly Identifier Heating = "heating".ToIdentifier();

    private AIObjectiveMoveItem? moveObjective;

    internal WarmersObjective(Character character, AIObjectiveManager manager, Action<string> report)
        : base(character, manager, report) { }

    /// <summary>A cold one and a heating container with room for it, both of our sub and in nobody's hands; null when there is nothing to do.</summary>
    internal static (Item Warmer, ItemContainer Box)? Next(Character medic)
    {
        if (Submarine.MainSub is not { } sub || !ItemPrefab.Prefabs.ContainsKey("heatcontainer".ToIdentifier())) return null;
        List<ItemContainer>? boxes = null;
        foreach (var item in Item.ItemList)
        {
            if (item.Prefab.Identifier != "warm_rag" && item.Prefab.Identifier != "warm_iv_bag") continue;
            if (item.Removed || item.Submarine != sub || Failed.Contains(item) || item.Container?.HasTag(Heating) == true
                || item.GetRootInventoryOwner() is Character owner && owner != medic) continue;
            boxes ??= Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.HasTag(Heating) && i.GetRootInventoryOwner() is not Character && i.HasAccess(medic))
                .Select(i => i.GetComponent<ItemContainer>()).Where(c => c is not null).Select(c => c!).ToList();
            if (boxes.Where(b => b.Inventory.CanBePut(item)).OrderBy(b => Vector2.DistanceSquared(b.Item.WorldPosition, item.WorldPosition)).FirstOrDefault() is { } box)
                return (item, box);
        }
        return null;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Next(character) is not { } next)
        {
            IsCompleted = true;
            return;
        }
        TryAddSubObjective(ref moveObjective,
            constructor: () => new AIObjectiveMoveItem(character, next.Warmer, objectiveManager, sourceContainer: null, targetContainer: next.Box) { Equip = false },
            onCompleted: () =>
            {
                // Done by the game's word but not lying there: not again and again.
                if (next.Warmer.Container?.HasTag(Heating) != true) Failed.Add(next.Warmer);
                RemoveSubObjective(ref moveObjective);
            },
            onAbandon: () =>
            {
                Failed.Add(next.Warmer);
                if (next.Warmer.GetRootInventoryOwner() == character) next.Warmer.Drop(character);
                RemoveSubObjective(ref moveObjective);
            });
    }

    public override void Reset()
    {
        base.Reset();
        moveObjective = null;
    }
}

/// <summary>
/// A crewmate handed over to medicine (his ID card): a syringe of propofol appears in the medic's hands, he injects it, carries the
/// sleeping body to the medical bay and takes the body parts there (<see cref="Justice.Carry"/>).
/// </summary>
internal sealed class HarvestObjective : MedicChore
{
    private Item? cyanide;
    private bool cyanideRequested;

    /// <summary>Without Neurotrauma: cyanide from the morgue's cabinet (or one out of the medic's pocket), and the record.</summary>
    private void Execute()
    {
        if (cyanide is null || cyanide.Removed)
        {
            var found = Item.ItemList.FirstOrDefault(i => !i.Removed && i.Prefab.Identifier.Value == "cyanide" && i.CurrentHull == Donor.CurrentHull
                && i.GetRootInventoryOwner() is not Character);
            if (found is not null) { cyanide = found; return; }
            if (cyanideRequested) return;
            cyanideRequested = true;
            if (!ItemPrefab.Prefabs.TryGet("cyanide".ToIdentifier(), out var prefab)) { Fail("цианида в игре нет"); return; }
            Entity.Spawner?.AddItemToSpawnQueue(prefab, character.Inventory, onSpawned: i => cyanide = i);
            return;
        }
        cyanide.ApplyTreatment(character, Donor, Donor.AnimController.MainLimb);
        if (!Donor.IsDead) Donor.Kill(CauseOfDeathType.Unknown, null);
        character.Report($"{Donor.Name}: приговор приведён в исполнение.", identifier: $"ntcslogistics.executed.{Donor.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        report($"{character.Name}: {Donor.Name} — приговор исполнен цианидом (без Нейротравмы органы не изымаются); {Justice.Carry(character, Donor)}");
        IsCompleted = true;
    }

    public override Identifier Identifier { get; set; } = "ntcs logistics harvest".ToIdentifier();
    internal override string About => $"донор: {Donor.Name}";
    internal override Character Target => Donor;
    internal Character Donor { get; }

    private enum Phase { GetPropofol, Inject, WaitAsleep, Carry, Harvest }

    /// <summary>
    /// Asleep: unconscious, or knocked down — Neurotrauma puts a sedated person to sleep with a stun (anesthesia above 15),
    /// which the game does not count as "incapacitated".
    /// </summary>
    private static bool Asleep(Character c) => c.IsIncapacitated || c.IsKnockedDown || Blood.Strength(c, "anesthesia") > 15;

    private readonly Hull? medbay;
    private Phase phase = Phase.GetPropofol;
    private Item? propofol;
    private bool spawnRequested;
    private float waited;

    internal HarvestObjective(Character character, AIObjectiveManager manager, Character donor, Hull? medbay, Action<string> report)
        : base(character, manager, report)
    {
        Donor = donor;
        this.medbay = medbay;
    }

    /// <summary>Above every other chore of the medic, like the blood draw.</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Once the donor sleeps, above NTCS too (its top cases are 90): otherwise the medic starts "treating" the sedated patient
        // and never carries him. Dangers to the medic himself (fire, water, enemies) still come first.
        var basePriority = phase is Phase.Carry or Phase.Harvest ? 92 : 40;
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.Sticky(this, objectiveManager, basePriority);
        return Priority;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Donor.Removed)
        {
            IsCompleted = true;
            return;
        }
        // Died once asleep (on the way, or on the table): the organs are still fresh — the harvest goes on, from the body.
        // Before, this said «органы погибли» and dropped him, and the next sentence took his arms again.
        if (Donor.IsDead && phase is not (Phase.Carry or Phase.Harvest))
        {
            if (character.SelectedCharacter == Donor) character.DeselectCharacter();
            Fail($"{Donor.Name} умер до наркоза — тело заберут в морг");
            return;
        }

        switch (phase)
        {
            case Phase.GetPropofol:
                // Out of nowhere, as agreed: the syringe appears in the medic's inventory.
                if (Asleep(Donor)) { phase = Phase.Carry; return; }
                if (!spawnRequested)
                {
                    if (!ItemPrefab.Prefabs.TryGet("propofol".ToIdentifier(), out var prefab)) { phase = Phase.Inject; return; }
                    spawnRequested = true;
                    Entity.Spawner?.AddItemToSpawnQueue(prefab, character.Inventory, onSpawned: item => propofol = item);
                    return;
                }
                if (propofol is not null) phase = Phase.Inject;
                return;

            case Phase.Inject:
                if (!Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) return;
                if (propofol is { Removed: false })
                {
                    propofol.ApplyTreatment(character, Donor, Donor.AnimController.MainLimb);
                    report($"{character.Name}: уколол {Donor.Name} пропофол, жду, пока уснёт");
                }
                else
                {
                    // No propofol in this game (vanilla): anesthesia directly.
                    Blood.AddAffliction(Donor, "anesthesia", 100, character);
                    report($"{character.Name}: дал {Donor.Name} наркоз, жду, пока уснёт");
                }
                character.Report($"{Donor.Name}, спокойно. Скоро уснёте.", identifier: $"ntcslogistics.harvest.{Donor.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                waited = 0;
                phase = Phase.WaitAsleep;
                return;

            case Phase.WaitAsleep:
                // Propofol takes its time; the donor may walk around meanwhile. The medic waits and goes for him once he sleeps.
                waited += deltaTime;
                if (Asleep(Donor))
                {
                    report($"{character.Name}: {Donor.Name} уснул — несу в медотсек");
                    phase = Phase.Carry;
                }
                else if (waited > 180) Fail($"{Donor.Name} так и не уснул за 3 минуты");
                return;

            case Phase.Carry:
                if (medbay is null || Donor.CurrentHull == medbay)
                {
                    if (character.SelectedCharacter == Donor) character.DeselectCharacter();
                    report($"{character.Name}: {Donor.Name} в медотсеке — инвентаризация");
                    phase = Phase.Harvest;
                    return;
                }
                if (character.SelectedCharacter != Donor)
                {
                    if (Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}"))
                        character.SelectCharacter(Donor);
                    return;
                }
                if (medbay == Brig.Room()) Brig.Expect(medbay);
                TryAddSubObjective(ref gotoObjective,
                    constructor: () => new AIObjectiveGoTo(medbay == Brig.Room() ? Brig.Spot(medbay) : medbay, character, objectiveManager) { CloseEnough = 120 },
                    onCompleted: () => RemoveSubObjective(ref gotoObjective),
                    onAbandon: () => Fail("не могу донести до медотсека"));
                return;

            case Phase.Harvest:
                if (!Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) return;
                // Vanilla: no organs to take (the parts are Neurotrauma's) — the sentence is carried out with cyanide.
                if (!AfflictionPrefab.Prefabs.ContainsKey("brainremoved".ToIdentifier()))
                {
                    Execute();
                    return;
                }
                character.Report($"{Donor.Name}… Медицина этого не забудет.", identifier: $"ntcslogistics.harvested.{Donor.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
                report($"{character.Name}: {Justice.Carry(character, Donor)}");
                IsCompleted = true;
                return;
        }
    }
}

/// <summary>
/// The medical department's uniforms (the Legat's trauma-room cabinet): a white coat with mannitol and a defibrillator in its pockets
/// for the reanimator, a field coat with morphine for the surgeon, one with sutures for the traumatologist. Once his role is dealt, each
/// medic goes to the cabinet and changes into his: what he wore goes into the cabinet in its place, the pockets stay full — the kit of
/// his trade on him from the start. Once per role per round.
/// </summary>
internal sealed class UniformObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics uniform".ToIdentifier();
    internal override string About => $"форма: {uniform.Name}";
    internal override Character Target => character;

    /// <summary>Who changed into the uniform of which role this round.</summary>
    internal static readonly HashSet<(ushort Medic, NtcsBotAi.MedicRole Role)> Done = new();

    private readonly Item uniform;
    private readonly NtcsBotAi.MedicRole role;

    internal UniformObjective(Character character, AIObjectiveManager manager, Item uniform, NtcsBotAi.MedicRole role, Action<string> report)
        : base(character, manager, report)
    {
        this.uniform = uniform;
        this.role = role;
    }

    /// <summary>Marks of a trade in a uniform's pockets.</summary>
    private static string Mark(NtcsBotAi.MedicRole role) => role switch
    {
        NtcsBotAi.MedicRole.Resus => "mannitol",
        NtcsBotAi.MedicRole.Surgeon => "antidama1",
        _ => "suture",
    };

    /// <summary>The trade whose uniform he wears: the first of surgeon, reanimator, traumatologist he holds.</summary>
    internal static NtcsBotAi.MedicRole Primary(NtcsBotAi.MedicRole roles) =>
        roles == NtcsBotAi.MedicRole.All ? NtcsBotAi.MedicRole.None
        : roles.HasFlag(NtcsBotAi.MedicRole.Surgeon) ? NtcsBotAi.MedicRole.Surgeon
        : roles.HasFlag(NtcsBotAi.MedicRole.Resus) ? NtcsBotAi.MedicRole.Resus
        : roles.HasFlag(NtcsBotAi.MedicRole.Trauma) ? NtcsBotAi.MedicRole.Trauma : NtcsBotAi.MedicRole.None;

    internal static bool Wears(Character c, NtcsBotAi.MedicRole role) =>
        c.Inventory?.GetItemInLimbSlot(InvSlotType.InnerClothes) is { } worn && worn.ContainedItems.Any(i => i.Prefab.Identifier.Value == Mark(role));

    /// <summary>A uniform of the trade lying in a cabinet of our sub (not on anybody), with its kit in the pockets; the fullest first.</summary>
    internal static Item? Find(NtcsBotAi.MedicRole role)
    {
        if (Submarine.MainSub is not { } sub) return null;
        var mark = Mark(role);
        return Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.ParentInventory is ItemInventory
                && i.GetRootInventoryOwner() is not Character && i.AllowedSlots.Contains(InvSlotType.InnerClothes)
                && i.ContainedItems.Any(c => c.Prefab.Identifier.Value == mark))
            .OrderByDescending(i => i.ContainedItems.Count())
            .FirstOrDefault();
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (uniform.Removed || uniform.GetRootInventoryOwner() is Character other && other != character)
        {
            Done.Add((character.ID, role));
            IsCompleted = true;
            return;
        }
        if (character.HasEquippedItem(uniform))
        {
            Done.Add((character.ID, role));
            IsCompleted = true;
            return;
        }
        var cabinetItem = uniform.RootContainer ?? uniform;
        if (!Reach(cabinetItem, () => character.CanInteractWith(cabinetItem), "не могу дойти до шкафчика с формой")) return;
        var cabinet = uniform.ParentInventory;
        var old = character.Inventory.GetItemInLimbSlot(InvSlotType.InnerClothes);
        old?.Drop(character);
        if (!character.Inventory.TryPutItem(uniform, character, [InvSlotType.InnerClothes]))
        {
            if (old is not null) character.Inventory.TryPutItem(old, character, [InvSlotType.InnerClothes]);
            Fail("форма не надевается");
            return;
        }
        if (old is not null && cabinet?.TryPutItem(old, character) != true) { /* the old one stays on the floor by the cabinet */ }
        Done.Add((character.ID, role));
        character.Report($"Переоделся по форме — {NtcsBotAi.MedicTeam.Name(role)}.", identifier: "ntcslogistics.uniform".ToIdentifier(), minDurationBetweenSimilar: 5);
        report($"{character.Name}: надел форму {uniform.Name} ({NtcsBotAi.MedicTeam.Name(role)}): {string.Join(", ", uniform.ContainedItems.GroupBy(i => i.Name).Select(g => $"{g.Key} ×{g.Count()}"))}");
        IsCompleted = true;
    }
}
