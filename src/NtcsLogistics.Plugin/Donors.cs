using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// The hopeless and their organs (Neurotrauma). A man of ours who is certain to die (<see cref="Hopeless"/>) goes into the stasis bag, is
/// carried to the surgery, and the medic takes his organs out into the refrigerated container. The medics transplant only organs from
/// there. When an organ given by a player saves somebody, the medical fund pays him its full price.
/// </summary>
internal static class Donors
{
    /// <summary>Mark on an organ: «ntcsdonor:p:Name» — p for a player's, b for a bot's. Kept in the save with the item.</summary>
    private const string Mark = "ntcsdonor:";
    private static readonly Identifier Refrigerated = "refrigerated".ToIdentifier();
    internal static readonly Identifier Bag = "stasisbag".ToIdentifier();

    /// <summary>A worse organ is kept, but not transplanted.</summary>
    private const float SoundEnough = 50;

    /// <summary>Organ, the affliction of its damage, of its absence, and the item.</summary>
    internal static readonly (string Kind, string Damage, string Removed, string Item)[] Organs =
    [
        ("почки", "kidneydamage", "kidneyremoved", "kidneytransplant_q1"),
        ("печень", "liverdamage", "liverremoved", "livertransplant_q1"),
        ("лёгкие", "lungdamage", "lungremoved", "lungtransplant_q1"),
        ("сердце", "heartdamage", "heartremoved", "hearttransplant_q1"),
    ];

    /// <summary>Since when somebody is hopeless; and those who already are in the medics' hands.</summary>
    private static readonly Dictionary<Character, double> since = new();
    internal static readonly HashSet<Character> Given = new();

    /// <summary>Of those, the ones no longer treated: in the bag, or under the knife. Till then the others keep his heart going.</summary>
    internal static readonly HashSet<Character> InHands = new();

    /// <summary>What the fund owes (it was short, or the man was not on the server).</summary>
    private static readonly Dictionary<string, int> debts = new();
    private static float timer, chillTimer;

    internal static void Reset() { since.Clear(); Given.Clear(); InHands.Clear(); told.Clear(); timer = 0; }

    internal static void Release(Character c)
    {
        Given.Remove(c);
        InHands.Remove(c);
        if (!c.IsDead) Justice.GivenToMedicine.Remove(c);
    }

    internal static bool Works => AfflictionPrefab.Prefabs.ContainsKey("heartremoved".ToIdentifier()) && ItemPrefab.Prefabs.ContainsKey("hearttransplant_q1".ToIdentifier());

    // ---------------------------------------------------------------- the organs

    internal static bool IsOrgan(string itemId) => itemId.EndsWith("transplant_q1", StringComparison.Ordinal) || itemId.EndsWith("transplant", StringComparison.Ordinal);

    private static string? MarkOf(Item item) => item.GetTags().Select(t => t.Value).FirstOrDefault(t => t.StartsWith(Mark, StringComparison.OrdinalIgnoreCase));

    /// <summary>May a medic transplant it: a donor's organ, sound, out of the refrigerated container (or already in his own hands).</summary>
    internal static bool Usable(Item item, Character? medic = null) => MarkOf(item) is not null
        && (item.Container?.HasTag(Refrigerated) == true && item.Condition >= SoundEnough || medic is not null && item.GetRootInventoryOwner() == medic && item.Condition > 0);

    /// <summary>A sound donor organ of this kind waits in a container of our sub.</summary>
    internal static bool Has(string itemId) => Submarine.MainSub is { } sub
        && Item.ItemList.Any(i => !i.Removed && i.Prefab.Identifier == itemId && i.Submarine == sub && i.GetRootInventoryOwner() is not Character { IsDead: false } && Usable(i));

    /// <summary>The dead organ this patient could get a new one for right now (its finding), for the medical team's roles.</summary>
    internal static bool CanReplace(string conditionId) => conditionId switch
    {
        "dead_heart" => Has("hearttransplant_q1"),
        "dead_lungs" => Has("lungtransplant_q1"),
        _ => false,
    };

