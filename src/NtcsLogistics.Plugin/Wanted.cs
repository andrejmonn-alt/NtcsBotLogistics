using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Personal reputation, the wanted list and prison.
///
/// The faction's reputation (the game's) changes only for what the crew does as a crew: the sub's guns, missions, or an outrage in
/// which a quarter of the crew or more took part. A single player's attack on a faction's people (−5; on its soldiers −10), a theft
/// (−3) or a killing (−20) is his alone: the game's loss to the faction is cancelled and he loses personal standing instead.
/// Personal standing = his own record; everyone starts at 0. At every outpost stop it moves one point: back towards 0 (a misdeed fades
/// with time), or down towards the faction's own standing while that is negative. Wanted, in three steps:
///   −10: arrested only at an outpost of that faction and only while he is in it (not aboard our sub) — its guards cuff him, put him
///        to sleep with propofol and carry him to its brig;
///   −30: also at every inspection — the outpost's squad (or the Coalition patrol's guards) take him from our sub the same way;
///   −50: an arrest shuttle comes for him on the next crossing, 15 minutes in — paralysed instead of put to sleep.
/// Taken by a shuttle he is gone — a spectator — until an outpost of that faction, where he wakes up in its brig in prison clothes
/// and handcuffs with his own headset. Brought aboard our sub from a brig, he is free (and no longer wanted).
/// The last player alive in the game is never taken away by a shuttle (the campaign would end).
/// </summary>
internal static class Wanted
{
    internal const float Threshold = -10, Inspected = -30, Hunted = -50;
    internal const float Attack = 5, Military = 10, Theft = 3, Murder = 20;
    internal const double CollectiveShare = 0.25;

    /// <summary>(player, faction) → personal offset from the faction's reputation (negative: worse).</summary>
    private static readonly Dictionary<(string Player, string Faction), float> offsets = new();
    /// <summary>Prisoners: player → the faction that holds him.</summary>
    internal static readonly Dictionary<string, string> Prisoners = new();
    private static readonly Dictionary<(string, string), double> recent = new();       // (attacker, victim) → last counted blow
    private static readonly List<(double At, string Player, string Faction)> offences = new();
    private static readonly HashSet<ushort> murders = new();
    private static Harmony? harmony;
    internal static string Status { get; private set; } = "не подключено";
    internal static Action<string, Color?> Log = (_, _) => { };

