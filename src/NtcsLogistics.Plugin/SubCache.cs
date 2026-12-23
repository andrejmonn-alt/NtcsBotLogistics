using Barotrauma;
using Barotrauma.Items.Components;

namespace NtcsLogistics;

/// <summary>
/// Shared zero-allocation cache of what many systems used to scan the whole world for on their own (tester's fix):
/// the submarine's repairables, turrets, outer doors, reactor container, oxygen sources, hulls and outer gaps (rebuilt at most
/// every 1.5 s), and our crew, our bots, hostiles, husks, musicians, the captain bot and the navigator bot (rebuilt at most every 0.5 s).
/// The lists are reused: callers read them and never keep or change them.
/// </summary>
internal static class SubCache
{
    private const double ItemTtl = 1.5;
    private const double CrewTtl = 0.5;

    private static Submarine? cachedSub;
    private static double itemStamp = -10.0;
    private static double crewStamp = -10.0;

    private static readonly List<(Item Item, Repairable Rep)> repairables = new(64);
    private static readonly List<(Item Item, Turret Turret)> turrets = new(16);
    private static readonly List<Door> outerDoors = new(16);
    private static readonly List<Item> oxygenSources = new(32);
    private static readonly List<Hull> hulls = new(32);
    private static readonly List<Gap> outerGaps = new(32);
    private static ItemContainer? reactorContainer;

    private static readonly List<Character> ourCrew = new(24);
    private static readonly List<Character> ourBots = new(24);
    private static readonly List<Character> hostiles = new(32);
    private static readonly List<Character> husks = new(16);
    private static readonly List<Character> musicians = new(8);
    private static Character? captainBot;
    private static Character? navigatorBot;

    private static readonly Identifier InstrumentTag = "instrument".ToIdentifier();
    private static readonly Identifier OxygenSourceTag = "oxygensource".ToIdentifier();

    internal static void Invalidate()
    {
        itemStamp = -10.0;
        crewStamp = -10.0;
    }

    internal static void Clear()
    {
        cachedSub = null;
        itemStamp = -10.0;
        crewStamp = -10.0;
        repairables.Clear();
        turrets.Clear();
        outerDoors.Clear();
        oxygenSources.Clear();
        hulls.Clear();
        outerGaps.Clear();
        reactorContainer = null;
        ourCrew.Clear();
        ourBots.Clear();
        hostiles.Clear();
        husks.Clear();
        musicians.Clear();
        captainBot = null;
        navigatorBot = null;
    }

    private static bool SamePlayerCluster(Submarine? s, Submarine main)
    {
        if (s == null) return false;
        if (s == main) return true;
        var info = s.Info;
        return info != null && info.IsPlayer && main.IsConnectedTo(s);
    }