    /// <summary>A refrigerated container of ours with room, the one in the surgery first.</summary>
    internal static Item? Container(Hull? surgery) => Submarine.MainSub is not { } sub ? null : Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && i.HasTag(Refrigerated) && i.OwnInventory is { } inv && !inv.IsFull() && i.GetRootInventoryOwner() is not Character
            && ItemPrefab.Prefabs.TryGet("hearttransplant_q1".ToIdentifier(), out var organ) && inv.CanProbablyBePut(organ))
        .OrderBy(i => i.CurrentHull == surgery ? 0 : 1).ThenBy(i => surgery is null ? 0 : Vector2.DistanceSquared(i.WorldPosition, surgery.WorldPosition)).FirstOrDefault();

    internal static Hull? Surgery(Character medic) => Submarine.MainSub is { } sub ? NtcsBotAi.MedicTeam.SurgeryRoomOf(sub) ?? Logistics.FindMedbay(medic) : null;

    /// <summary>Takes out the first organ still there and lays it in the cold. The report, or null when nothing is left to take.</summary>
    internal static string? TakeNext(Character medic, Character donor, Item container)
    {
        foreach (var (kind, damageId, removedId, itemId) in Organs)
        {
            if (Blood.Strength(donor, removedId) > 0 || !ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab)) continue;
            var damage = Blood.Strength(donor, damageId);
            var yield = Hopeless.Yield(damageId, damage);
            Blood.AddAffliction(donor, removedId, 100, medic);
            Blood.AddAffliction(donor, damageId, 100, medic);
            var mark = Mark + (IsPlayers(donor, out var name) ? "p:" : "b:") + name.Replace(",", " ");
            foreach (var condition in yield)
                Entity.Spawner?.AddItemToSpawnQueue(prefab, container.OwnInventory, Math.Clamp(condition, 1, 100), onSpawned: i => { i.AddTag(mark); Census.MarkOwned(i); });
            return yield.Count == 0 ? $"{kind} — негодны ({damage:0}% повреждения)" : $"{kind} — {string.Join(" и ", yield.Select(c => $"{c:0}%"))}";
        }
        return null;
    }

    /// <summary>Is there anything to take from him at all.</summary>
    private static bool HasOrgans(Character c) => Organs.Any(o => Blood.Strength(c, o.Removed) <= 0 && Hopeless.Yield(o.Damage, Blood.Strength(c, o.Damage)).Count > 0);

    private static bool IsPlayers(Character donor, out string name)
    {
        name = donor.Name;
#if SERVER
        // The client's own name: the character's may be another next round.
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character == donor) is { } client) { name = client.Name; return true; }
#endif
        return donor.IsPlayer || donor.IsRemotePlayer;
    }

    // ---------------------------------------------------------------- the hopeless

    private static VitalOrgans Read(Character c) => new(
        Blood.Strength(c, "heartdamage"), Blood.Strength(c, "lungdamage"), Blood.Strength(c, "neurotrauma"), Blood.Strength(c, "hypoxemia"),
        Blood.Strength(c, "cardiacarrest") > 0.1f, Has("hearttransplant_q1"), Has("lungtransplant_q1"));

    internal static string? Why(Character c) => Hopeless.Why(Read(c));

    internal static bool InBag(Character c) => c.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes)?.Prefab.Identifier == Bag;

    /// <summary>Every 2 s, where the bots' AI runs.</summary>
    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0 || !Works || Submarine.MainSub is not { } sub) return;
        timer = 2;
        Chill();
        var now = Timing.TotalTime;
        // The medic fell, or dropped the work: back to the others.
        var busy = Character.CharacterList.Where(b => b.IsBot && !b.IsDead && !b.IsIncapacitated).Select(b => b.AIController).OfType<HumanAIController>()
            .SelectMany(ai => ai.ObjectiveManager.Objectives.OfType<DonorObjective>()).Where(o => !o.Abandon && !o.IsCompleted).Select(o => o.Donor).ToHashSet();
        foreach (var c in Given.Where(c => !c.IsDead && !busy.Contains(c)).ToList()) Release(c);
        foreach (var c in Character.CharacterList.ToList())
        {
            if (!c.IsHuman || c.Removed || c.IsDead || c.Submarine != sub || !c.IsOurCrew() || Given.Contains(c) || MedicChore.GivenUp.Contains(c) || !c.IsIncapacitated
                || NtcsBotAi.SurgeryReader.PlayerSelecting(c) || NtcsBotAi.Runtime.Round is { } r && r.AssignedMedic(c.ID) is { } m && r.Operating(m) || Why(c) is not { } why)
            {
                since.Remove(c);
                continue;
            }
            // Not on one reading: Neurotrauma recounts every 2 s, and a shock may have just started the heart.
            if (!since.TryGetValue(c, out var from)) { since[c] = now; continue; }
            if (now - from < 5 || !HasOrgans(c)) continue;
            var medic = Character.CharacterList
                .Where(b => b.IsBot && b != c && !b.IsDead && !b.IsIncapacitated && b.IsOurCrew() && b.Submarine == sub && NtcsBotAi.DutyReader.IsMedicByJob(b)
                    && b.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.Any(o => o is DonorObjective)
                    && NtcsBotAi.Runtime.Round?.Operating(b.ID) != true)
                .OrderBy(b => NtcsBotAi.MedicTeam.Has(b.ID, NtcsBotAi.MedicRole.Surgeon) ? 0 : 1).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, c.WorldPosition)).FirstOrDefault();
            if (medic?.AIController is not HumanAIController { ObjectiveManager: var manager }) continue;
            if (Container(Surgery(medic)) is null) { Once(c, print, $"медслужба: {c.Name} безнадёжен ({why}), но холодильного контейнера с местом нет — органы не взять"); continue; }
            Given.Add(c);
            since.Remove(c);
            Justice.GivenToMedicine.Add(c);   // nobody's failure
            manager.Objectives.RemoveAll(o => o is FabricateObjective or SalvageObjective or StayInMedbayObjective);
            manager.AddObjective(new DonorObjective(medic, manager, c, m => print(m, Color.LightBlue)));
            medic.Report($"{c.Name} — безнадёжен: {why}. В стазис, органы — в холодильник.", Channel.Medic, identifier: $"ntcslogistics.hopeless.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"медслужба: {c.Name} — безнадёжен ({why}); донор, занимается {medic.Name}", Color.Orange);
        }
    }

    private static readonly HashSet<Character> told = new();
    private static void Once(Character c, Action<string, Color?> print, string line) { if (told.Add(c)) print(line, Color.Orange); }

    /// <summary>A transplant that came back unused (the operation was put off): from the medic's pockets into the cold, or it rots in minutes.</summary>
    private static void Chill()
    {
        chillTimer -= 2;
        if (chillTimer > 0) return;
        chillTimer = 10;
        foreach (var medic in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.Inventory is not null && NtcsBotAi.DutyReader.IsMedicByJob(c)))
        {
            if (NtcsBotAi.Runtime.Round?.Operating(medic.ID) == true) continue;
            foreach (var organ in medic.Inventory.AllItems.Where(i => MarkOf(i) is not null).ToList())
                if (Container(medic.CurrentHull) is { OwnInventory: { } cold } box && Vector2.Distance(box.WorldPosition, medic.WorldPosition) < 600) cold.TryPutItem(organ, medic);
        }
    }

    // ---------------------------------------------------------------- the money

    /// <summary>Whose organ it is, to be asked before it is used up.</summary>
    internal static string? OriginOf(Item item) => IsOrgan(item.Prefab.Identifier.Value) ? MarkOf(item) : null;

    /// <summary>The transplant took: the player who gave it gets the organ's full price from the medical fund.</summary>
    internal static void Took(string origin, string itemId, Character patient, Character surgeon)
    {
        var parts = origin[Mark.Length..].Split(':', 2);
        if (parts.Length < 2) return;
        var (player, donor) = (parts[0].Equals("p", StringComparison.OrdinalIgnoreCase), parts[1]);
        var whole = itemId.Replace("_q1", "");
        if (!ItemPrefab.Prefabs.TryGet(whole.ToIdentifier(), out var prefab)) return;
        surgeon.Report($"Орган прижился. {patient.Name}, скажи спасибо: {donor}.", Channel.Medic, identifier: $"ntcslogistics.transplant.{patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
        if (Logistics.Instance is not { } logistics) return;
        logistics.Tell($"пересадка: {prefab.Name} — {patient.Name}, донор {donor}{(player ? "" : " (бот, без выплаты)")}", Color.LightGreen);
        if (!player || GameMain.GameSession?.Campaign is null) return;
        debts[donor] = debts.GetValueOrDefault(donor) + (prefab.DefaultPrice?.Price ?? 0);
        PayDebts();
    }

    /// <summary>What the fund can pay now; the rest waits for money in it, and for the man himself.</summary>
    internal static void PayDebts()
    {
        if (GameMain.GameSession?.Campaign is not { } campaign) return;
        foreach (var (name, owed) in debts.ToList())
        {
            var pay = Math.Min(owed, Ledger.Fund);
            if (pay <= 0 || !Justice.PayPerson(campaign, name, pay)) continue;
            Ledger.Fund -= pay;
            if (owed > pay) debts[name] = owed - pay; else debts.Remove(name);
            Logistics.Instance?.Tell($"медфонд → {name}: {pay} € за орган{(owed > pay ? $", ещё должен {owed - pay} €" : "")}; в фонде {Ledger.Fund} €", Color.LightGreen);
        }
    }

    internal static void Save(XElement root)
    {
        foreach (var (name, owed) in debts) root.Add(new XElement("organdebt", new XAttribute("name", name), new XAttribute("owed", owed)));
    }

    internal static void Load(XElement? root)
    {
        debts.Clear();
        foreach (var e in root?.Elements("organdebt") ?? [])
            if (int.TryParse(e.Attribute("owed")?.Value, out var owed)) debts[e.Attribute("name")?.Value ?? ""] = owed;
    }

    internal static IEnumerable<string> Describe() => debts.Select(d => $"  за орган: {d.Key} — медфонд должен {d.Value} €");
}