    // ---------------------------------------------------------------- the game's reputation losses

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.wanted");
            var attacked = AccessTools.Method(typeof(CampaignMode), nameof(CampaignMode.OutpostNPCAttacked));
            var stolen = AccessTools.Method(typeof(HumanAIController), nameof(HumanAIController.ApplyStealingReputationLoss));
            if (attacked is null || stolen is null) { Status = "методы игры не найдены — репутация как в игре"; return; }
            harmony.Patch(attacked, prefix: new HarmonyMethod(typeof(Wanted), nameof(OnNpcAttacked)));
            harmony.Patch(stolen, prefix: new HarmonyMethod(typeof(Wanted), nameof(OnStolen)));
            if (AccessTools.Method(typeof(HumanAIController), nameof(HumanAIController.ItemTaken)) is { } taken)
                harmony.Patch(taken, prefix: new HarmonyMethod(typeof(Wanted), nameof(TakePrefix)), postfix: new HarmonyMethod(typeof(Wanted), nameof(TakePostfix)));
            if (AccessTools.Method(typeof(Location), nameof(Location.RegisterTakenItems)) is { } register)
                harmony.Patch(register, prefix: new HarmonyMethod(typeof(Wanted), nameof(RoundEndPrefix)), postfix: new HarmonyMethod(typeof(Wanted), nameof(RoundEndPostfix)));
            Status = "личная репутация включена";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        ClearHullWatches();
        try
        {
            harmony?.UnpatchSelf();
            harmony = null;
        }
        catch { /* closing */ }
    }

    /// <summary>Takes the hull-fire handlers off the walls they were put on (round start/end and unload; tester's leak fix).</summary>
    internal static void ClearHullWatches()
    {
        foreach (var (wall, handler) in watchedWalls)
        {
            try
            {
                if (wall != null && !wall.Removed) wall.OnHealthChanged -= handler;
            }
            catch { /* closing */ }
        }
        watchedWalls.Clear();
    }

    /// <summary>The game's loss for hurting a faction's NPC: a personal matter unless a quarter of the crew is in it.</summary>
    private static bool OnNpcAttacked(Character npc, Character attacker, AttackResult attackResult)
    {
        try
        {
            if (!Logistics.RunsAi || npc is null || attacker is null || attacker.IsBot || !attacker.IsOurCrew() || attackResult.Damage <= 0) return true;
            // The game calls this for every blow and checks inside that the victim is an outpost's (or visitor's) person: so must we.
            // Our own crew (our bots, our security) is never a faction's people — the ship's own justice handles that.
            if (npc.IsOurCrew() || npc.TeamID != CharacterTeamType.FriendlyNPC) return true;
            // A blow to a body (stripping it, carrying it, a stray shot into it) is not violence: no offence to the faction, not even the game's own reputation loss.
            if (npc.IsDead) return false;
            // An ordinary sub's people belong to nobody: the price is paid when it is sunk (PasserVisit).
            if (PasserVisit.Was(npc)) return false;
            var faction = FactionOf(npc);
            if (faction is null) return true;
            Ideology.Offended(attacker, faction, $"ранил {npc.Name}");
            // Fired from our sub (a turret, at a man in another sub or out in the water): the crew's act — the faction's
            // reputation drops, as in the game.
            if (FromSub(attacker, npc))
            {
                offences.Add((Timing.TotalTime, attacker.Name, faction));
                Log($"репутация: {attacker.Name} — огонь с подлодки по {npc.Name}: потеря у фракции «{FactionName(faction)}» (действие экипажа)", Color.Orange);
                return true;
            }
            if (recent.TryGetValue((attacker.Name, npc.Name), out var at) && Timing.TotalTime - at < 10) return !Personal(attacker, faction);
            recent[(attacker.Name, npc.Name)] = Timing.TotalTime;
            var military = npc.HasJob("securityofficer") || npc.HasJob("captain");
            offences.Add((Timing.TotalTime, attacker.Name, faction));
            if (!Personal(attacker, faction)) return true;   // a crew's outrage: the faction's reputation drops, as in the game
            Offence(attacker, faction, military ? Military : Attack, military ? $"нападение на военного ({npc.Name})" : $"нападение на {npc.Name}");
            return false;
        }
        catch { return true; }
    }

    /// <summary>At a ship's gun (a periscope or other controller selected), or far off in another sub.</summary>
    private static bool FromSub(Character attacker, Character npc) =>
        attacker.SelectedItem?.Components.Any(c => c.GetType().Name == "Controller") == true
        || attacker.SelectedSecondaryItem?.Components.Any(c => c.GetType().Name == "Controller") == true
        || attacker.Submarine is { } s && s == Submarine.MainSub && npc.Submarine != s && Vector2.Distance(attacker.WorldPosition, npc.WorldPosition) > 800;

    private static readonly Dictionary<Structure, Structure.OnHealthChangedHandler> watchedWalls = new();
    private static readonly Dictionary<string, (double At, float Total)> hullFire = new();

    /// <summary>
    /// Hits on a faction's sub fired from ours (turrets, depth charges, a gun through the window): the faction's reputation drops
    /// −1 for every volley (hits within 3 s count as one), up to −15 a round — the crew's act, not a person's.
    /// </summary>
    internal static void WatchHull(Submarine sub, string faction)
    {
        var walls = Structure.WallList;
        for (int i = 0; i < walls.Count; i++)
        {
            var wall = walls[i];
            if (wall == null || wall.Removed || wall.Submarine != sub || watchedWalls.ContainsKey(wall)) continue;
            Structure.OnHealthChangedHandler handler = (attacker, damage) =>
            {
                try
                {
                    if (damage <= 0 || attacker is null || !attacker.IsOurCrew() || !Logistics.RunsAi) return;
                    var now = Timing.TotalTime;
                    var (at, total) = hullFire.GetValueOrDefault(faction);
                    if (now - at < 3 || total >= 15) return;
                    hullFire[faction] = (now, total + 1);
                    GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Reputation.AddReputation(-1);
                    offences.Add((now, attacker.Name, faction));
                    Log($"репутация: огонь с подлодки по «{sub.Info.Name}» ({attacker.Name}) — «{FactionName(faction)}» −1 (за рейс −{total + 1})", Color.Orange);
                    Ideology.Offended(attacker, faction, $"стрелял по «{sub.Info.Name}»");
                    if (faction == "rkkf") Rkkf.OffendSub(attacker, Log);
                }
                catch { }
            };
            watchedWalls[wall] = handler;
            wall.OnHealthChanged += handler;
        }
    }

    // ---------------------------------------------------------------- theft: seen or not

    /// <summary>The game is tallying, as the sub leaves the outpost, what was stolen: thefts nobody saw.</summary>
    private static bool roundEnd;
    /// <summary>The item being taken right now, and whether anyone at the outpost saw it (the game charges reputation only then).</summary>
    private static Item? taking;
    private static bool seen;

    private static readonly HashSet<ushort> praised = new();

    private static void TakePrefix(Item item, out bool __state)
    {
        // Only a theft from an outpost counts: at sea the game marks some of our own things too (they were bought or found
        // "illegitimate"), and the crew praised the player for taking his own fuel rods and suit.
        __state = item?.StolenDuringRound != false || Level.Loaded?.Type != LevelData.LevelType.Outpost || item.Submarine is not { Info.IsOutpost: true };
        taking = item;
        seen = false;
    }

    /// <summary>
    /// A theft nobody at the outpost saw (the game noticed no witness, no camera): no penalty at all, and our bots — those who saw it —
    /// praise the thief: taken from the station, for the crew.
    /// </summary>
    private static void TakePostfix(Item item, Character thief, bool __state)
    {
        try
        {
            var wasSeen = seen;
            taking = null;
            seen = false;
            if (__state || item is null || !item.StolenDuringRound || !Logistics.RunsAi) return;
            if (thief is null || thief.IsBot || !thief.IsOurCrew() || !praised.Add(item.ID)) return;
            // Seen or not: a convinced crewmate near scolds a theft from the outpost he stands for.
            Barter.Row(thief, thief.WorldPosition, item.Name);
            if (wasSeen) return;
            Log($"кража без свидетелей: {thief.Name} — «{item.Name}», со станции никто не видел", Color.LightGreen);
            Esteem.Deed(thief, 2, "loot", $"тихо раздобыл на станции «{item.Name}» для экипажа", cap: 8);
        }
        catch { }
    }

    private static void RoundEndPrefix() => roundEnd = true;
    private static void RoundEndPostfix() => roundEnd = false;

    /// <summary>The game's loss for a stolen item: always the thief's own.</summary>
    private static bool OnStolen(Item item, ref float __result)
    {
        try
        {
            // The game's end-of-visit charge for every stolen item, seen or not: an unseen theft costs nothing.
            if (roundEnd)
            {
                if (item.StolenDuringRound) Log($"кража «{item.Name}» прошла незамеченной — без штрафа", null);
                __result = 0;
                return false;
            }
            if (taking == item) seen = true;
            if (!Logistics.RunsAi || item.GetRootInventoryOwner() is not Character { IsBot: false } thief || !thief.IsOurCrew()) return true;
            var faction = GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value;
            if (string.IsNullOrEmpty(faction)) return true;
            Offence(thief, faction, Theft, $"кража «{item.Name}»");
            Esteem.Deed(thief, -2, "theft", "ворует на аванпостах, а отвечать за это всем нам", cap: 8);
            __result = 0;
            return false;
        }
        catch { return true; }
    }

    /// <summary>Within the last two minutes fewer than a quarter of our crew offended this faction: a personal matter.</summary>
    private static bool Personal(Character attacker, string faction)
    {
        offences.RemoveAll(o => Timing.TotalTime - o.At > 120);
        var crew = Character.CharacterList.Count(c => !c.IsDead && c.IsHuman && c.IsOurCrew());
        var involved = offences.Where(o => o.Faction == faction).Select(o => o.Player).Distinct().Count();
        return crew == 0 || involved < Math.Ceiling(crew * CollectiveShare);
    }

    /// <summary>The faction a person belongs to: a visiting crew's (RKKF, the Coalition patrol), his own, or the outpost's.</summary>
    internal static string? FactionOf(Character npc)
    {
        if (PasserVisit.Was(npc)) return null;   // of no faction
        if (Rkkf.VisitOf(npc) is { } visit) return visit.Faction;
        if (!npc.Faction.IsEmpty) return npc.Faction.Value;
        return GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value;
    }

    // ---------------------------------------------------------------- personal standing

    private static float FactionRep(string faction) => GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Reputation.Value ?? 0;

    /// <summary>
    /// His personal record with the faction: only what he did himself. The faction's own reputation (the crew's, the game's) no longer
    /// counts here — a campaign where the faction already stood at −10 or lower put every player on the wanted list at once, and the
    /// guards arrested the whole crew at its first outpost. A bad standing of the crew is the game's business (prices, hostility).
    /// </summary>
    internal static float Standing(string player, string faction) => offsets.GetValueOrDefault((player, faction));

    internal static bool IsWanted(string player, string faction) => Standing(player, faction) <= Threshold;

    /// <summary>Our players at or below <paramref name="level"/> with the faction, not already held.</summary>
    internal static IEnumerable<Character> WantedAboard(string faction, float level = Threshold) => Character.CharacterList
        .Where(c => !c.IsBot && !c.IsDead && c.IsHuman && c.IsOurCrew() && Standing(c.Name, faction) <= level && !Prisoners.ContainsKey(c.Name));

    internal static bool AnyWanted(string faction, float level = Threshold) => WantedAboard(faction, level).Any();

    // ---------------------------------------------------------------- arrests

    /// <summary>Arrests under way (outpost guards, inspection squads, patrol guards).</summary>
    internal static readonly List<AbductObjective> Arrests = new();

    /// <summary>A guard making a warranted arrest: our security leaves him alone.</summary>
    internal static bool LawfulArrest(Character attacker) => Arrests.Any(a => a.Arrester == attacker && a.Live);

    internal static bool BeingArrested(Character target) => Arrests.Any(a => a.Target == target && a.Live);

    /// <summary>Sends <paramref name="guard"/> after <paramref name="target"/>: cuffs, sleep (or paralysis), carried to <paramref name="destination"/>.</summary>
    internal static AbductObjective? Arrest(Character guard, Character target, Hull destination, bool paralyse, Func<bool> stillOn, Action? onDone,
        bool sedated = false)
    {
        if (guard.AIController is not HumanAIController ai) return null;
        ArrestGear(guard);
        Rkkf.GrantAccess(new[] { guard });
        var job = new AbductObjective(guard, ai.ObjectiveManager, target, destination, paralyse, stillOn, onDone, Log) { Sedated = sedated };
        ai.ObjectiveManager.AddObjective(job);
        Arrests.Add(job);
        return job;
    }

    /// <summary>A stun gun with darts and handcuffs for the guard who makes the arrest.</summary>
    private static void ArrestGear(Character g)
    {
        if (g.Inventory is not { } inv) return;
        if (inv.FindItem(i => i.HasTag(Tags.StunnerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("stungun".ToIdentifier(), out var gun))
            Entity.Spawner?.AddItemToSpawnQueue(gun, inv, onSpawned: s =>
            {
                if (!ItemPrefab.Prefabs.TryGet("stungundart".ToIdentifier(), out var dart)) return;
                if (s.OwnInventory is { } mag) Entity.Spawner?.AddItemToSpawnQueue(dart, mag);
                for (var i = 0; i < 3; i++) Entity.Spawner?.AddItemToSpawnQueue(dart, inv);
            });
        if (inv.FindItem(i => i.HasTag(Tags.HandLockerItem), recursive: true) is null && ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var cuffs))
            Entity.Spawner?.AddItemToSpawnQueue(cuffs, inv);
    }

    private static float watch;

    /// <summary>−10: at an outpost of the faction, a wanted player who walks into it is arrested by its guards and put in its brig.</summary>
    private static void OutpostWatch(float deltaTime, Action<string, Color?> print)
    {
        watch -= deltaTime;
        if (watch > 0) return;
        watch = 2;
        foreach (var a in Arrests.ToList())
        {
            if (a.IsCompleted) { a.OnDone?.Invoke(); Arrests.Remove(a); }
            else if (a.Abandon) Arrests.Remove(a);
        }
        if (Level.Loaded is not { Type: LevelData.LevelType.Outpost } || Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost) is not { } outpost) return;
        if (GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value is not { } faction) return;
        if (Prison.BrigOf(outpost) is not { } brig) return;
        foreach (var target in WantedAboard(faction).Where(c => c.Submarine == outpost && !BeingArrested(c)).ToList())
        {
            var guard = Character.CharacterList
                .Where(g => !g.IsDead && !g.IsIncapacitated && g.IsHuman && g.TeamID == CharacterTeamType.FriendlyNPC && g.AIController is HumanAIController
                    && g.Submarine == outpost && Inspection.Guardsman(g) && !Arrests.Any(a => a.Arrester == g && a.Live))
                .OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, target.WorldPosition)).FirstOrDefault();
            if (guard is null) { print($"розыск: {target.Name} на аванпосте «{FactionName(faction)}», но свободной охраны нет", Color.Gray); break; }
            var who = target;
            // Back aboard our sub before they got hold of him: off the hook (unless he is wanted badly enough to be taken from there too).
            bool StillOn() => who.IsHandcuffed || who.IsIncapacitated || who.Submarine == outpost || Standing(who.Name, faction) <= Inspected && Outpost.Docked();
            if (Arrest(guard, who, brig, paralyse: false, StillOn, () => Prison.Lock(who, faction, brig, print)) is null) continue;
            Ustav.Banner($"«{FactionName(faction)}»: охрана аванпоста задерживает разыскиваемого {who.Name}.");
            print($"розыск: {guard.Name} задерживает {who.Name} на аванпосте «{FactionName(faction)}»", Color.OrangeRed);
        }
    }

    internal static void Offence(Character who, string faction, float points, string why)
    {
        var wasWanted = IsWanted(who.Name, faction);
        offsets[(who.Name, faction)] = offsets.GetValueOrDefault((who.Name, faction)) - points;
        var now = Standing(who.Name, faction);
        var name = FactionName(faction);
        Log($"репутация: {who.Name} — {why}: −{points} у «{name}», личная {now:0} (розыск с {Threshold:0})", Color.Orange);
        Ustav.Notice(who, $"Личная репутация у «{name}»: −{points:0} ({why}), теперь {now:0}. Розыск — при {Threshold:0}.");
        if (!wasWanted && now <= Threshold)
        {
            Ustav.Banner($"«{name}» объявляет в розыск: {who.Name}.");
            Log($"розыск: {who.Name} — в розыске у «{name}»", Color.OrangeRed);
        }
    }

    /// <summary>An outpost's people killed by one of ours: −20 to the killer (counted once per body).</summary>
    private static float deadScan;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        Log = print;
        if (!Logistics.RunsAi) return;
        // Optimization: twice a second is enough (it walked every character at every frame).
        deadScan -= deltaTime;
        if (deadScan > 0) { OutpostWatch(deltaTime, print); return; }
        deadScan = 0.5f;
        CountStop(0.5f);
        foreach (var dead in Character.CharacterList.Where(c => c.IsDead && c.IsHuman && !c.IsOurCrew() && murders.Add(c.ID)).ToList())
        {
            if (dead.CauseOfDeath?.Killer is not { IsBot: false } killer || !killer.IsOurCrew() || FactionOf(dead) is not { } faction) continue;
            if (!Personal(killer, faction)) continue;
            Offence(killer, faction, Murder, $"убийство {dead.Name}");
        }
        OutpostWatch(deltaTime, print);
        Prison.Update(print);
    }

    /// <summary>The stop already counted (location and levels passed): a save loaded at the outpost does not count it again.</summary>
    private static string countedStop = "";
    private static float stopFor;

    /// <summary>
    /// Once a stop, 20 s after docking (everyone is in by then): every player's personal standing moves one point — back towards 0, or,
    /// with a faction the crew stands badly with, down towards the faction's own standing. So with the faction at −50 a clean man is
    /// wanted after ten stops, taken at searches after thirty and hunted by a shuttle after fifty; at −15 it stops at −15.
    /// </summary>
    private static void CountStop(float step)
    {
        if (GameMain.GameSession?.Campaign is not { Map: { } map } campaign || !Level.IsLoadedOutpost || !Outpost.Docked()) { stopFor = 0; return; }
        stopFor += step;
        if (stopFor < 20) return;
        var stop = $"{map.CurrentLocationIndex}:{campaign.TotalPassedLevels}";
        if (stop == countedStop) return;
        countedStop = stop;
        var players = Character.CharacterList.Where(c => !c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew() && !Prisoners.ContainsKey(c.Name)).ToList();
        var keys = players.SelectMany(p => campaign.Factions.Select(f => (Player: p.Name, Faction: f.Prefab.Identifier.Value)))
            .Where(k => k.Faction != "rkkf").Union(offsets.Keys.Where(k => !Prisoners.ContainsKey(k.Player))).ToList();
        foreach (var key in keys)
        {
            var was = offsets.GetValueOrDefault(key);
            var goal = Math.Min(0, FactionRep(key.Faction));
            var now = was > goal ? Math.Max(goal, was - 1) : Math.Min(goal, was + 1);
            if (now == was) continue;
            if (now == 0) offsets.Remove(key); else offsets[key] = now;
            Log($"репутация: {key.Player} у «{FactionName(key.Faction)}» — личная {now:0} (фракция {FactionRep(key.Faction):0}){(now <= Threshold ? " (в розыске)" : "")}", null);
            var line = new[] { Hunted, Inspected, Threshold }.Cast<float?>().FirstOrDefault(l => was > l && now <= l);
            if (line is null || players.FirstOrDefault(p => p.Name == key.Player) is not { } player) continue;
            Ustav.Notice(player, $"«{FactionName(key.Faction)}» плохо относится к нашему экипажу. Твоя личная репутация — {now:0}: "
                + (line == Hunted ? "за тобой пришлют арестный челнок." : line == Inspected ? "арестуют и при досмотре." : "ты в розыске на их аванпостах."));
        }
    }

    /// <summary>Out of prison (rescued): he has done his time — a clean record.</summary>
    internal static void Pardon(string player, string faction) => offsets.Remove((player, faction));

    internal static string FactionName(string faction) =>
        GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Prefab.Name.Value is { Length: > 0 } n ? n : faction;

    internal static IEnumerable<string> Describe()
    {
        yield return $"личная репутация ({Status}; розыск: {Threshold:0} — арест на их аванпосте, {Inspected:0} — и при досмотре, {Hunted:0} — челнок):";
        foreach (var ((p, f), v) in offsets) yield return $"  {p} у «{FactionName(f)}»: {Standing(p, f):0} (фракция {FactionRep(f):0}, личное {v:+0;-0}){(IsWanted(p, f) ? " — В РОЗЫСКЕ" : "")}";
        foreach (var (p, f) in Prisoners) yield return $"  {p} — в тюрьме у «{FactionName(f)}»";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("wanted", new XAttribute("stop", countedStop));
        foreach (var ((p, f), v) in offsets) e.Add(new XElement("standing", new XAttribute("player", p), new XAttribute("faction", f), new XAttribute("offset", v)));
        foreach (var (p, f) in Prisoners) e.Add(new XElement("prisoner", new XAttribute("player", p), new XAttribute("faction", f)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        offsets.Clear();
        Prisoners.Clear();
        countedStop = "";
        if (root?.Element("wanted") is not { } e) return;
        countedStop = e.Attribute("stop")?.Value ?? "";
        foreach (var x in e.Elements("standing"))
            if (float.TryParse(x.Attribute("offset")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                offsets[(x.Attribute("player")?.Value ?? "", x.Attribute("faction")?.Value ?? "")] = v;
        foreach (var x in e.Elements("prisoner")) Prisoners[x.Attribute("player")?.Value ?? ""] = x.Attribute("faction")?.Value ?? "";
    }

    internal static void OnRoundStarted()
    {
        ClearHullWatches();
        murders.Clear();
        recent.Clear();
        hullFire.Clear();
        Arrests.Clear();
        offences.Clear();
        Prison.OnRoundStarted();
    }
}

/// <summary>
/// Prison. A player taken away by a raid becomes a spectator (his character is removed; the campaign keeps his saved character).
/// Every round the game spawns him again: away from an outpost of the faction that holds him, he is made a spectator once more; at
/// such an outpost he is put in its brig (a room named security, brig or prison; else the room farthest from the docks), in prison
/// clothes and handcuffs, with his headset. Brought aboard our sub, he is free.
/// </summary>
internal static class Prison
{
    private static readonly HashSet<string> placed = new();

    internal static void OnRoundStarted() => placed.Clear();

    /// <summary>Taken away (the raid's shuttle undocked with him).</summary>
    internal static void Take(Character prisoner, string faction, Action<string, Color?> print)
    {
        Wanted.Prisoners[prisoner.Name] = faction;
        Ustav.Banner($"{prisoner.Name} арестован «{Wanted.FactionName(faction)}» и увезён. Ждёт суда в тюрьме их аванпоста.");
        print($"тюрьма: {prisoner.Name} увезён — до аванпоста «{Wanted.FactionName(faction)}»", Color.OrangeRed);
        Remove(prisoner);
    }

    private static void Remove(Character c)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(cl => cl.Character == c) is { } client)
            GameMain.Server.SetClientCharacter(client, null);
#endif
        Entity.Spawner?.AddEntityToRemoveQueue(c);
    }

    internal static void Update(Action<string, Color?> print)
    {
        if (Wanted.Prisoners.Count == 0) return;
        // A sailor (bot) taken from the outpost's cell back aboard our sub: free.
        foreach (var bot in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && Wanted.Prisoners.ContainsKey(c.Name) && Submarine.MainSub is { } s && c.Submarine == s).ToList())
        {
            Wanted.Prisoners.Remove(bot.Name);
            placed.Remove(bot.Name);
            Ustav.Banner($"{bot.Name} вызволен из тюрьмы аванпоста и снова на борту!");
            print($"тюрьма: {bot.Name} (бот) освобождён", Color.LightGreen);
        }
        foreach (var c in Character.CharacterList.Where(c => !c.IsBot && !c.IsDead && !c.Removed && Wanted.Prisoners.ContainsKey(c.Name)).ToList())
        {
            var faction = Wanted.Prisoners[c.Name];
            // Freed: aboard our sub.
            if (placed.Contains(c.Name) && Submarine.MainSub is { } sub && c.Submarine == sub)
            {
                Wanted.Prisoners.Remove(c.Name);
                Wanted.Pardon(c.Name, faction);
                Ustav.Banner($"{c.Name} освобождён из тюрьмы «{Wanted.FactionName(faction)}» и на борту!");
                print($"тюрьма: {c.Name} освобождён", Color.LightGreen);
                continue;
            }
            if (placed.Contains(c.Name)) continue;
            var here = GameMain.GameSession?.Campaign?.Map?.CurrentLocation;
            var outpost = Level.Loaded is { Type: LevelData.LevelType.Outpost } ? Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost) : null;
            if (outpost is null || here?.Faction?.Prefab.Identifier.Value != faction)
            {
                // Not their outpost: still behind bars somewhere else.
                print($"тюрьма: {c.Name} — в заключении у «{Wanted.FactionName(faction)}», здесь не их аванпост", null);
                Remove(c);
                continue;
            }
            placed.Add(c.Name);
            Jail(c, outpost, print, faction);
        }
    }

    /// <summary>The outpost's cell: a room named brig, prison, jail or security; else the room farthest from its docks.</summary>
    internal static Hull? BrigOf(Submarine outpost)
    {
        var rooms = Hull.HullList.Where(h => h.Submarine == outpost).ToList();
        return rooms.FirstOrDefault(h => new[] { "brig", "prison", "jail", "security", "тюрьм", "охран" }
                   .Any(w => h.RoomName.Contains(w, StringComparison.OrdinalIgnoreCase) || h.DisplayName.Value.Contains(w, StringComparison.OrdinalIgnoreCase)))
               ?? rooms.OrderByDescending(h => DockingPort.List.Where(p => p.Item.Submarine == outpost)
                   .Select(p => Vector2.Distance(p.Item.WorldPosition, h.WorldPosition)).DefaultIfEmpty(0).Min()).FirstOrDefault();
    }

    /// <summary>Arrested at the outpost and carried into its cell: a prisoner here, as he is.</summary>
    internal static void Lock(Character c, string faction, Hull brig, Action<string, Color?> print)
    {
        if (c.Removed || c.IsDead) return;
        Wanted.Prisoners[c.Name] = faction;
        placed.Add(c.Name);
        Dress(c, cuffs: !c.IsHandcuffed);
        Ustav.Banner($"{c.Name} арестован «{Wanted.FactionName(faction)}» и сидит в тюрьме этого аванпоста ({brig.DisplayName.Value}). Вызволите его на борт!");
        print($"тюрьма: {c.Name} в камере — {brig.DisplayName.Value}", Color.OrangeRed);
    }

    private static void Jail(Character c, Submarine outpost, Action<string, Color?> print, string faction)
    {
        if (BrigOf(outpost) is not { } brig) return;
        c.TeleportTo(brig.WorldPosition);
        Dress(c, cuffs: true);
        Ustav.Banner($"{c.Name} — в тюрьме «{Wanted.FactionName(faction)}» на этом аванпосте ({brig.DisplayName.Value}). Вызволите его на борт!");
        print($"тюрьма: {c.Name} в камере — {brig.DisplayName.Value}", Color.Orange);
    }

    private static void Dress(Character c, bool cuffs)
    {
        if (c.Inventory is { } inv)
        {
            void Wear(string id, InvSlotType slot)
            {
                if (!ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab)) return;
                if (inv.GetItemInLimbSlot(slot) is { } worn && worn.Prefab.Identifier != id) Entity.Spawner?.AddEntityToRemoveQueue(worn);
                Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: item => inv.TryPutItem(item, c, new List<InvSlotType> { slot }));
            }
            Wear("prisonerclothes", InvSlotType.InnerClothes);
            if (cuffs && ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var prefab))
                Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: item => inv.TryPutItem(item, c, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }));
        }
    }
}