    private static void EnsureItems(Submarine sub)
    {
        var now = Timing.TotalTime;
        if (sub == cachedSub && now >= itemStamp && now - itemStamp < ItemTtl) return;
        cachedSub = sub;
        itemStamp = now;
        repairables.Clear();
        turrets.Clear();
        outerDoors.Clear();
        oxygenSources.Clear();
        hulls.Clear();
        outerGaps.Clear();
        reactorContainer = null;
        var items = Item.ItemList;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null || item.Removed) continue;
            var itemSub = item.Submarine;
            if (itemSub == null) continue;
            var own = itemSub == sub;
            if (!own && !SamePlayerCluster(itemSub, sub)) continue;
            var rep = item.GetComponent<Repairable>();
            if (rep != null) repairables.Add((item, rep));
            if (!own) continue;
            var turret = item.GetComponent<Turret>();
            if (turret != null) turrets.Add((item, turret));
            var door = item.GetComponent<Door>();
            if (door != null && door.LinkedGap != null && !door.LinkedGap.IsRoomToRoom) outerDoors.Add(door);
            if (reactorContainer == null && item.GetComponent<Reactor>() != null) reactorContainer = item.GetComponent<ItemContainer>();
            if (item.HasTag(OxygenSourceTag)) oxygenSources.Add(item);
        }
        var hullList = Hull.HullList;
        for (int j = 0; j < hullList.Count; j++)
        {
            var hull = hullList[j];
            if (hull != null && !hull.Removed && hull.Submarine == sub) hulls.Add(hull);
        }
        var gapList = Gap.GapList;
        for (int k = 0; k < gapList.Count; k++)
        {
            var gap = gapList[k];
            if (gap != null && !gap.Removed && gap.Submarine == sub && !gap.IsRoomToRoom) outerGaps.Add(gap);
        }
    }

    private static void EnsureCrew()
    {
        var now = Timing.TotalTime;
        if (now >= crewStamp && now - crewStamp < CrewTtl) return;
        crewStamp = now;
        ourCrew.Clear();
        ourBots.Clear();
        hostiles.Clear();
        husks.Clear();
        musicians.Clear();
        captainBot = null;
        navigatorBot = null;
        Character? captain = null;
        Character? navigator = null;
        var list = Character.CharacterList;
        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (c == null || c.Removed || c.IsDead) continue;
            if (c.IsHuman && c.IsOurCrew())
            {
                ourCrew.Add(c);
                if (c.IsBot)
                {
                    ourBots.Add(c);
                    if (!c.IsIncapacitated)
                    {
                        if (c.HasJob("captain") && (captain == null || c.ID < captain.ID)) captain = c;
                        if (c.HasJob("assistant") && (navigator == null || c.ID < navigator.ID)) navigator = c;
                    }
                }
                var held = c.HeldItems;
                if (held == null) continue;
                foreach (var item in held)
                {
                    if (item != null && item.HasTag(InstrumentTag))
                    {
                        musicians.Add(c);
                        break;
                    }
                }
            }
            else
            {
                if (c.IsHostile()) hostiles.Add(c);
                if (!c.IsHuman && c.SpeciesName.Value.Contains("husk", StringComparison.OrdinalIgnoreCase)) husks.Add(c);
            }
        }
        captainBot = captain;
        navigatorBot = navigator;
    }

    internal static List<(Item Item, Repairable Rep)> GetRepairables(Submarine sub) { EnsureItems(sub); return repairables; }
    internal static List<(Item Item, Turret Turret)> GetTurrets(Submarine sub) { EnsureItems(sub); return turrets; }
    internal static List<Door> GetOuterDoors(Submarine sub) { EnsureItems(sub); return outerDoors; }
    internal static ItemContainer? GetReactorContainer(Submarine sub) { EnsureItems(sub); return reactorContainer; }
    internal static List<Item> GetOxygenSources(Submarine sub) { EnsureItems(sub); return oxygenSources; }
    internal static List<Hull> GetHulls(Submarine sub) { EnsureItems(sub); return hulls; }
    internal static List<Gap> GetOuterGaps(Submarine sub) { EnsureItems(sub); return outerGaps; }

    internal static List<Character> GetOurCrew() { EnsureCrew(); return ourCrew; }
    internal static List<Character> GetOurBots() { EnsureCrew(); return ourBots; }
    internal static List<Character> GetHostiles() { EnsureCrew(); return hostiles; }
    internal static List<Character> GetHusks() { EnsureCrew(); return husks; }
    internal static List<Character> GetMusicians() { EnsureCrew(); return musicians; }

    internal static Character? CaptainBot()
    {
        EnsureCrew();
        if (captainBot != null && (captainBot.Removed || captainBot.IsDead || captainBot.IsIncapacitated))
        {
            crewStamp = -10.0;
            EnsureCrew();
        }
        return captainBot;
    }

    internal static Character? NavigatorBot()
    {
        EnsureCrew();
        if (navigatorBot != null && (navigatorBot.Removed || navigatorBot.IsDead || navigatorBot.IsIncapacitated))
        {
            crewStamp = -10.0;
            EnsureCrew();
        }
        return navigatorBot;
    }
}
