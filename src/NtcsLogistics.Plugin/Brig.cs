using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The guardhouse and the morgue. A room named «Гауптвахта» (or «Морг», «Концлагерь», «brig», «morgue»; «…над Моргом» is not it),
/// else the room with a prison bed: arrested crewmen are carried there in handcuffs and held, the bodies (bagged) are laid there,
/// and the medical inventory of the sentenced is done there. On the Legat it is «Концлагерь» under «СБ Арсенал над Моргом» — the
/// hatch with the «МОРГ» sign, opened by the button in the arsenal. An attack on the crew or a killing counts: the first two arrests
/// end in the guardhouse, the third in the medical inventory (with Neurotrauma — the organs; in vanilla — cyanide). Drunkenness is
/// only held till sober and does not count.
/// The count is kept with the campaign.
/// </summary>
internal static class Brig
{
    internal const int Limit = 3;

    /// <summary>Held in the guardhouse: who, and when he may go (if sober by then).</summary>
    private static readonly Dictionary<ushort, double> held = new();

    /// <summary>Arrests so far, by person (the key of <see cref="Life.Key"/>).</summary>
    internal static readonly Dictionary<string, int> Arrests = new();

    private static float timer;

    internal static void Reset()
    {
        foreach (var d in disposal) if (!d.Item.Removed) d.Item.OrderedToBeIgnored = false;
        disposal.Clear();
        held.Clear();
        cached = null;
        cachedSub = null;
        disposalCheckedSub = null;
    }

    // The brig's sea hatches are looked for once per sub (tester's fix; it was a scan of every item each pass).
    private static Submarine? disposalCheckedSub;

    private static Hull? cached;
    private static Submarine? cachedSub;