/// <summary>
/// A warranted arrest: the game's arrest (stun gun, then handcuffs), then propofol (or, for the most wanted, a paralysing shot), then
/// carried to <see cref="destination"/> (the outpost's cell or the patrol shuttle). Done when he is there.
/// </summary>
internal sealed class AbductObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics abduct".ToIdentifier();
    protected override bool AllowInAnySub => true;
    public override bool IgnoreUnsafeHulls => true;
    /// <summary>Already cuffed and asleep (carried on to the shuttle after a redock): straight to carrying.</summary>
    internal bool Sedated { init => sedated = value; }
    internal Character Target { get; }
    internal Character Arrester => character;
    internal Action? OnDone { get; }
    internal bool Live => !IsCompleted && !Abandon;
    /// <summary>On the destination's sub (aboard the shuttle, inside the outpost).</summary>
    internal bool Aboard => !Target.Removed && Target.Submarine == destination.Submarine;
    private readonly Hull destination;
    private readonly bool paralyse;
    private readonly Func<bool> stillOn;
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? approach, carry;
    private Item? propofol;
    private bool sedated, warned, spawning;
    private float elapsed;

    internal AbductObjective(Character character, AIObjectiveManager manager, Character target, Hull destination, bool paralyse,
        Func<bool> stillOn, Action? onDone, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.destination = destination;
        this.paralyse = paralyse;
        this.stillOn = stillOn;
        OnDone = onDone;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 85;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsDead) Abandon = true;
        return IsCompleted;
    }

    private void GiveUp(string why)
    {
        if (character.SelectedCharacter == Target) character.DeselectCharacter();
        Abandon = true;
        log($"арест: {character.Name} оставил {Target.Name} — {why}", Color.Orange);
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 360) { GiveUp("не справился за 6 минут"); return; }
        if (!stillOn()) { GiveUp("ушёл"); return; }
        if (subObjectives.Any()) return;

        if (!Target.IsHandcuffed && !Target.IsIncapacitated)
        {
            if (!warned)
            {
                warned = true;
                character.Speak($"{Target.Name}! Вы арестованы. Не сопротивляться!", identifier: $"ntcslogistics.raid.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
            if (!objectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Enemy == Target && !c.Abandon && !c.IsCompleted))
                objectiveManager.AddObjective(new AIObjectiveCombat(character, Target, AIObjectiveCombat.CombatMode.Arrest, objectiveManager));
            return;
        }
        if (!sedated && !paralyse && (propofol is null || propofol.Removed))
        {
            if (spawning) return;
            if (!ItemPrefab.Prefabs.TryGet("propofol".ToIdentifier(), out var prefab)) { sedated = true; return; }
            spawning = true;
            Entity.Spawner?.AddItemToSpawnQueue(prefab, character.Inventory, onSpawned: i => { propofol = i; spawning = false; });
            return;
        }
        if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 120 || !character.CanInteractWith(Target))
        {
            if (character.SelectedCharacter == Target) character.DeselectCharacter();
            TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => RemoveSubObjective(ref approach));
            return;
        }
        if (!sedated)
        {
            sedated = true;
            if (paralyse || propofol is null) Blood.AddAffliction(Target, "paralysis", 100, character);
            else
            {
                character.SelectCharacter(Target);
                propofol.ApplyTreatment(character, Target, Target.AnimController.GetLimb(LimbType.Torso));
            }
            character.Speak(paralyse ? $"Парализатор введён. {Target.Name} — на челнок." : $"{Target.Name} усыплён. Уводим.",
                identifier: $"ntcslogistics.raidpara.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"арест: {character.Name} {(paralyse ? "парализовал" : "усыпил")} {Target.Name}, несёт — {destination.DisplayName.Value}", Color.Orange);
        }
        if (Target.CurrentHull == destination)
        {
            if (character.SelectedCharacter == Target) character.DeselectCharacter();
            IsCompleted = true;
            return;
        }
        if (character.SelectedCharacter != Target) { character.SelectCharacter(Target); return; }
        TryAddSubObjective(ref carry, constructor: () => new AIObjectiveGoTo(destination, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref carry), onAbandon: () => { RemoveSubObjective(ref carry); GiveUp("не пройти до места"); });
    }

    public override void Reset()
    {
        base.Reset();
        approach = null;
        carry = null;
    }
}
