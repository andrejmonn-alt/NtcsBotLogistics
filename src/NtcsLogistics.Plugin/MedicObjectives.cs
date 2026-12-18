using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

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
        Priority = Abandon || IsCompleted ? 0 : FabricateObjective.Sticky(this, objectiveManager, FabricateObjective.JobPriority);
        return Priority;
    }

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

    /// <summary>Is this body still work for the medic: not in the medical bay yet, or without a bag while a bag is on board?</summary>
    internal static bool NeedsCare(Character corpse, Hull medbay, bool bagAvailable) =>
        corpse.CurrentHull != medbay || (bagAvailable && !HasBag(corpse) && !Bagged.Contains(corpse));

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

        if (Corpse.CurrentHull != medbay)
        {
            if (character.SelectedCharacter != Corpse)
            {
                if (Reach(Corpse, () => character.CanInteractWith(Corpse), "не могу подойти к телу"))
                    character.SelectCharacter(Corpse);
                return;
            }
            // Dragging: walk to the medical bay with the body selected.
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(medbay, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => Fail("не могу донести до медотсека"));
            return;
        }

        if (character.SelectedCharacter == Corpse) character.DeselectCharacter();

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
            character.Speak($"{Corpse.Name}… покойся с миром.", identifier: "ntcslogistics.bodybag".ToIdentifier(), minDurationBetweenSimilar: 10);
        }
        report($"{character.Name}: тело {Corpse.Name} в медотсеке{(bagged ? ", мешок надет" : HasBag(Corpse) ? "" : ", мешка нет")}");
        IsCompleted = true;
    }
}

/// <summary>Goes to every crewmate whose blood type is unknown and finds it out with the blood analyzer (Neurotrauma).</summary>
internal sealed class BloodTestObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics blood test".ToIdentifier();
    internal override string About => $"анализ крови: {Patient.Name}";
    internal override Character Target => Patient;
    internal Character Patient { get; }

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
        Blood.Known[Patient.Name] = type;
        Blood.AddAffliction(Patient, "bloodloss", 1, character); // a drop of blood, as the analyzer takes
        character.Speak($"{Patient.Name}: группа крови {Blood.Label(type)}", identifier: $"ntcslogistics.bloodtype.{Patient.Name}".ToIdentifier(), minDurationBetweenSimilar: 60);
        report($"{character.Name}: {Patient.Name} — группа крови {Blood.Label(type)}");
        IsCompleted = true;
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
        character.Speak($"Спасибо, {Donor.Name}! Пакет O− — в банк крови.", identifier: "ntcslogistics.donation".ToIdentifier(), minDurationBetweenSimilar: 60);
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
    internal Hull Medbay { get; }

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

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any() || character.CurrentHull == Medbay) return;
        TryAddSubObjective(ref gotoObjective,
            constructor: () => new AIObjectiveGoTo(Medbay, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref gotoObjective),
            onAbandon: () => Fail("не могу дойти до медотсека"));
    }
}

/// <summary>What the medic on duty says to someone who comes into the medical bay.</summary>
internal static class Diagnosis
{
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "o_negative", "o_positive", "a_negative", "a_positive", "b_negative", "b_positive", "ab_negative", "ab_positive",
    };

    internal static string Of(Character patient)
    {
        var found = patient.CharacterHealth.GetAllAfflictions()
            .Where(a => !a.Prefab.IsBuff && !Hidden.Contains(a.Prefab.Identifier.Value)
                && a.Strength >= Math.Max(5f, a.Prefab.ShowInHealthScannerThreshold) && a.ShouldShowIcon(patient))
            .GroupBy(a => a.Prefab.Identifier)
            .Select(g => g.OrderByDescending(a => a.Strength).First())
            .OrderByDescending(a => a.Strength)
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

/// <summary>The highest measure, or a voluntary donor: the medic goes to the person and takes the body parts (<see cref="Justice.Carry"/>).</summary>
internal sealed class HarvestObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics harvest".ToIdentifier();
    internal override string About => Mode == NtcsLogistics.Core.Harvest.Mode.Sentence ? $"приговор: {Person.Name}" : $"донор: {Person.Name}";
    internal override Character Target => Person;
    internal Character Person { get; }
    internal NtcsLogistics.Core.Harvest.Mode Mode { get; }

    private readonly IReadOnlyList<string> victims;

    internal HarvestObjective(Character character, AIObjectiveManager manager, Character person, NtcsLogistics.Core.Harvest.Mode mode,
        IReadOnlyList<string> victims, Action<string> report)
        : base(character, manager, report)
    {
        Person = person;
        Mode = mode;
        this.victims = victims;
    }

    /// <summary>Above every other chore of the medic, like the blood draw.</summary>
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

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Person.Removed || Person.IsDead)
        {
            Fail($"{Person.Name} уже мёртв — органы погибли");
            return;
        }
        if (!Reach(Person, () => character.CanInteractWith(Person), $"не могу подойти к {Person.Name}")) return;

        character.Speak(Mode == NtcsLogistics.Core.Harvest.Mode.Sentence
                ? $"Приговор в отношении {Person.Name} приводится в исполнение."
                : $"{Person.Name}, спасибо. Медицина этого не забудет.",
            identifier: $"ntcslogistics.harvest.{Person.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        report($"{character.Name}: {Justice.Carry(character, Person, Mode, victims)}");
        IsCompleted = true;
    }
}