    /// <summary>The guardhouse/morgue of our sub, or <c>null</c> where it has none.</summary>
    internal static Hull? Room()
    {
        if (Submarine.MainSub is not { } sub) return null;
        if (cachedSub == sub && (cached is null || !cached.Removed)) return cached;
        cachedSub = sub;
        cached = Hull.HullList.Where(h => h.Submarine == sub)
            .Select(h => (Hull: h, Score: Score(h)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).Select(x => x.Hull).FirstOrDefault();
        return cached;
    }

    private static int Score(Hull h)
    {
        var name = (h.RoomName ?? "").ToLowerInvariant();
        if (name.Contains("гаупвахт") || name.Contains("гауптвахт") || name.Contains("brig")) return 4;
        if (name.Contains("над морг")) return 0;
        if (name.Contains("морг") || name.Contains("morgue")) return 3;
        if (name.Contains("концлагер") || name.Contains("prison") || name.Contains("тюрьм") || name.Contains("карцер")) return 2;
        return Item.ItemList.Any(i => i.CurrentHull == h && i.Prefab.Identifier.Value.Contains("prisonbed")) ? 1 : 0;
    }

    /// <summary>Where a body or a prisoner is put down inside: by the prison bed or the cabinet, not at the hatch.</summary>
    internal static ISpatialEntity Spot(Hull room) =>
        Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == room && i.Prefab.Identifier.Value.Contains("prisonbed")) as ISpatialEntity
        ?? Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == room && i.GetComponent<ItemContainer>() is not null) as ISpatialEntity
        ?? room;

    /// <summary>Opens or shuts the doors and hatches of the room (the Legat's morgue hatch, normally worked by the arsenal's button).</summary>
    internal static void Door(Hull room, bool open)
    {
        foreach (var door in Item.ItemList.Select(i => i.GetComponent<Barotrauma.Items.Components.Door>()).Where(d => d?.LinkedGap is not null))
        {
            if (door!.LinkedGap.linkedTo.Count != 2 || !door.LinkedGap.linkedTo.Contains(room)) continue;
            if (door.IsOpen != open) door.TrySetState(open, isNetworkMessage: false, sendNetworkMessage: true);
        }
    }

    private static double openUntil;
    private static bool airing;
    private static readonly HashSet<Barotrauma.Items.Components.Door> disposal = new();

    /// <summary>
    /// The room's hatch straight into the sea (the Legat's morgue has one in its floor, for the bodies): never a way out for the bots.
    /// Someone took it as an exit and the morgue flooded — the sleeping prisoner and the officer died of the pressure (15:08).
    /// </summary>
    internal static bool IsDisposal(Barotrauma.Items.Components.Door d) => disposal.Contains(d);

    private static void MarkDisposalHatches()
    {
        if (Room() is not { } room || room.Submarine == disposalCheckedSub) return;
        disposalCheckedSub = room.Submarine;
        foreach (var door in SubCache.GetOuterDoors(room.Submarine))
        {
            if (door.LinkedGap is not { } g || !g.linkedTo.Contains(room) || !disposal.Add(door)) continue;
            door.Item.OrderedToBeIgnored = true;
            if (door.IsOpen) door.TrySetState(false, isNetworkMessage: false, sendNetworkMessage: true);
            Rkkf.Log($"гауптвахта: люк «{door.Item.Name}» из «{room.DisplayName}» прямо в море — ботам как выход запрещён", null);
        }
    }

    /// <summary>Someone is bringing a prisoner or a body in: the hatch opens and stays open a little while.</summary>
    internal static void Expect(Hull room)
    {
        openUntil = Timing.TotalTime + 15;
        Door(room, open: true);
    }

    /// <summary>
    /// The hatch: open while someone is being brought in or a free man (the officer, the medic) is still inside — from inside there is
    /// no button, he would be locked in with them; shut once only the held and the dead are left.
    /// </summary>
    private static void Watch()
    {
        if (Room() is not { } room || Timing.TotalTime < openUntil) return;
        var inside = Character.CharacterList.Where(c => c.IsHuman && !c.Removed && !c.IsDead && c.CurrentHull == room).ToList();
        var freeInside = inside.Any(c => !IsHeld(c) && !c.IsHandcuffed && !c.IsIncapacitated && !Security.IsSentenced(c));
        var prisoners = inside.Any(c => IsHeld(c) || c.IsHandcuffed);
        // Shut in for the whole trip: air is let in when it runs low.
        if (room.OxygenPercentage < 45) airing = true;
        else if (room.OxygenPercentage > 75) airing = false;
        if (freeInside || prisoners && airing) Door(room, open: true);
        else if (prisoners) Door(room, open: false);
    }

    internal static int Count(Character c) => Arrests.GetValueOrDefault(Life.Key(c));

    internal static bool IsHeld(Character c) => held.ContainsKey(c.ID);

    /// <summary>
    /// One more arrest on his record; returns the count. On the third, the sentence: the card goes to the medic (the medical inventory
    /// — the organs with Neurotrauma, cyanide in vanilla).
    /// </summary>
    internal static int Record(Character c, Character officer, string why, Action<string, Color?> log)
    {
        var n = Arrests[Life.Key(c)] = Count(c) + 1;
        if (n >= Limit)
        {
            held.Remove(c.ID);
            Security.Convict(c);
            officer.Report($"{c.Name}: третий арест ({why}). По Уставу — врачебная инвентаризация.", identifier: $"ntcslogistics.brig.third.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            Ustav.Notice(c, $"СБ, {officer.Name}: третий арест — приговор: врачебная инвентаризация.");
            Security.SentenceNow(c, $"третий арест ({why}) — врачебная инвентаризация");
        }
        else
            Ustav.Notice(c, $"СБ, {officer.Name}: арест {n} из {Limit} — {why}. На {Limit}-й — врачебная инвентаризация.");
        log($"гауптвахта: {c.Name} — арест {n}/{Limit} ({why})", Color.Orange);
        return n;
    }

    /// <summary>Held in the guardhouse: 3 minutes after the first arrest, 5 after the second; then freed once sober and awake.</summary>
    internal static void Hold(Character c) => held[c.ID] = Timing.TotalTime + (Count(c) >= 2 ? 300 : 180);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 5;
        Watch();
        MarkDisposalHatches();
        Security.RetrySentences();
        foreach (var (id, until) in held.ToList())
        {
            if (Entity.FindEntityByID(id) is not Character c || c.Removed || c.IsDead || Security.IsSentenced(c)) { held.Remove(id); continue; }
            if (Timing.TotalTime < until || Sobering.Drunk(c) > 0.5f || c.IsUnconscious) continue;
            held.Remove(id);
            foreach (var cuffs in c.Inventory?.FindAllItems(i => i.HasTag(Tags.HandLockerItem), recursive: false).ToList() ?? [])
                Entity.Spawner?.AddEntityToRemoveQueue(cuffs);
            if (Room() is { } room && c.CurrentHull == room) Door(room, open: true);
            Security.Bots().FirstOrDefault()?.Report($"{c.Name} отбыл на гауптвахте — свободен, к службе. Арестов: {Count(c)} из {Limit}.",
                identifier: $"ntcslogistics.brig.free.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"гауптвахта: {c.Name} отпущен (арестов {Count(c)}/{Limit})", Color.LightGreen);
        }
    }

    internal static void Save(XElement root)
    {
        foreach (var (name, n) in Arrests) root.Add(new XElement("arrests", new XAttribute("name", name), new XAttribute("n", n)));
    }

    internal static void Load(XElement? root)
    {
        Arrests.Clear();
        if (root is null) return;
        foreach (var e in root.Elements("arrests"))
            if (int.TryParse(e.Attribute("n")?.Value, out var n)) Arrests[e.Attribute("name")?.Value ?? ""] = n;
    }
}

/// <summary>
/// Asleep on arrest: a stun kept up for the time (3 minutes), instead of propofol (which under Neurotrauma can kill). He cannot walk off
/// or fight while the officer cuffs and carries him.
/// </summary>
internal static class Sleep
{
    internal const double ArrestSeconds = 180;
    private static readonly Dictionary<ushort, double> until = new();
    private static float timer;

    internal static void Put(Character c, double seconds)
    {
        var end = Timing.TotalTime + seconds;
        if (!until.TryGetValue(c.ID, out var was) || was < end) until[c.ID] = end;
        c.SetStun(5);
    }

    internal static bool IsAsleep(Character c) => until.TryGetValue(c.ID, out var t) && Timing.TotalTime < t;

    internal static void Reset() => until.Clear();

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        foreach (var (id, end) in until.ToList())
        {
            if (Entity.FindEntityByID(id) is not Character c || c.Removed || c.IsDead || Timing.TotalTime >= end) { until.Remove(id); continue; }
            if (c.Stun < 3) c.SetStun(5);
        }
    }
}