/// <summary>
/// A hopeless man: the stasis bag on him (it stops the decay of brain and organs), to the surgery, the bag off, the organs out one by one
/// into the refrigerated container. The bag at once; the rest once nobody with a chance is waiting — in the bag he keeps for minutes.
/// </summary>
internal sealed class DonorObjective : MedicChore
{
    public override Identifier Identifier { get; set; } = "ntcs logistics donor organs".ToIdentifier();
    internal override string About => $"органы: {Donor.Name}";
    internal override Character Target => Donor;
    internal Character Donor { get; }

    private enum Phase { Bag, Carry, Cut }

    private const float SecondsPerOrgan = 4;

    private Phase phase = Phase.Bag;
    private float cutting;
    private readonly List<string> taken = new();

    internal DonorObjective(Character character, AIObjectiveManager manager, Character donor, Action<string> report) : base(character, manager, report) => Donor = donor;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // In the bag he waits: behind anyone whose life can still be saved (85), before all lighter work. Without it, every second spoils the organs.
        Priority = Abandon || IsCompleted ? 0 : phase == Phase.Cut && taken.Count > 0 || !Donors.InBag(Donor) ? 92 : FabricateObjective.Sticky(this, objectiveManager, 66);
        return Priority;
    }

    /// <summary>The bag nearest to him, from our stock.</summary>
    private Item? FindBag() => character.Inventory.FindItemByIdentifier(Donors.Bag)
        ?? Census.FindOwnUnits([Donors.Bag.Value], character).Where(i => i.GetRootInventoryOwner() is not Character)
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition)).FirstOrDefault();

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Donor.Removed) { IsCompleted = true; return; }
        // A donor organ came aboard meanwhile (somebody else's): he is no longer hopeless, the surgeon operates.
        if (!Donor.IsDead && taken.Count == 0 && Donors.Why(Donor) is null && Blood.Strength(Donor, "neurotrauma") < Hopeless.LostBrain)
        {
            Unbag();
            Donors.Release(Donor);
            if (character.SelectedCharacter == Donor) character.DeselectCharacter();
            report($"{character.Name}: {Donor.Name} уже не безнадёжен — снимаю стазис, лечим");
            IsCompleted = true;
            return;
        }
        if (phase != Phase.Bag) Donors.InHands.Add(Donor);
        switch (phase)
        {
            case Phase.Bag:
                if (Donor.IsDead || Donors.InBag(Donor)) { phase = Phase.Carry; return; }
                if (FindBag() is not { } bag)
                {
                    report($"{character.Name}: стазис-мешка нет — {Donor.Name} сразу в операционную");
                    phase = Phase.Carry;
                    return;
                }
                if (bag.GetRootInventoryOwner() != character)
                {
                    var shelf = bag.RootContainer ?? bag;
                    if (!Reach(shelf, () => character.CanInteractWith(shelf), "не могу дойти до стазис-мешка")) return;
                    if (!NtcsBotAi.ItemFinder.TakeItem(character, bag)) Fail("руки и карманы заняты — мешок не взять");
                    return;
                }
                if (!Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) return;
                // A suit, or the autopulse: it is of no use to him any more.
                Donor.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes)?.Drop(character);
                if (!Donor.Inventory.TryPutItem(bag, character, [InvSlotType.OuterClothes])) { Fail("мешок не надевается"); return; }
                report($"{character.Name}: {Donor.Name} в стазис-мешке");
                phase = Phase.Carry;
                return;

            case Phase.Carry:
                var room = Donors.Surgery(character);
                if (room is null || Donor.CurrentHull == room)
                {
                    if (character.SelectedCharacter == Donor) character.DeselectCharacter();
                    phase = Phase.Cut;
                    return;
                }
                if (Beds.InBed(Donor)) Beds.Release(Donor);
                if (character.SelectedCharacter != Donor)
                {
                    if (Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) character.SelectCharacter(Donor);
                    return;
                }
                TryAddSubObjective(ref gotoObjective,
                    constructor: () => new AIObjectiveGoTo(room, character, objectiveManager) { CloseEnough = 120 },
                    onCompleted: () => RemoveSubObjective(ref gotoObjective),
                    // No way there: the organs come out where he lies.
                    onAbandon: () => { RemoveSubObjective(ref gotoObjective); if (character.SelectedCharacter == Donor) character.DeselectCharacter(); phase = Phase.Cut; });
                return;

            case Phase.Cut:
                if (!Reach(Donor, () => character.CanInteractWith(Donor), $"не могу подойти к {Donor.Name}")) return;
                Unbag();
                if (cutting > 0) { cutting -= deltaTime; return; }
                cutting = SecondsPerOrgan;
                if (Donors.Container(Donors.Surgery(character)) is not { } cold)
                {
                    Finish("в холодильном контейнере нет места");
                    return;
                }
                if (Donors.TakeNext(character, Donor, cold) is { } organ) { taken.Add(organ); return; }
                Finish(null);
                return;
        }
    }

    private void Unbag()
    {
        if (Donors.InBag(Donor) && Donor.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) is { } bag
            && !NtcsBotAi.ItemFinder.StoreItem(character, bag)) bag.Drop(character);
    }

    private void Finish(string? short_)
    {
        if (taken.Count == 0 && !Donor.IsDead)
        {
            // Nothing was taken: he is left to the medics, as before.
            Donors.Release(Donor);
            Fail(short_ ?? "брать нечего");
            return;
        }
        if (!Donor.IsDead) Donor.Kill(CauseOfDeathType.Unknown, null);
        character.Report($"{Donor.Name}… Твои органы спасут других.", identifier: $"ntcslogistics.organs.{Donor.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        report($"{character.Name}: органы {Donor.Name} в холодильном контейнере: {string.Join("; ", taken)}{(short_ is null ? "" : $" ({short_})")}");
        IsCompleted = true;
    }
}
