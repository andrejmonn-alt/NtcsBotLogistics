using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// The RKKF faction's submarines. Every route level carries one of them, picked at random, hidden above the level (missions
/// tagged "rkkfsub", see content/Rkkf) — the way the game keeps the multiplayer respawn shuttle. Every 10 minutes spent away
/// from an outpost it is brought into the level and run by its behaviour — once per level: after the visit it stays hidden. Relations decide what they do: from the reputation with
/// the separatists (their allies) against the Coalition (their enemy), worsened one step by every attack on them; once at war,
/// they stay at war. A step of grudge is forgiven after each round without attacks.
/// </summary>
internal static class Rkkf
{
    internal enum Stance { Excellent, Normal, Bad, War }
    internal static readonly string[] StanceNames = ["отличные", "нормальные", "плохие", "война"];

    internal static readonly Identifier Tag = "rkkfsub".ToIdentifier();
    /// <summary>The Coalition's patrol shuttle: on a route level instead of the RKKF sub, never together with it.</summary>
    internal static readonly Identifier PatrolTag = "ntcspatrol".ToIdentifier();
    /// <summary>Chance that a crossing gets the Coalition patrol instead of an RKKF sub.</summary>
    internal const double PatrolChance = 0.5;
    /// <summary>Chance that a crossing gets the lone U-Boat Shuttle instead of any other sub (only with its Workshop package enabled).</summary>
    internal const double UBoatChance = 0.5;
    private const string UBoatPackage = "3465125744";

    /// <summary>
    /// The U-Boat Shuttle's visit — only when its Workshop package (another author's sub, not copied into this mod) is enabled: in
    /// multiplayer the server's enabled packages are the ones every player downloads, so nobody joins without the sub file.
    /// </summary>
    internal static MissionPrefab? UBoat() =>
        ContentPackageManager.EnabledPackages.All.Any(p => p.UgcId.TryUnwrap(out var id) && id.StringRepresentation == UBoatPackage)
            ? MissionPrefab.Prefabs.FirstOrDefault(m => m.Identifier == "rkkfuboat") : null;
    /// <summary>Has the patrol ever come out in this campaign (kept with the campaign)?</summary>
    internal static bool PatrolSeen;
    /// <summary>When the patrol comes out on this level (2–6 minutes in).</summary>
    private static float patrolDue = 240;

    private static bool IsVisit(MissionPrefab m) => m.Tags.Contains(Tag) || m.Tags.Contains(PatrolTag) || m.Tags.Contains(CultVisit.Tag) || m.Tags.Contains(ArrestTag) || m.Tags.Contains(PasserVisit.Tag);

    /// <summary>Chance that a crossing gets the Church of Husk's sub instead of any other; more often to or from its own outposts.</summary>
    private const double CultChance = 0.15, CultChanceAtHome = 0.4;
    /// <summary>Asked for from the console («ntcslog rkkf cult»): the next crossing gets it for sure.</summary>
    internal static bool CultCalled;

    private static MissionPrefab? Cult() => MissionPrefab.Prefabs.FirstOrDefault(m => m.Tags.Contains(CultVisit.Tag));

    private static MissionPrefab? DrawCult(bool home)
    {
        if (Cult() is not { } cult) return null;
        if (!CultCalled && random.NextDouble() >= (home ? CultChanceAtHome : CultChance)) return null;
        CultCalled = false;
        return cult;
    }

    /// <summary>A line about a visitor nobody is to know of goes to the log file, any other to the console.</summary>
    private static void LogVisit(MissionPrefab m, string text)
    {
        if (m.Tags.Contains(CultVisit.Tag) || m.Tags.Contains(PasserVisit.Tag)) NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, text);
        else Log(text, Color.LightBlue);
    }

    private static float clock;
    private static RkkfVisit? active;
    /// <summary>One visit per route level: after it, the sub stays hidden until the level ends.</summary>
    private static bool visitedThisRound;
    private static readonly Random random = new();

    /// <summary>The RKKF sub drawn for the crossing chosen at this stop (drawn again at the next stop).</summary>
    private static MissionPrefab? drawn;
    private static (Location?, Location?) drawnFor;
    /// <summary>The draw for this crossing is made (it may be: nobody).</summary>
    private static bool drawnMade;

    /// <summary>Steps the relations dropped through attacks (kept with the campaign).</summary>
    internal static int Grudge;
    /// <summary>Once at war, the RKKF stays at war (kept with the campaign).</summary>
    internal static bool AtWar;
    private static bool offendedThisRound;
    private static double lastOffence;

    /// <summary>While a visit needs our sub to stand still (talks, docking, docked), the navigator holds position.</summary>
    internal static bool HoldUs => active?.HoldsUs == true || hunter?.HoldsUs == true;

    /// <summary>The visit in play now, if any.</summary>
    internal static RkkfVisit? Active => active ?? hunter;

    internal static void OnRoundStarted()
    {
        RkkfLang.Reset();
        SunkenRescue.Reset();
        drawn = null;
        drawnFor = default;
        drawnMade = false;
        Practice.Reset();
        diagnosed = false;
        roundTime = 0;
        clock = 0;
        active = null;
        hunter = null;
        hunted = false;
        Hideout.Clear();
        visitedThisRound = false;
        patrolDue = 120 + (float)random.NextDouble() * 240;
        missionDue = 45 + (float)random.NextDouble() * 75;
    }

    /// <summary>In the mission mode rounds are short: the visitor comes out 45–120 s in.</summary>
    private static float missionDue = 60;

    internal static void OnRoundEnded()
    {
        if (!AtWar && !offendedThisRound && Grudge > 0) Grudge--;
        offendedThisRound = false;
        SunkenRescue.OnRoundEnded();
        active = null;
        hunter = null;
        Hideout.Clear();
        RkkfVisit.Shutdown();
    }

    internal static Stance Current
    {
        get
        {
            if (AtWar) return Stance.War;
            var campaign = GameMain.GameSession?.Campaign;
            var separatists = campaign?.GetFaction("separatists".ToIdentifier())?.Reputation.Value ?? 0;
            var coalition = campaign?.GetFaction("coalition".ToIdentifier())?.Reputation.Value ?? 0;
            var score = separatists - coalition;
            var start = score >= 40 ? Stance.Excellent : score >= -20 ? Stance.Normal : Stance.Bad;
            return (Stance)Math.Min((int)Stance.War, (int)start + Grudge);
        }
    }

    /// <summary>One of our crew hurt one of theirs: relations drop a step (at most once a minute — a fight is one offence).</summary>
    internal static void Offend(Character attacker, Character victim, Action<string, Color?> print)
    {
        // A blow to a body is not an attack on a man.
        if (victim.IsDead) return;
        var now = Timing.TotalTime;
        if (now - lastOffence < 60) return;
        lastOffence = now;
        Grudge++;
        offendedThisRound = true;
        if (Current == Stance.War) AtWar = true;
        print($"РККФ: {attacker.Name} напал на {victim.Name} — отношения: {StanceNames[(int)Current]}", Color.Orange);
        active?.OnOffended();
    }

    /// <summary>Our sub fired on an RKKF sub: the same as an attack on its people.</summary>
    internal static void OffendSub(Character attacker, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (now - lastOffence < 60) return;
        lastOffence = now;
        Grudge++;
        offendedThisRound = true;
        if (Current == Stance.War) AtWar = true;
        print($"РККФ: {attacker.Name} обстрелял подлодку РККФ — отношения: {StanceNames[(int)Current]}", Color.Orange);
        active?.OnOffended();
    }

    private static float tick;
    private static float roundTime;
    private static bool diagnosed;

    /// <summary>
    /// Why there is no RKKF sub on this level, if there is none: said on the radio once per level (in multiplayer the console is
    /// the server's), 20 s into a route level.
    /// </summary>
    internal static string? Diagnose()
    {
        var campaign = GameMain.GameSession?.Campaign;
        if (campaign is null && !CoOp(GameMain.GameSession?.GameMode)) return "не кампания и не режим миссий";
        if (campaign is not null && campaign.GetFaction("rkkf".ToIdentifier()) is null)
            return "фракция РККФ не загружена — файл Rkkf/factions.xml не прочитан (мод не переустановлен или пакет выключен)";
        if (!MissionPrefab.Prefabs.Any(m => m.Tags.Contains("rkkfencounter".ToIdentifier())))
            return "задания РККФ не загружены — файл Rkkf/missions.xml не прочитан";
        var missions = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>()).OfType<SubmarineEncounterMission>()
            .Where(m => IsVisit(m.Prefab)).ToList();
        if (missions.Count == 0)
            return "подлодки РККФ на этом уровне нет: она назначается на маршрут, когда на аванпосте выбран следующий пункт (с версии 0.31 — на следующем же переходе)";
        if (missions.All(m => m.MissionSub is null))
            return $"подлодка РККФ ({missions[0].Prefab.Identifier}) не загрузилась — нет файла подлодки в моде (переустанови мод через deploy.ps1)";
        return null;
    }

    private static float routeTimer;

    /// <summary>
    /// The RKKF sub of the next route level. The game's automatic missions never give one to RKKF: it only places a faction's mission
    /// on a route that starts or ends at that faction's outpost, and RKKF has no outposts. So, at an outpost, once the next destination
    /// is chosen, one RKKF encounter (a random one of the three) is put on that route by hand, as a hidden mission (ShowInMenus=false)
    /// of the current location and selected: the game then loads its sub (hidden above the level) with the next level, on the server
    /// and on every client (the current location's missions and the selection are sent to the clients).
    /// </summary>
    private static void PrepareRoute(float deltaTime)
    {
        routeTimer -= deltaTime;
        if (routeTimer > 0) return;
        routeTimer = 2;
        if (GameMain.GameSession?.Campaign is not { Map: { } map } campaign || Level.Loaded is not { Type: LevelData.LevelType.Outpost }) return;
        if (map.CurrentLocation is not { } here || map.SelectedLocation is not { } next || next == here) return;
        if (here.Connections.Find(c => c.OtherLocation(here) == next) is not { } route) return;
        var changed = false;
        _ = changed;   // read only by the server build below (the client build warned CS0219)
        // Which sub sails this crossing: drawn anew for every stop (and for every change of destination). An unlocked encounter stays
        // in the location's list, so taking "the one already there" kept sending the same sub down the same route every time.
        var prefabs = MissionPrefab.Prefabs.Where(m => m.Tags.Contains("rkkfencounter".ToIdentifier())).OrderBy(m => m.UintIdentifier).ToList();
        var patrols = MissionPrefab.Prefabs.Where(m => m.Tags.Contains(PatrolTag)).ToList();
        var holder = new[] { here, next }.Any(l => l.Faction?.Prefab.Identifier == "separatists") ? "separatists" : "coalition";
        var biome = BiomeIndex(route.Biome?.Identifier, route.Difficulty);
        var uboat = UBoat();
        var cult = Cult();
        // The arrest shuttle comes on top of the draw.
        var arrest = ArrestShuttle(holder);
        var hunting = arrest is null ? null : FactionOf(arrest);
        if (drawnFor != (here, next) || !drawnMade || CultCalled && cult is not null || drawn is not null && patrols.Contains(drawn) && FactionOf(drawn) == hunting)
        {
            drawnFor = (here, next);
            drawnMade = true;
            var home = new[] { here, next }.Any(l => l.Faction?.Prefab.Identifier == CultVisit.Church || l.SecondaryFaction?.Prefab.Identifier == CultVisit.Church);
            drawn = Draw(prefabs, patrols, holder, biome, uboat, home, hunting);
            NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, $"переход {here.DisplayName.Value} → {next.DisplayName.Value}: {drawn?.Identifier.Value ?? "никого"}");
        }
        foreach (var other in here.SelectedMissions.Where(m => IsVisit(m.Prefab) && m.Prefab != drawn && m.Prefab != arrest).ToList())
        {
            here.DeselectMission(other);
            changed = true;
        }
        void Send(MissionPrefab prefab)
        {
            var mission = here.AvailableMissions.FirstOrDefault(m => m.Prefab == prefab && m.Locations.Contains(next));
            if (mission is null)
            {
                mission = here.ForceUnlockMission(prefab, route);
                if (mission is null) return;
                changed = true;
            }
            // Also after a player's own choice of missions: the clients send the whole selection, which drops this hidden one.
            if (here.SelectedMissions.Contains(mission)) return;
            here.SelectMission(mission);
            changed = true;
        }
        if (drawn is not null) Send(drawn);
        if (arrest is not null) Send(arrest);
#if SERVER
        if (changed && campaign is MultiPlayerCampaign mp) mp.IncrementLastUpdateIdForFlag(MultiPlayerCampaign.NetFlags.MapAndMissions);
#endif
    }

    /// <summary>Who will be met on the crossing chosen, in a station man's words; null while no course is laid.</summary>
    internal static string? Forecast()
    {
        if (!drawnMade || GameMain.GameSession?.Campaign?.Map is not { SelectedLocation: { } next } map || drawnFor != (map.CurrentLocation, next)) return null;
        if (drawn is null) return "Пусто на вашем пути. Кроме тварей, никого.";
        if (drawn.Tags.Contains(PasserVisit.Tag)) return "Пойдёт обычная гражданская лодка. Не трогайте её, и она вас не тронет.";
        if (drawn.Tags.Contains(CultVisit.Tag)) return "Видел там лодку без огней. Молчат на всех частотах. Нехорошая лодка.";
        if (drawn.Tags.Contains(PatrolTag)) return FactionOf(drawn) == "separatists" ? "Патруль сепаратистов там. Готовьтесь к досмотру." : "Патруль Коалиции выйдет. Уберите с глаз всё лишнее.";
        return drawn.Identifier == "rkkfkomarik" ? "Челнок РККФ «Комарик» идёт, снабженцы." : "Лодка РККФ пойдёт тем же маршрутом.";
    }

    /// <summary>The Profsoyuz announced it: on the next crossing the Komarik comes with union people.</summary>
    internal static bool UnionCalled;

    // ---------------------------------------------------------------- who sails where

    private static string FactionOf(MissionPrefab m) => m.ConfigElement.GetAttributeIdentifier("faction", "coalition".ToIdentifier()).Value.ToLowerInvariant();

    /// <summary>Biomes in their order down the map: 0 Cold Caverns … 5 the end zone.</summary>
    private static readonly string[] BiomeOrder = ["coldcaverns", "europanridge", "theaphoticplateau", "thegreatsea", "hydrothermalwastes", "endzone"];

    /// <summary>The biome's place in the order (by its identifier; else by the difficulty, about 17 points a biome).</summary>
    internal static int BiomeIndex(Identifier? biome, float difficulty)
    {
        var i = biome is { } b ? Array.IndexOf(BiomeOrder, b.Value.ToLowerInvariant()) : -1;
        return i >= 0 ? i : Math.Clamp((int)(difficulty / 17), 0, 5);
    }

    /// <summary>
    /// The weight of each RKKF sub in each biome (Cold Caverns, Europan Ridge, Aphotic Plateau, Great Sea, Hydrothermal Wastes, end):
    /// the Seimanus and the Komarik everywhere (most in the first biomes); the Profsoyuz from the second, most in the second and third;
    /// the Zhuchara where Thalamus wrecks appear (from the Europan Ridge on); the Legat only in the last biomes.
    /// </summary>
    private static readonly Dictionary<string, int[]> Weights = new()
    {
        ["rkkfseimanus"] = [50, 40, 30, 25, 20, 15],
        ["rkkfkomarik"] = [40, 30, 25, 20, 20, 15],
        ["rkkfprofsoyuz"] = [0, 15, 15, 8, 6, 5],
        ["rkkfzhuchara"] = [0, 8, 15, 15, 15, 10],
        ["rkkflegat"] = [0, 0, 0, 5, 10, 15],
    };

    private static MissionPrefab PickRkkf(List<MissionPrefab> prefabs, int biome)
    {
        int W(MissionPrefab p) => Weights.TryGetValue(p.Identifier.Value, out var w) ? w[Math.Clamp(biome, 0, 5)] : 10;
        var total = prefabs.Sum(W);
        if (total <= 0) return prefabs[random.Next(prefabs.Count)];
        var roll = random.Next(total);
        foreach (var p in prefabs) { roll -= W(p); if (roll < 0) return p; }
        return prefabs[^1];
    }

    /// <summary>The chance (%) that the separatists' patrol is the Nikitandr rather than the Kapsul-56B, by biome: more often further down.</summary>
    private static readonly int[] NikitandrChance = [10, 20, 35, 45, 50, 50];

    /// <summary>The patrol of the route's holder: the Coalition's, or the separatists' (Kapsul, or the bigger Nikitandr).</summary>
    private static MissionPrefab? PatrolOf(List<MissionPrefab> patrols, string holder, int biome)
    {
        var theirs = patrols.Where(m => FactionOf(m) == holder).ToList();
        if (theirs.Count == 0) theirs = patrols.Where(m => FactionOf(m) == "coalition").ToList();
        if (theirs.Count == 0) return null;
        var big = theirs.FirstOrDefault(m => m.Identifier == "ntcsseparatistnikitandr");
        var small = theirs.Where(m => m != big).ToList();
        if (big is not null && (small.Count == 0 || random.Next(100) < NikitandrChance[Math.Clamp(biome, 0, 5)])) return big;
        return small.Count > 0 ? small[random.Next(small.Count)] : theirs[0];
    }

    /// <summary>The share of the small shuttles (the Komarik, the two patrols) in what the factions send.</summary>
    private const double ShuttleShare = 0.6;

    /// <summary>
    /// What sails this crossing, or null: nobody. The Profsoyuz's call brings the Komarik for sure. Else one roll for the three shares that
    /// make up the whole: nobody at all on <see cref="ModSettings.EmptyChance"/> of the crossings (15%), an ordinary vanilla sub of no faction
    /// on <see cref="ModSettings.PasserChance"/> (20%), a faction's on what is left (65%). Of these last: 60% a small shuttle — the separatists'
    /// Kapsul-56B, the Coalition's patrol boat or the RKKF's Komarik; else one of the others: the Church of Husk, the lone
    /// U-Boat (with its package), the Nikitandr on the separatists' waters, else an RKKF sub by the biome's weights.
    /// A faction whose arrest shuttle comes on this crossing sends no patrol besides it.
    /// </summary>
    private static MissionPrefab? Draw(List<MissionPrefab> prefabs, List<MissionPrefab> patrols, string holder, int biome, MissionPrefab? uboat, bool cultHome, string? hunting)
    {
        var komarik = prefabs.FirstOrDefault(p => p.Identifier == "rkkfkomarik");
        if (CultCalled && DrawCult(cultHome) is { } asked) return asked;
        if (UnionCalled && komarik is not null) return komarik;
        var roll = random.NextDouble();
        if (roll < ModSettings.EmptyChance) return null;
        // Where it has no sub for the biome (the end of the map) its share goes to the factions' subs.
        if (roll < ModSettings.EmptyChance + ModSettings.PasserChance && PasserVisit.Draw(biome) is { } passer) return passer;
        var free = patrols.Where(p => FactionOf(p) != hunting).ToList();
        var shuttles = new[]
        {
            free.FirstOrDefault(m => m.Identifier == "ntcscoalitionpatrol"),
            free.FirstOrDefault(m => m.Identifier == "ntcsseparatistpatrol"),
            komarik,
        }.OfType<MissionPrefab>().ToList();
        // The shuttles are the commonest sight: 60% of the factions' share, the Komarik as often as the two patrols are to each other 4 : 3 : 3.
        if (shuttles.Count > 0 && random.NextDouble() < ShuttleShare)
        {
            var roll2 = random.Next(shuttles.Sum(m => m == komarik ? 4 : 3));
            foreach (var m in shuttles) { roll2 -= m == komarik ? 4 : 3; if (roll2 < 0) return m; }
        }
        if (DrawCult(cultHome) is { } cult) return cult;
        if (uboat is not null && random.NextDouble() < UBoatChance) return uboat;
        if (holder == "separatists" && free.FirstOrDefault(m => m.Identifier == "ntcsseparatistnikitandr") is { } big
            && random.Next(100) < NikitandrChance[Math.Clamp(biome, 0, 5)]) return big;
        var rest = prefabs.Where(p => p != komarik).ToList();
        return rest.Count > 0 ? PickRkkf(rest, biome) : komarik;
    }

    // ---------------------------------------------------------------- the arrest shuttle

    /// <summary>The shuttle that comes for a player wanted at −50 or worse: besides whatever else sails the crossing, once a round.</summary>
    internal static readonly Identifier ArrestTag = "ntcsarrest".ToIdentifier();
    private const float ArrestDue = 900;
    private static PatrolVisit? hunter;
    private static bool hunted;

    private static bool IsArrest(MissionPrefab m) => m.Tags.Contains(ArrestTag);

    /// <summary>The visit a person belongs to, if any.</summary>
    internal static RkkfVisit? VisitOf(Character c) =>
        hunter is not null && hunter.Crew.Contains(c) ? hunter : active is not null && active.Crew.Contains(c) ? active : null;

    /// <summary>The visit now in play besides <paramref name="me"/> (the arrest shuttle for the others, the others for it).</summary>
    internal static RkkfVisit? Other(RkkfVisit me) => me == hunter ? active : hunter;

    /// <summary>The arrest shuttle for the next crossing: of the route's holder first, if he hunts one of us, else of the other power.</summary>
    private static MissionPrefab? ArrestShuttle(string holder) => MissionPrefab.Prefabs.Where(IsArrest)
        .Where(m => Wanted.AnyWanted(FactionOf(m), Wanted.Hunted)).OrderBy(m => FactionOf(m) == holder ? 0 : 1).ThenBy(m => m.UintIdentifier).FirstOrDefault();

    /// <summary>15 minutes into the level it comes out — if the man is still aboard and still wanted.</summary>
    private static void RunHunter(float deltaTime, Action<string, Color?> print)
    {
        if (hunter is not null)
        {
            hunter.WatchDeaths();
            hunter.Update(deltaTime);
            hunter.Doorman();
            ShipCare.Update(hunter);
            if (!hunter.Done) return;
            Hideout.Release(print);
            hunter = null;
            return;
        }
        if (hunted || roundTime < ArrestDue || Outpost.Docked() || GameMain.GameSession?.Campaign is null) return;
        hunted = true;
        var mission = AllWaiting().FirstOrDefault(m => IsArrest(m.Prefab));
        if (mission is null || !Wanted.AnyWanted(FactionOf(mission.Prefab), Wanted.Hunted)) return;
        // The last player alive is never taken away: nobody to come for.
        if (Character.CharacterList.Count(c => !c.IsBot && !c.IsDead && c.IsHuman && c.IsOurCrew()) < 2) return;
        var visit = new PatrolVisit(mission, print);
        if (!visit.Start())
        {
            NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, $"арестный челнок не вышел: {visit.Failure}");
            return;
        }
        visit.Revive();
        hunter = visit;
        Wanted.WatchHull(visit.Sub, visit.Faction);
    }

    // ---------------------------------------------------------------- mission mode (not a campaign)

    /// <summary>
    /// The mission game mode has no route to put a sub on: on the server, as the mode is created, one visit is added to its missions,
    /// drawn the same way (biome by the level difficulty chosen in the lobby; the holder of the waters by coin). The server then sends
    /// the clients the mission list with it; the game's own check skips campaign-only missions there, so the client side adds it back
    /// from that list (both sides must have the same missions, or the client is refused).
    /// </summary>
    private static HarmonyLib.Harmony? missionHarmony;

    internal static void UnpatchMissionMode() => missionHarmony?.UnpatchSelf();

    /// <summary>The co-op mission mode (the game's class is internal: known by its name).</summary>
    internal static bool CoOp(object? mode) => mode?.GetType().Name == "CoOpMode";

    internal static void PatchMissionMode()
    {
        try
        {
            var harmony = missionHarmony ??= new HarmonyLib.Harmony("ntcs.logistics.missionmode");
            // MissionMode is internal to the game: reached by name.
            var modeType = HarmonyLib.AccessTools.TypeByName("Barotrauma.MissionMode");
            if (modeType is null) return;
            var byTypes = HarmonyLib.AccessTools.Constructor(modeType, new[] { typeof(GameModePreset), typeof(IEnumerable<Identifier>), typeof(string) });
            var byPrefabs = HarmonyLib.AccessTools.Constructor(modeType, new[] { typeof(GameModePreset), typeof(IEnumerable<MissionPrefab>) });
            // An encounter without its sub (the game refused to spawn it: another mission of the same type) crashes server and clients at the
            // start of the round when it is to start hidden: it moves a sub that is not there (26 Dec, 17:00:25, «Квизах»).
            var encounterStart = HarmonyLib.AccessTools.Method(typeof(SubmarineEncounterMission), "StartMissionSpecific");
            if (encounterStart is not null) harmony.Patch(encounterStart, finalizer: new HarmonyLib.HarmonyMethod(typeof(Rkkf), nameof(NoSubNoCrash)));
#if SERVER
            // A visit (an RKKF sub, the Coalition patrol) is a side event of the round, never its end. The game ends a mission-mode round
            // two seconds after an encounter mission is «completed» (its crew dead) — and does it from inside the loop over the missions,
            // so the list empties under it and the server crashes (16:59: the visiting crew drowned, «Index was out of range»).
            var encounterUpdate = HarmonyLib.AccessTools.Method(typeof(SubmarineEncounterMission), "UpdateMissionSpecific");
            if (encounterUpdate is not null) harmony.Patch(encounterUpdate, prefix: new HarmonyLib.HarmonyMethod(typeof(Rkkf), nameof(VisitDoesNotEndRound)));
            if (byTypes is not null) harmony.Patch(byTypes, postfix: new HarmonyLib.HarmonyMethod(typeof(Rkkf), nameof(ServerMissionMode)));
            if (byPrefabs is not null) harmony.Patch(byPrefabs, postfix: new HarmonyLib.HarmonyMethod(typeof(Rkkf), nameof(ServerMissionModePrefabs)));
#else
            if (byPrefabs is not null) harmony.Patch(byPrefabs, postfix: new HarmonyLib.HarmonyMethod(typeof(Rkkf), nameof(ClientMissionMode)));
#endif
        }
        catch (Exception ex) { Log($"РККФ: режим миссий не подключён — {ex.GetType().Name}: {ex.Message}", Color.Red); }
    }

    private static Exception? NoSubNoCrash(SubmarineEncounterMission __instance, Exception? __exception)
    {
        if (__exception is not NullReferenceException || __instance.MissionSub is not null) return __exception;
        Log($"РККФ: задание «{__instance.Prefab.Identifier}» началось без подлодки (игра не дала её поставить) — раунд идёт без неё", Color.Orange);
        return null;
    }

    /// <summary>Our visit, finished (state 2 = completed), outside the campaign: its update is skipped — the part that would end the round.</summary>
    private static bool VisitDoesNotEndRound(SubmarineEncounterMission __instance) =>
        !(IsVisit(__instance.Prefab) && __instance.State >= 2 && GameMain.GameSession?.GameMode is not CampaignMode);

    private static List<Mission>? MissionsOf(object mode) =>
        HarmonyLib.AccessTools.Field(HarmonyLib.AccessTools.TypeByName("Barotrauma.MissionMode"), "missions")?.GetValue(mode) as List<Mission>;

    private static void Add(object mode, MissionPrefab prefab)
    {
        if (MissionsOf(mode) is not { } list || list.Any(m => m.Prefab == prefab)) return;
        var session = GameMain.GameSession;
        Location[] locations = { session?.StartLocation!, session?.EndLocation! };
        list.Add(prefab.Instantiate(locations, Submarine.MainSub));
    }

    private static void ServerMissionMode(object __instance) => AddVisit(__instance);
    private static void ServerMissionModePrefabs(object __instance, IEnumerable<MissionPrefab> missionPrefabs)
    {
        if (missionPrefabs.Any(IsVisit)) { foreach (var p in missionPrefabs.Where(IsVisit)) Guard(() => Add(__instance, p)); }
        else AddVisit(__instance);
    }
    private static void ClientMissionMode(object __instance, IEnumerable<MissionPrefab> missionPrefabs)
    {
        foreach (var p in missionPrefabs.Where(IsVisit).ToList()) Guard(() => Add(__instance, p));
    }

    private static void AddVisit(object mode)
    {
        Guard(() =>
        {
            if (!CoOp(mode)) return;   // PvP: two crews, no third party
            // The menu's «шанс корабля на миссию» (10% by default): most levels have nobody else at all.
            var chance = CultCalled ? 1 : ModSettings.VisitChance;
            if (random.NextDouble() >= chance)
            {
                Log($"режим миссий: в этот раз чужих подлодок нет (шанс {chance:P0})", Color.LightBlue);
                return;
            }
            var prefabs = MissionPrefab.Prefabs.Where(m => m.Tags.Contains("rkkfencounter".ToIdentifier())).OrderBy(m => m.UintIdentifier).ToList();
            // The patrol of whoever holds the waters: the separatists' Kapsul or the Coalition's boat.
            var patrols = MissionPrefab.Prefabs.Where(m => m.Tags.Contains(PatrolTag)).ToList();
            var difficulty = GameMain.NetworkMember?.ServerSettings?.SelectedLevelDifficulty ?? 30;
            var biome = BiomeIndex(null, difficulty);
            var holder = random.Next(2) == 0 ? "separatists" : "coalition";
            var patrol = PatrolOf(patrols, holder, biome);
            var uboat = UBoat();
            var pick = !CultCalled && random.NextDouble() < ModSettings.PasserChance && PasserVisit.Draw(biome) is { } passer ? passer
                : DrawCult(false) is { } cult ? cult : uboat is not null && random.NextDouble() < UBoatChance ? uboat
                : patrol is not null && random.NextDouble() < PatrolChance ? patrol : prefabs.Count > 0 ? PickRkkf(prefabs, biome) : patrol;
            if (pick is null) return;
            Add(mode, pick);
            LogVisit(pick, $"режим миссий: на уровень добавлена подлодка ({pick.Identifier}), биом {biome + 1}");
        });
    }

    private static void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex) { Log($"РККФ: режим миссий — ошибка {ex.GetType().Name}: {ex.Message}", Color.Red); }
    }

    /// <summary>The console output (set on every update), for messages from event handlers.</summary>
    internal static Action<string, Color?> Log { get; private set; } = (_, _) => { };

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        Log = print;
        // Twice a second is enough for steering by hold-position points (tester's fix; was four times).
        tick += deltaTime;
        if (tick < 0.5f) return;
        deltaTime = tick;
        tick = 0;
        PrepareRoute(deltaTime);
        Practice.Update(deltaTime);
        SunkenRescue.Update(deltaTime, print);
        if (Level.Loaded is { Type: LevelData.LevelType.LocationConnection }) KeepWaitingAlive(deltaTime);
        // A campaign, or the co-op mission mode (it gets its visit added when the mode is created).
        if (GameMain.GameSession is not { } gs || (gs.Campaign is null && !CoOp(gs.GameMode)) || Submarine.MainSub is null
            || Level.Loaded is not { Type: LevelData.LevelType.LocationConnection })
            return;
        roundTime += deltaTime;
        if (!diagnosed && roundTime > 20)
        {
            diagnosed = true;
            if (Diagnose() is { } problem)
            {
                // For the developer, not the crew: the log file only (a bot used to read it out in the chat at every crossing).
                NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, $"визиты, диагностика: {problem}");
            }
            else if (Waiting().FirstOrDefault()?.Prefab is { } p) LogVisit(p, $"{(p.Tags.Contains(CultVisit.Tag) ? "Церковь Хаска: на уровне есть подлодка" : p.Tags.Contains(PasserVisit.Tag) ? "на уровне есть обычная подлодка" : PatrolWaiting ? "Коалиция: на уровне патруль" : "РККФ: на уровне есть подлодка")}, выйдет через {(int)Math.Max(0, Due - clock)} с вне аванпоста");
        }
        RunHunter(deltaTime, print);
        if (active is not null)
        {
            active.WatchDeaths();
            active.Update(deltaTime);
            active.Doorman();
            ShipCare.Update(active);
            Executions.Update(deltaTime, active, active.Faction, print);
            ReportStatus(deltaTime);
            if (active.Done)
            {
                if (!active.Silent && !active.Left) (Navigator.Bot() ?? Captain.Bot())?.Report($"Сонар: {active.Who} — уход с уровня.", channel: Channel.Command,
                    identifier: "ntcslogistics.rkkfgone".ToIdentifier(), minDurationBetweenSimilar: 30);
                active = null;
            }
            return;
        }
        if (visitedThisRound || Outpost.Docked()) return;
        clock += deltaTime;
        if (clock < Due) return;
        clock = 0;
        var result = Spawn(null, print);
        if (active is not null) return;
        // No RKKF task on this level at all: nothing to retry — said once, then quiet for the round (it was said every minute).
        if (!(GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>()).Any(m => IsVisit(m.Prefab) && !IsArrest(m.Prefab)))
        {
            NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, "на этом уровне чужих подлодок нет");
            visitedThisRound = true;
            return;
        }
        // It did not come out: why goes to the log file, and another try in a minute.
        NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, $"визиты, диагностика: {result}");
        clock = Due - 60;
    }

    private static bool PatrolWaiting => Waiting().Any(m => m.Prefab.Tags.Contains(PatrolTag));

    /// <summary>Every visitor comes out 2–6 minutes into the level. The RKKF's used to wait for ten: a crossing takes thirteen to seventeen, and she was met at the very end.</summary>
    private static float Due => GameMain.GameSession?.Campaign is null ? missionDue : patrolDue;

    private static readonly Identifier IdCardTag = "identitycard".ToIdentifier();

    /// <summary>
    /// The RKKF may always open our doors and hatches: every access tag our sub's doors ask of an ID card is added to their cards
    /// (a card is given to whoever has none). The game's own pathing then takes them through our airlocks like our own crew.
    /// </summary>
    internal static void GrantAccess(IEnumerable<Character> crew, Submarine? of = null)
    {
        if ((of ?? Submarine.MainSub) is not { } us || !ItemPrefab.Prefabs.TryGet("idcard".ToIdentifier(), out var cardPrefab)) return;
        // The doors' own tags and their buttons' (a door worked by buttons is checked on the button: without its tag a guest's
        // path through it does not exist at all, and he gives each room up in seconds).
        var tags = Item.ItemList.Where(i => i.Submarine == us && (i.GetComponent<Door>() is not null || i.GetComponent<Controller>() is not null))
            .SelectMany(i => i.Components)
            .SelectMany(c => c.RequiredItems.Values.SelectMany(list => list))
            .SelectMany(r => r.Identifiers)
            .Where(t => t != IdCardTag && !t.IsEmpty)
            .Distinct().ToList();
        if (tags.Count == 0) return;
        void Grant(Item card) { foreach (var t in tags) if (!card.HasTag(t)) card.AddTag(t); }
        foreach (var c in crew.Where(c => !c.IsDead && !c.Removed && c.Inventory is not null))
        {
            if (c.Inventory.FindItem(i => i.HasTag(IdCardTag), recursive: true) is { } card) Grant(card);
            else Entity.Spawner?.AddItemToSpawnQueue(cardPrefab, c.Inventory, onSpawned: Grant);
        }
    }

    private static float statusTimer;
    private static readonly List<double> ourDeaths = new();
    private static readonly HashSet<Character> deathsSeen = new();

    /// <summary>
    /// A real disaster aboard our sub, worth the RKKF dropping everything: three of us dead within a minute, 65% of the sub
    /// under water, the hull as a whole badly torn (over 35% of all its strength gone), or fire in four places. Null when it is not.
    /// </summary>
    internal static string? Disaster(Submarine us)
    {
        var now = Timing.TotalTime;
        foreach (var c in Character.CharacterList.Where(c => c.IsDead && c.IsHuman && c.IsOurCrew() && deathsSeen.Add(c))) ourDeaths.Add(now);
        ourDeaths.RemoveAll(t => now - t > 60);
        if (ourDeaths.Count >= 3) return $"за минуту погибли {ourDeaths.Count} человека";
        var flooding = RkkfVisit.Flooding(us);
        if (flooding >= 0.65f) return $"затопление {(int)(flooding * 100)}%";
        float damage = 0, strength = 0;
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == us && w.MaxHealth > 0))
            for (var i = 0; i < wall.SectionCount; i++) { damage += wall.SectionDamage(i); strength += wall.MaxHealth; }
        if (strength > 0 && damage / strength > 0.35f) return $"корпус разрушен на {(int)(damage / strength * 100)}%";
        var fires = Hull.HullList.Where(h => h.Submarine == us).Sum(h => h.FireSources.Count);
        if (fires >= 4) return $"пожар в {fires} местах";
        return null;
    }

    /// <summary>
    /// Every 3 minutes while an RKKF sub is in the level, our navigator says on the radio what it is doing and how far it is —
    /// in multiplayer the console (ntcslog rkkf) is the server's, so this is how the players can follow it.
    /// </summary>
    private static void ReportStatus(float deltaTime)
    {
        statusTimer -= deltaTime;
        if (statusTimer > 0 || active is null || Submarine.MainSub is not { } us) return;
        statusTimer = 180;
        if (active.Silent) return;
        var dist = (int)(Mechanic.DistanceToHull(us, active.Position) / 100);
        (Navigator.Bot() ?? Captain.Bot())?.Report($"Сонар: {active.Who} — {active.State}, {dist} м от нас.", channel: Channel.Command,
            identifier: "ntcslogistics.rkkfstatus".ToIdentifier(), minDurationBetweenSimilar: 60);
    }

    private static IEnumerable<SubmarineEncounterMission> Waiting() => AllWaiting().Where(m => !IsArrest(m.Prefab));

    /// <summary>With the arrest shuttle.</summary>
    private static IEnumerable<SubmarineEncounterMission> AllWaiting() => (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>())
        .OfType<SubmarineEncounterMission>()
        .Where(m => IsVisit(m.Prefab) && m.MissionSub is not null)
        // Hidden ones first; one the game itself already put into the level (not hidden) can still be taken over.
        .OrderBy(m => Hidden(m.MissionSub!) ? 0 : 1);

    private static float airTimer;

    /// <summary>
    /// A visiting sub waits parked above the level, often with its power off (saved so in the editor): the oxygen ran out and the
    /// separatists of the Kapsul-56B suffocated there, complaining on the radio before they ever came out — dead 25 s after (01:03).
    /// Until it is brought in, its rooms are kept full of air and dry.
    /// </summary>
    private static void KeepWaitingAlive(float deltaTime)
    {
        airTimer -= deltaTime;
        if (airTimer > 0) return;
        airTimer = 3;
        foreach (var m in AllWaiting())
        {
            if (m.MissionSub is not { } s || !Hidden(s) || active?.Sub == s || hunter?.Sub == s) continue;
            ShipCare.Trim(s);
        }
    }

    /// <summary>Hidden = parked above the level, where the game keeps encounter subs that start hidden.</summary>
    internal static bool Hidden(Submarine sub) => Level.Loaded is { } level && sub.WorldPosition.Y > level.Size.Y;

    /// <summary>Brings one waiting sub into the level (the named one, or a random one — same chance each). Returns what happened.</summary>
    internal static string Spawn(string? which, Action<string, Color?> print)
    {
        if (active is not null) return $"РККФ: в игре уже есть подлодка ({active.Name})";
        var waiting = Waiting().ToList();
        if (which is not null) waiting = waiting.Where(m => m.Prefab.Identifier.Value.Contains(which, StringComparison.OrdinalIgnoreCase)
            || (m.MissionSub?.Info?.Name ?? "").Contains(which, StringComparison.OrdinalIgnoreCase)).ToList();
        if (waiting.Count == 0)
        {
            var any = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>()).Where(m => IsVisit(m.Prefab) && !IsArrest(m.Prefab)).ToList();
            return any.Count == 0
                ? "РККФ: на этом уровне нет задания РККФ (оно ставится на маршрут, когда на аванпосте выбран следующий пункт)"
                : $"РККФ: задание есть ({any[0].Prefab.Identifier}), но его подлодка не загрузилась — нет файла подлодки в моде (переустанови через deploy.ps1)";
        }
        var hidden = waiting.Where(m => Hidden(m.MissionSub!)).ToList();
        var pool = hidden.Count > 0 ? hidden : waiting;
        var mission = pool[random.Next(pool.Count)];
        // The patrol by its tag: the game may number an identifier (it named ours "coalitionpatrol1").
        RkkfVisit? visit = mission.Prefab.Tags.Contains(PasserVisit.Tag) ? new PasserVisit(mission, print)
            : mission.Prefab.Tags.Contains(CultVisit.Tag) ? new CultVisit(mission, print)
            : mission.Prefab.Tags.Contains(PatrolTag) ? new PatrolVisit(mission, print) : mission.Prefab.Identifier.Value switch
        {
            "rkkfkomarik" => new KomarikVisit(mission, print),
            "rkkfzhuchara" => new ZhucharaVisit(mission, print),
            "rkkfseimanus" => new SeimanusVisit(mission, print),
            "rkkflegat" => new LegatVisit(mission, print),
            "rkkfprofsoyuz" => new ProfsoyuzVisit(mission, print),
            "rkkfuboat" => new UBoatVisit(mission, print),
            _ => null,
        };
        if (visit is null) return $"РККФ: поведение для «{mission.Prefab.Identifier}» ещё не написано";
        if (!visit.Start()) return $"РККФ: «{visit.Name}» не удалось вывести на уровень — {visit.Failure}";
        visit.Revive();
        active = visit;
        visitedThisRound = true;
        // Firing on it from our sub costs us with its faction (as a crew, not a person).
        if (visit is not PasserVisit) Wanted.WatchHull(visit.Sub, visit.Faction);
        if (visit is PatrolVisit) PatrolSeen = true;
        var line = visit.Silent ? $"на уровне появилась {visit.Who}" : visit is PatrolVisit pp ? $"{(pp.Faction == "separatists" ? "Сепаратисты" : "Коалиция")}: на уровне появился патруль «{visit.Name}»"
            : $"РККФ: на уровне появилась подлодка «{visit.Name}», отношения — {StanceNames[(int)Current]}";
        if (visit.Silent) visit.Print(line, null);
        else print(line, Color.LightBlue);
        return line;
    }

    internal static IEnumerable<string> Describe()
    {
        if (Diagnose() is { } problem) yield return $"диагностика: {problem}";
        yield return $"РККФ: отношения — {StanceNames[(int)Current]} (обида {Grudge}{(AtWar ? ", война закреплена" : "")})";
        yield return active is not null ? $"в игре: «{active.Name}» — {active.State}"
            : visitedThisRound ? "на этом уровне РККФ уже был (один визит за уровень; ntcslog rkkf spawn — вызвать ещё раз для проверки)"
            : $"в игре никого; подлодка выйдет через {(int)Math.Max(0, Due - clock)} с вне аванпоста";
        var waiting = Waiting().Select(m => m.MissionSub?.Info?.Name ?? m.Prefab.Identifier.Value).ToList();
        yield return hunter is not null ? $"арестный челнок: {hunter.State}"
            : AllWaiting().Any(m => IsArrest(m.Prefab)) && !hunted ? $"арестный челнок выйдет через {(int)Math.Max(0, ArrestDue - roundTime)} с" : "арестного челнока на уровне нет";
        yield return waiting.Count == 0 ? "скрытых подлодок РККФ на уровне нет" : "ждут на уровне: " + string.Join(", ", waiting);
    }

    internal static void Save(XElement parent) =>
        parent.Add(new XElement("Rkkf", new XAttribute("grudge", Grudge), new XAttribute("war", AtWar), new XAttribute("patrolseen", PatrolSeen)));

    internal static void Load(XElement? parent)
    {
        Grudge = 0;
        AtWar = false;
        PatrolSeen = false;
        var e = parent?.Element("Rkkf");
        if (e is null) return;
        if (bool.TryParse(e.Attribute("patrolseen")?.Value, out var p)) PatrolSeen = p;
        if (int.TryParse(e.Attribute("grudge")?.Value, out var g)) Grudge = g;
        if (bool.TryParse(e.Attribute("war")?.Value, out var w)) AtWar = w;
    }

    // ---- shared helpers for the behaviours ----

    /// <summary>Waypoints of the level's main passage from west to east (the autopilot's own road).</summary>
    internal static List<Vector2> MainPath() => WayPoint.WayPointList
        .Where(w => w.Submarine is null && w.Tunnel is { Type: Level.TunnelType.MainPath })
        .Select(w => w.WorldPosition).OrderBy(p => p.X).ToList();

    /// <summary>The main-passage waypoint nearest to a point (the point itself if the level has none).</summary>
    internal static Vector2 OnPath(Vector2 point) => MainPath().DefaultIfEmpty(point).OrderBy(p => Vector2.DistanceSquared(p, point)).First();

    /// <summary>A wreck with a living Thalamus in this level, if any.</summary>
    internal static Submarine? Thalamus() => Submarine.Loaded.FirstOrDefault(s => s.WreckAI is { IsAlive: true });

    /// <summary>The road from one point to another along the main passage (as many waypoints as lie between them, then the target).</summary>
    /// <summary>The start outpost's position (the level's start when there is none).</summary>
    internal static Vector2 StartOfLevel() => Level.Loaded is { } l ? l.StartOutpost?.WorldPosition ?? l.StartPosition : Vector2.Zero;

    /// <summary>The end outpost's position (the level's end when there is none).</summary>
    internal static Vector2 EndOfLevel() => Level.Loaded is { } l ? l.EndOutpost?.WorldPosition ?? l.EndPosition : Vector2.Zero;

    /// <summary>
    /// Where an RKKF sub comes out: on the main passage right by the start outpost (the first passage point 50 m or more from it),
    /// not on top of our sub.
    /// </summary>
    internal static Vector2 StartPoint()
    {
        var start = StartOfLevel();
        var us = Submarine.MainSub?.WorldPosition;
        var path = MainPath();
        var pick = path.Where(p => Vector2.Distance(p, start) > 5000 && (us is null || Vector2.Distance(p, us.Value) > 4000))
            .OrderBy(p => Vector2.Distance(p, start)).Cast<Vector2?>().FirstOrDefault();
        return pick ?? (path.Count > 0 ? path.OrderBy(p => Vector2.Distance(p, start)).First() : start);
    }

    /// <summary>The way out: along the main passage to the end outpost and on past it, far beyond (150 m), where the sub disappears.</summary>
    internal static Queue<Vector2> ExitRoad(Vector2 from)
    {
        var start = StartOfLevel();
        var end = EndOfLevel();
        var road = Road(from, OnPath(end));
        var dir = end - start;
        dir = dir.LengthSquared() > 1 ? Vector2.Normalize(new Vector2(dir.X, 0)) : Vector2.UnitX;
        var beyond = OnPath(end) + dir * 15000;
        if (Level.Loaded is { } level) beyond.X = Math.Clamp(beyond.X, 0, level.Size.X);
        road.Enqueue(beyond);
        return road;
    }

    internal static Queue<Vector2> Road(Vector2 from, Vector2 to)
    {
        var path = MainPath();
        var east = to.X > from.X;
        var between = path.Where(p => east ? p.X > from.X && p.X < to.X : p.X < from.X && p.X > to.X);
        var road = new Queue<Vector2>(east ? between.OrderBy(p => p.X) : between.OrderByDescending(p => p.X));
        road.Enqueue(to);
        return road;
    }
}

/// <summary>One RKKF sub in play: brought into the level, run, and hidden again when it has left.</summary>
internal abstract class RkkfVisit
{
    private readonly HashSet<Character> deathLogged = new();

    /// <summary>
    /// Why the visitors die: each death once, with the cause and the room's water and air. The Kapsul-56B crew died 24 s after
    /// coming out (round 5, 02:09:48) with nothing in the log to say why.
    /// </summary>
    internal void WatchDeaths()
    {
        foreach (var c in Crew)
        {
            if (!c.IsDead || !deathLogged.Add(c)) continue;
            var cause = c.CauseOfDeath is { } d ? $"{d.Type}{(d.Affliction is { } a ? $": {a.Name.Value}" : "")}{(d.Killer is { } k ? $", убийца {k.Name}" : "")}" : "неизвестно";
            var h = c.CurrentHull;
            Print($"{Name}: погиб {c.Name} — {cause}; отсек {h?.DisplayName.Value ?? "за бортом"}, вода {(int)(h?.WaterPercentage ?? 100)}%, кислород {(int)(h?.OxygenPercentage ?? 0)}%, глубина {(int)(c.WorldPosition.Y < 0 ? -c.WorldPosition.Y / 100 : 0)} м", Color.Orange);
        }
    }

    /// <summary>
    /// Out of hiding: the rooms full of air and dry, and the crew rid of what the wait above the level may have left in them
    /// (lack of oxygen, its brain damage), so they do not drop dead as they arrive.
    /// </summary>
    internal void Revive()
    {
        ShipCare.Trim(Sub);
        // In working order, as out of a dock: while she waited above the level her machines wore down. On 30 Dec the Hemulen came out with two of them
        // dead, a ballast pump among them, and sailed badly to the end.
        foreach (var item in Item.RepairableItems)
            if (item.Submarine == Sub && !item.Removed && item.Condition < item.MaxCondition) item.Condition = item.MaxCondition;
        foreach (var c in Crew.Where(c => !c.IsDead && !c.Removed))
        {
            c.Oxygen = 100;
            foreach (var id in new[] { "oxygenlow", "hypoxemia", "cerebralhypoxia", "respiratoryarrest", "cardiacarrest", "barotrauma" })
                c.CharacterHealth.ReduceAfflictionOnAllLimbs(id.ToIdentifier(), 1000);
        }
    }

    protected readonly SubmarineEncounterMission Mission;
    internal readonly Submarine Sub;
    internal readonly Action<string, Color?> Print;
    internal readonly List<Character> Crew = new();
    protected internal Steering? Helm;
    private Queue<Vector2>? road;
    // Tester's leak fix: the handler is kept so it can be taken off again (Shutdown).
    private static readonly Dictionary<Character, Character.OnAttackedHandler> Watched = new();
    // Tester's fix: the visiting sub's turrets and rooms, listed once at the start instead of a scan of the world each time.
    private List<Turret> subTurrets = new();
    private List<Hull> subHulls = new();
    /// <summary>Crew already given names of their sub's language (the same sub may come back).</summary>
    private static readonly HashSet<Character> Named = new();

    /// <summary>The language spoken aboard (drawn once per sub).</summary>
    protected RkkfLanguage Lang => RkkfLang.Of(Sub);

    // deploy.ps1 adds " РККФ" (or, for a sub that is not the RKKF's, a hull number: " №7" — content/Rkkf/subs.txt) to the copy's own
    // name, so it never clashes with a player's sub of the same name; not shown on the radio.
    internal string Name => System.Text.RegularExpressions.Regex.Replace(Sub.Info?.Name ?? Mission.Prefab.Identifier.Value, " (РККФ|№\\d+)$", "");
    internal Vector2 Position => Sub.WorldPosition;
    internal abstract string State { get; }
    internal abstract bool HoldsUs { get; }
    /// <summary>How the radio names it ("подлодка РККФ «…»").</summary>
    internal virtual string Who => $"подлодка РККФ «{Name}»";
    /// <summary>An RKKF crew: their own names and languages, rifles for all, relations with the RKKF.</summary>
    protected virtual bool Rkkfish => true;
    /// <summary>Nobody is told of it: nothing on the radio, on the screens or in the console — only in the log file.</summary>
    internal virtual bool Silent => false;
    /// <summary>Whose people they are.</summary>
    internal virtual string Faction => "rkkf";
    internal bool Done { get; private protected set; }
    /// <summary>Everybody is off it: the sub is left where it lies.</summary>
    internal bool Left { get; private set; }
    internal void GiveUpShip() { Left = true; Done = true; }

    protected RkkfVisit(SubmarineEncounterMission mission, Action<string, Color?> print)
    {
        Mission = mission;
        Sub = mission.MissionSub!;
        Print = Silent ? (text, _) => NtcsLogisticsPlugin.FileLog(NtcsLogisticsPlugin.LogPath, text) : print;
    }

    internal bool Start()
    {
        Crew.Clear();
        Crew.AddRange(Character.CharacterList.Where(c => !c.IsDead && !c.Removed && c.Submarine == Sub));
        // The same sub (and crew) comes back after each visit: listen to each crew member only once.
        // Names of the sub's people (on the server; in multiplayer the radio lines carry them, the name tags may keep the old ones).
        if (Rkkfish) RkkfLang.NameCrew(Crew, Lang, Named);
        Rkkf.GrantAccess(Crew);
        if (Rkkfish) Arm();
        // The RKKF's uniform and helmet on all but their medics.
        if (Rkkfish) foreach (var c in Crew.Where(c => !c.HasJob("medicaldoctor"))) Outfit.Dress(c);
        PowerUp();
        subTurrets.Clear();
        subHulls.Clear();
        var items = Item.ItemList;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item != null && !item.Removed && item.Submarine == Sub && item.GetComponent<Turret>() is { } turret) subTurrets.Add(turret);
        }
        var hullList = Hull.HullList;
        for (int i = 0; i < hullList.Count; i++)
        {
            var hull = hullList[i];
            if (hull != null && !hull.Removed && hull.Submarine == Sub) subHulls.Add(hull);
        }
        for (int i = 0; i < Crew.Count; i++)
        {
            var c = Crew[i];
            if (c == null || Watched.ContainsKey(c)) continue;
            var captured = c;
            Character.OnAttackedHandler handler = (attacker, result) =>
            {
                if (attacker is not null && attacker.IsOurCrew() && Ustav.Hurt(attacker, result)) Rkkf.Active?.CrewHurt(attacker, captured);
            };
            Watched[c] = handler;
            c.OnAttacked += handler;
        }
        Helm = Item.ItemList.Where(i => i.Submarine == Sub).Select(i => i.GetComponent<Steering>()).Where(s => s is not null)
            // A sub with a drone has a second terminal that steers the drone (through its transducer): not that one.
            // And one that is not wired to anything steers nothing: the Quizah has three, and she stood all the way with the wrong one at the helm.
            .OrderBy(s => Wired(s!.Item) > 0 ? 0 : 1).ThenBy(s => SteersDrone(s!.Item) ? 1 : 0).FirstOrDefault();
        if (Helm is null) { Failure = "на подлодке нет штурвала (навигационного терминала), вести её нечем"; return false; }
        if (Rkkf.MainPath().Count < 2) { Failure = "на уровне нет главного прохода (точек пути), некуда ставить"; return false; }
        if (!Place()) { Failure = "не нашлось места на главном проходе (нужно 150+ м от нас)"; return false; }
        return true;
    }

    /// <summary>The terminal's sonar looks through transducers — those of a docked drone (the game's class is internal: by its name).</summary>
    private static bool SteersDrone(Item terminal) => terminal.Components.FirstOrDefault(c => c.GetType().Name == "Sonar") is { } sonar
        && sonar.GetType().GetProperty("UseTransducers")?.GetValue(sonar) is true;

    /// <summary>Why <see cref="Start"/> failed, for the report.</summary>
    internal string Failure { get; private set; } = "";

    /// <summary>Puts the sub into the level; false if there is no room.</summary>
    protected abstract bool Place();

    internal abstract void Update(float deltaTime);

    /// <summary>Relations just dropped because of an attack.</summary>
    internal virtual void OnOffended() { }

    /// <summary>One of our crew hurt one of theirs.</summary>
    /// <remarks>Two visits may be in play (the arrest shuttle besides another): it goes to the one the victim belongs to.</remarks>
    internal void CrewHurt(Character attacker, Character victim) => (Rkkf.VisitOf(victim) ?? this).OnCrewHurt(attacker, victim);
    protected virtual void OnCrewHurt(Character attacker, Character victim) => Rkkf.Offend(attacker, victim, Rkkf.Log);

    internal Character? Commander => Crew.Where(c => !c.IsDead && !c.IsIncapacitated)
        .OrderBy(c => c.HasJob("captain") ? 0 : 1).FirstOrDefault();

    /// <summary>A line on the radio from the sub's commander, by the charter: «[К1] Челнок «Комарик»: …».</summary>
    protected void Say(string key, params object[] args)
    {
        if (Silent || Commander is not { } cmd) return;
        var text = RkkfLang.T(Lang, key, args);
        if (Ustav.Radio(cmd, $"[К1] «{Name}», {Rank(cmd)} {cmd.Name}: {text}", 1, identifier: $"ntcslogistics.rkkf.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"РККФ «{Name}», {Rank(cmd)} {cmd.Name}: {text}");
    }

    /// <summary>A word or phrase in the sub's language (for the parts of a line).</summary>
    protected string Word(string key) => RkkfLang.T(Lang, key);

    /// <summary>The sub's own crew AI (its commander's ship orders) stays off while the plugin steers it.</summary>
    protected void CrewOrdersOff()
    {
        foreach (var c in Crew)
            if (c.AIController is HumanAIController { ShipCommandManager: { Enabled: true } scm }) scm.Enabled = false;
    }

    /// <summary>The autopilot's hold-position control pulls the sub to the point, slowing down as it gets close.</summary>
    // ---- power and doors ----

    /// <summary>
    /// The sub as it was saved in the editor may have its reactor off (and so its engines dead): reactor on, automatic temperature
    /// control on, and a fuel rod in it when it has none.
    /// </summary>
    private void PowerUp()
    {
        foreach (var item in Item.ItemList.Where(i => i.Submarine == Sub && i.GetComponent<Reactor>() is not null))
        {
            var reactor = item.GetComponent<Reactor>()!;
            if (item.OwnInventory is { } slots && !slots.AllItems.Any(i => i.Condition > 0)
                && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rod))
                Entity.Spawner?.AddItemToSpawnQueue(rod, slots, spawnIfInventoryFull: false);
            reactor.PowerOn = true;
            reactor.AutoTemp = true;
#if SERVER
            item.CreateServerEvent(reactor);
#endif
        }
        // Subs run on batteries (the Coalition shuttle has no reactor): charged full. The helm works even without power (its
        // autopilot drives the engines; unpowered it did nothing, and the shuttle never moved), as the engines already do.
        foreach (var pc in Item.ItemList.Where(i => i.Submarine == Sub).Select(i => i.GetComponent<PowerContainer>()).Where(p => p is not null))
            pc!.Charge = pc.GetCapacity();
        foreach (var helm in Item.ItemList.Where(i => i.Submarine == Sub).Select(i => i.GetComponent<Steering>()).Where(s => s is not null))
            helm!.MinVoltage = 0;
        EnginesOn();
    }

    /// <summary>
    /// Engines cut off by a switch or a relay in the sub's own wiring: every toggle switch whose output drives a relay that powers an
    /// engine (or the engine itself) is turned on, and every such relay too. Other switches (doors, lights, alarms) are left alone.
    /// </summary>
    private void EnginesOn()
    {
        static bool IsEngine(Item i) => i.Components.Any(c => c.GetType().Name == "Engine");
        static ItemComponent? Relay(Item i) => i.Components.FirstOrDefault(c => c.GetType().Name == "RelayComponent");
        static IEnumerable<Item> Out(Item i, params string[] names) => (i.Connections ?? new List<Connection>())
            .Where(c => names.Contains(c.Name)).SelectMany(c => c.Recipients).Select(r => r.Item).Distinct();
        bool RelayFeedsEngine(Item relay) => Out(relay, "power_out").Any(IsEngine);

        var turned = 0;
        foreach (var item in Item.ItemList.Where(i => i.Submarine == Sub))
        {
            // A relay that powers an engine: on.
            if (Relay(item) is { } relay && RelayFeedsEngine(item) && relay.GetType().GetProperty("IsOn")?.GetValue(relay) is false)
            {
                relay.GetType().GetMethod("SetState")?.Invoke(relay, new object[] { true, false });
                turned++;
            }
            // A toggle switch driving such a relay (or an engine): on.
            if (item.GetComponent<Controller>() is { IsToggle: true, State: false } toggle
                && Out(item, "signal_out", "trigger_out").Any(r => IsEngine(r) || (Relay(r) is not null && RelayFeedsEngine(r))))
            {
                toggle.State = true;
                turned++;
            }
        }
        if (turned > 0) Print($"РККФ: «{Name}» — включено рубильников и реле двигателей: {turned}", Color.LightBlue);

        // And in case the wiring still keeps them dead (a switch through logic or a panel): the RKKF's engines run without power
        // from the grid (an engine with no minimum voltage gives full thrust whatever its supply).
        foreach (var engine in Item.ItemList.Where(i => i.Submarine == Sub).SelectMany(i => i.Components).OfType<Powered>()
                     .Where(c => c.GetType().Name == "Engine"))
            engine.MinVoltage = 0;
    }

    private readonly Dictionary<Door, double> openedFor = new();

    /// <summary>
    /// Doors and hatches the game's bots cannot open themselves (worked by a button or an airlock circuit): when one of them is on the
    /// way through one — of their sub or ours — it opens for him, and closes again 3 s after nobody of them is near it.
    /// </summary>
    internal void Doorman()
    {
        var now = Timing.TotalTime;
        var moving = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: not (null or AIObjectiveIdle) }
            && c.AnimController.TargetMovement.LengthSquared() > 0.01f).ToList();
        if (moving.Count == 0 && openedFor.Count == 0) return;
        var doors = moving.Count == 0 ? new List<Door>() : Item.ItemList.Where(i => i.Submarine == Sub || i.Submarine == Submarine.MainSub)
            .Select(i => i.GetComponent<Door>()).Where(d => d is not null).Select(d => d!).ToList();
        foreach (var c in moving)
        {
            foreach (var door in doors.Where(d => d.IsClosed && Vector2.Distance(d.Item.WorldPosition, c.WorldPosition) < 150))
            {
                door.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: true);
                openedFor[door] = now;
            }
        }
        foreach (var door in openedFor.Keys.ToList())
        {
            if (door.Item.Removed) { openedFor.Remove(door); continue; }
            if (Crew.Any(c => !c.IsDead && Vector2.Distance(c.WorldPosition, door.Item.WorldPosition) < 200)) { openedFor[door] = now; continue; }
            if (now - openedFor[door] < 3) continue;
            if (door.IsOpen) door.TrySetState(open: false, isNetworkMessage: false, sendNetworkMessage: true);
            openedFor.Remove(door);
        }
    }

    // ---- arms and war ----

    private static readonly HashSet<Character> armed = new();
    private bool boarded;

    /// <summary>Every Krasnoflotets carries a rifle or a submachine gun with ammunition (given once).</summary>
    private void Arm()
    {
        var rnd = new Random();
        foreach (var c in Crew.Where(c => !c.IsDead && c.Inventory is not null && armed.Add(c)))
        {
            if (c.Inventory.FindItem(i => i.Prefab.Identifier.Value is "rifle" or "smg", recursive: true) is not null) continue;
            var kit = rnd.Next(2) == 0 ? new[] { "rifle", "riflebullet", "riflebullet", "riflebullet" } : new[] { "smg", "smgmagazine", "smgmagazine" };
            foreach (var id in kit)
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p)) Entity.Spawner?.AddItemToSpawnQueue(p, c.Inventory);
        }
    }

    /// <summary>
    /// At war: the guards stay on their guns (the commander's ship orders); everyone else but the commander and the medics comes
    /// aboard our sub armed and shoots our crew; one engineer (or mechanic) goes for our reactor to overload it with fuel rods.
    /// </summary>
    protected void War(Submarine us)
    {
        if (boarded) return;
        boarded = true;
        var gunners = Crew.Where(c => !c.IsDead && c.HasJob("securityofficer"))
            .Take(Item.ItemList.Count(i => i.Submarine == Sub && i.GetComponent<Turret>() is not null)).ToHashSet();
        var boarders = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && !gunners.Contains(c) && !c.HasJob("medicaldoctor")).ToList();
        var saboteur = boarders.FirstOrDefault(c => c.HasJob("engineer")) ?? boarders.FirstOrDefault(c => c.HasJob("mechanic"));
        foreach (var b in boarders)
        {
            if (b.AIController is not HumanAIController ai) continue;
            AIObjective job = b == saboteur ? new SabotageObjective(b, ai.ObjectiveManager, us) : new BoardObjective(b, ai.ObjectiveManager, us);
            ai.ObjectiveManager.AddObjective(job);
        }
        if (boarders.Count > 0) Say("boarding");
        Print($"РККФ: «{Name}» — абордаж: {boarders.Count} человек{(saboteur is not null ? $", диверсант {saboteur.Name} идёт к нашему реактору" : "")}", Color.OrangeRed);
    }

    // ---- distress and mutual aid ----

    private bool evacSent, evacReported, beaconSent, aiding;
    private int maydayStep;
    private static readonly float[] MaydaySteps = [0.35f, 0.5f, 0.65f, 0.8f];
    private double aidStart;
    private Character? evacuee;
    private static readonly Dictionary<Character, string> ranks = new();

    /// <summary>Share of the sub's room volume under water (0–1).</summary>
    internal static float Flooding(Submarine s)
    {
        // No lists built (tester's fix).
        float volume = 0f, water = 0f;
        var hulls = Hull.HullList;
        for (int i = 0; i < hulls.Count; i++)
        {
            var h = hulls[i];
            if (h == null || h.Removed || h.Submarine != s) continue;
            volume += h.Volume;
            water += h.WaterVolume;
        }
        return volume <= 0 ? 0 : water / volume;
    }

    /// <summary>Takes the attack handlers off the visitors' crews and forgets them (round end and unload; tester's leak fix).</summary>
    internal static void Shutdown()
    {
        foreach (var (c, handler) in Watched)
        {
            try
            {
                if (c != null && !c.Removed) c.OnAttacked -= handler;
            }
            catch { /* closing */ }
        }
        Watched.Clear();
        Named.Clear();
        armed.Clear();
        ranks.Clear();
    }

    /// <summary>Holes in a sub's hull (not open hatches).</summary>
    internal static List<Gap> Leaks(Submarine s) =>
        Gap.GapList.Where(g => NtcsLogistics.Leaks.Real(g, s)).ToList();

    /// <summary>The RKKF charter's rank of a crewman of theirs (Краснофлотцы РККФ), by post.</summary>
    internal static string Rank(Character c)
    {
        if (ranks.TryGetValue(c, out var r)) return r;
        r = c.Info?.Job?.Prefab.Identifier.Value switch
        {
            "captain" => "Старший лейтенант",
            "medicaldoctor" => "Старший военфельдшер",
            "engineer" => "Старшина",
            "mechanic" => "Старший Краснофлотец",
            _ => "Краснофлотец",
        };
        ranks[c] = r;
        return r;
    }

    /// <summary>Whoever of our bots speaks for us on the radio: the captain, else the navigator, else any.</summary>
    protected static Character? OurRadio => Captain.Bot() ?? Navigator.Bot()
        ?? Character.CharacterList.FirstOrDefault(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew());

    /// <summary>The whole crew is dead: the sub's automatic beacon goes off (once).</summary>
    protected void AutoBeacon()
    {
        if (beaconSent) return;
        beaconSent = true;
        var sunk = Flooding(Sub) > 0.5f;
        OurRadio?.Report($"Принят автоматический сигнал бедствия: подлодка РККФ «{Name}», код {Ustav.Code(Sub)}{(sunk ? ", затоплена" : "")}. Экипаж не отвечает.",
            channel: Channel.Emergency, identifier: $"ntcslogistics.rkkfbeacon.{Sub.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        Print($"РККФ: «{Name}» — экипаж погиб{(sunk ? ", подлодка затоплена" : "")}; автоматический сигнал бедствия", Color.OrangeRed);
    }

    /// <summary>
    /// Their own trouble and ours. Flooding past 35%: a distress call, repeated at 50, 65 and 80%. Past 60%, or one man left standing: one of them swims over to us
    /// and comes aboard through our hatches. Our sub in a real disaster while they
    /// are still afloat and in the level (see <see cref="Rkkf.Disaster"/>): they come alongside, their mechanics and engineers weld our holes, their medic treats our people.
    /// True while helping us (their own plan waits).
    /// </summary>
    protected bool Emergency(Submarine us)
    {
        var own = Flooding(Sub);
        // Distress calls at 35%, and again at 50, 65 and 80% as it gets worse.
        var step = MaydaySteps.Count(t => own > t);
        if (step > maydayStep)
        {
            maydayStep = step;
            Say("mayday", Ustav.Code(Sub), (int)(own * 100));
            OurRadio?.Report($"Принят сигнал бедствия РККФ «{Name}», код {Ustav.Code(Sub)}: затопление {(int)(own * 100)}%.", channel: Channel.Emergency,
                identifier: $"ntcslogistics.rkkfmayday.{Sub.ID}.{step}".ToIdentifier(), minDurationBetweenSimilar: 60);
            Print($"РККФ: «{Name}» тонет — затопление {(int)(own * 100)}%, сигнал бедствия", Color.OrangeRed);
        }
        if (SunkenRescue.Run(this, us, own)) return true;
        if (!evacSent && (own > 0.6f || Crew.Count(c => !c.IsDead && !c.IsIncapacitated) <= 1)) StartEvacuee(us);
        if (evacuee is { } e && !evacReported && e.Submarine == us)
        {
            evacReported = true;
            OurRadio?.Report($"{Rank(e)} {e.Name} с подлодки РККФ «{Name}» принят на борт.", channel: Channel.Command,
                identifier: $"ntcslogistics.rkkfevac.{e.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        }

        // Help for us: only while they are afloat, not at war with us, and free to manoeuvre.
        if (Rkkf.Current == Rkkf.Stance.War || own > 0.3f || !CanHunt)
        {
            if (aiding) EndAid();
            return false;
        }
        var ours = Flooding(us);
        var leaks = Leaks(us);
        var down = Character.CharacterList.Count(c => c.IsOurCrew() && c.IsHuman && !c.IsDead && c.IsIncapacitated);
        if (!aiding && Rkkf.Disaster(us) is { } why)
        {
            aiding = true;
            aidStart = Timing.TotalTime;
            Say("aid_coming");
            Print($"РККФ: «{Name}» идёт к нам на помощь — {why}", Color.LightGreen);
            foreach (var (id, who) in new[] { ("weldingtool", "mechanic"), ("weldingfueltank", "mechanic"), ("wrench", "engineer") })
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var tool))
                    foreach (var c in Crew.Where(c => !c.IsDead && c.HasJob(who) && c.Inventory?.FindItemByIdentifier(tool.Identifier, recursive: true) is null))
                        Entity.Spawner?.AddItemToSpawnQueue(tool, c.Inventory);
        }
        if (!aiding) return false;
        if (ours < 0.05f && leaks.Count == 0 && down == 0 && Timing.TotalTime - aidStart > 60 || Timing.TotalTime - aidStart > 480) { EndAid(); return false; }

        var side = Sub.WorldPosition - us.WorldPosition;
        side = side.LengthSquared() > 1 ? Vector2.Normalize(side) : Vector2.UnitY;
        HoldAt(us.WorldPosition + side * 3500);
        foreach (var c in Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander && c != evacuee))
        {
            if (c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            if (c.HasJob("mechanic") || c.HasJob("engineer"))
            {
                if (manager.Objectives.Any(o => o is AIObjectiveFixLeak)) continue;
                var leak = leaks.Where(g => !Crew.Any(o => o.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(x => x is AIObjectiveFixLeak f && f.Leak == g)))
                    .OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, c.WorldPosition)).FirstOrDefault();
                if (leak is not null) manager.AddObjective(new AIObjectiveFixLeak(leak, c, manager, isPriority: true));
            }
            else if (c.HasJob("medicaldoctor") && c.Submarine != us && down > 0
                     && !manager.Objectives.OfType<EvacuateObjective>().Any())
            {
                // Aboard our sub he counts as one of our medics and treats our wounded.
                manager.AddObjective(new EvacuateObjective(c, manager, us));
            }
        }
        return true;
    }

    private void EndAid()
    {
        aiding = false;
        Say("aid_done");
        Print($"РККФ: «{Name}» — помощь окончена, возвращается к своему делу", Color.LightBlue);
        var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
        foreach (var c in Crew.Where(c => !c.IsDead && c != evacuee))
        {
            if (c.AIController is not HumanAIController ai) continue;
            ai.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveFixLeak or EvacuateObjective);
            if (home is not null && c.Submarine != Sub) ai.ObjectiveManager.AddObjective(new EvacuateObjective(c, ai.ObjectiveManager, Sub));
        }
    }

    /// <summary>One of them (not the commander) swims to our sub and asks to be let in.</summary>
    private void StartEvacuee(Submarine us)
    {
        evacSent = true;
        evacuee = Crew.Where(c => !c.IsDead && !c.IsIncapacitated).OrderBy(c => c == Commander ? 1 : 0).FirstOrDefault();
        if (evacuee?.AIController is not HumanAIController ai) return;
        ai.ObjectiveManager.AddObjective(new EvacuateObjective(evacuee, ai.ObjectiveManager, us));
        Ustav.Radio(evacuee, $"[К0] «{Name}», {Rank(evacuee)} {evacuee.Name}: {RkkfLang.T(Lang, "evac_plea", Ustav.CallSign(us))}", 0,
            identifier: $"ntcslogistics.rkkfplea.{evacuee.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        Print($"РККФ: {Rank(evacuee)} {evacuee.Name} с «{Name}» плывёт к нам за помощью", Color.OrangeRed);
    }

    // ---- hunting pirates and the Coalition ----

    private Submarine? prey;
    private float fireAt;
    private double nextChaseRoute;
    private static readonly System.Reflection.FieldInfo? TurretTarget =
        typeof(Turret).GetField("targetRotation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo? TurretPending =
        typeof(Turret).GetField("updatePending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>A sub of the Coalition (its mission says faction="coalition") or of pirates, with a living crew aboard.</summary>
    internal static string? EnemyKind(Submarine s)
    {
        if (s.Removed || s == Submarine.MainSub || s.Info is not { } info || Rkkf.Hidden(s)) return null;
        if (info.Type is SubmarineType.Outpost or SubmarineType.OutpostModule or SubmarineType.Wreck or SubmarineType.BeaconStation or SubmarineType.Ruin) return null;
        var crew = Character.CharacterList.Where(c => c.Submarine == s && c.IsHuman && !c.IsDead && !c.Removed && !c.IsOurCrew()).ToList();
        if (crew.Count == 0) return null;
        var missions = (GameMain.GameSession?.Missions ?? Enumerable.Empty<Mission>()).OfType<SubmarineEncounterMission>().Where(m => m.MissionSub == s).ToList();
        if (missions.Any(m => m.Prefab.Tags.Contains(Rkkf.Tag))) return null;   // another RKKF sub
        if (missions.Any(m => m.Prefab.ConfigElement.GetAttributeIdentifier("faction", Identifier.Empty) == "coalition".ToIdentifier())) return "coalition";
        return crew.Any(c => c.TeamID is CharacterTeamType.Team2 or CharacterTeamType.None) ? "pirates" : null;
    }

    /// <summary>Docked to us, at war with us, or mid-manoeuvre: no hunting now.</summary>
    protected virtual bool CanHunt => true;

    /// <summary>
    /// The RKKF fights pirates and the Coalition on sight, anywhere in the level: drops what it was doing, closes to 40 m and opens fire
    /// with its own turrets (aimed by the plugin: the game's turret AI takes the Coalition for friends). True while hunting.
    /// </summary>
    protected bool Hunt()
    {
        if (!CanHunt || Rkkf.Current == Rkkf.Stance.War) return false;
        if (prey is not null && EnemyKind(prey) is null)
        {
            Say("hunt_done");
            Print($"РККФ: «{Name}» — цель «{Ustav.CallSign(prey)}» подавлена", Color.LightGreen);
            prey = null;
            return false;
        }
        if (prey is null)
        {
            prey = Submarine.Loaded.Where(s => s != Sub && EnemyKind(s) is not null)
                .OrderBy(s => Vector2.DistanceSquared(s.WorldPosition, Sub.WorldPosition)).FirstOrDefault();
            if (prey is null) return false;
            var kind = EnemyKind(prey);
            Say(kind == "coalition" ? "hunt_coalition" : "hunt_pirates");
            Print($"РККФ: «{Name}» атакует «{Ustav.CallSign(prey)}» ({(kind == "coalition" ? "Коалиция" : "пираты")})", Color.OrangeRed);
        }
        // Far off: along the main passage towards it (holding position straight at a point 500 m away runs the sub into the rock);
        // within 80 m: closes to 40 m and holds there, guns firing.
        var distance = Vector2.Distance(Sub.WorldPosition, prey.WorldPosition);
        if (distance > 8000)
        {
            if (Timing.TotalTime >= nextChaseRoute)
            {
                nextChaseRoute = Timing.TotalTime + 15;
                Travel(Rkkf.Road(Sub.WorldPosition, Rkkf.OnPath(prey.WorldPosition)));
            }
            else Travel();
        }
        else
        {
            var away = Sub.WorldPosition - prey.WorldPosition;
            away = away.LengthSquared() > 1 ? Vector2.Normalize(away) : Vector2.UnitY;
            HoldAt(prey.WorldPosition + away * 4000);
        }
        Gunnery(prey);
        return true;
    }

    /// <summary>Every working turret within 60 m swings at the prey's nearest room and fires when it points there (never across our sub).</summary>
    protected void Gunnery(Submarine target)
    {
        if (TurretTarget is null || Timing.TotalTime < fireAt) return;
        fireAt = (float)Timing.TotalTime + 0.5f;
        foreach (var t in subTurrets)
        {
            if (t?.Item == null || t.Item.Removed || t.Item.Condition <= 0f) continue;
            var turret = t;
            var aim = Hull.HullList.Where(h => h.Submarine == target)
                .Select(h => h.WorldPosition).OrderBy(p => Vector2.DistanceSquared(p, turret.Item.WorldPosition)).Cast<Vector2?>().FirstOrDefault();
            if (aim is not { } point || Vector2.Distance(point, turret.Item.WorldPosition) > 6000 || !turret.IsWithinAimingRadius(point)) continue;
            var angle = MathUtils.WrapAngleTwoPi(-MathUtils.VectorToAngle(point - turret.Item.WorldPosition));
            TurretTarget.SetValue(turret, angle);
            TurretPending?.SetValue(turret, true);
            turret.IsActive = true;
            // A torpedo or a rocket bursting by their own hull sinks them: the Komarik did it to herself on 30 Dec.
            if (FarFire.Far(turret.Item) && Mechanic.DistanceToHull(Sub, point) < FarFire.Nearest(turret.Item)) continue;
            var toTarget = Vector2.Normalize(point - turret.Item.WorldPosition);
            if (Vector2.Dot(turret.GetFiringDirection(), toTarget) < 0.97f) continue;
            if (Submarine.MainSub is { } us && Enumerable.Range(1, 9).Any(k => Mechanic.DistanceToHull(us,
                    Vector2.Lerp(turret.Item.WorldPosition, point, k / 10f)) < 100)) continue;
            turret.Use(0.5f);
        }
    }

    private Vector2? anchor;

    /// <summary>
    /// Stands where it is. The place is taken once: given «hold where you are now» twice a second, the autopilot corrected nothing, and a shuttle
    /// waiting for our hatch to come out from under a rock sank or drifted against the wall.
    /// </summary>
    internal void Stay()
    {
        var at = anchor is { } a && Vector2.Distance(a, Sub.WorldPosition) < 1500 ? a : Sub.WorldPosition;
        HoldAt(at);
        anchor = at;
    }

    protected void HoldAt(Vector2 point)
    {
        if (Helm is null) return;
        anchor = null;
        KeepOffHelm();
        Helm.AutoPilot = true;
        Helm.SetMaintainPosition();
        Helm.PosToMaintain = point;
    }

    /// <summary>
    /// Their own crew off the helm: an NPC at the nav terminal with the game's order to «navigate to the destination» or «tactically»
    /// reset the autopilot every tick to its own course — the patrol moved, but never towards us. Orders to steer are dropped, and
    /// whoever stands at the terminal steps away; the plugin's hold-position autopilot does the steering.
    /// </summary>
    private void KeepOffHelm()
    {
        foreach (var c in Crew)
        {
            if (c.IsDead || c.Removed || c.AIController is not HumanAIController ai) continue;
            var manager = ai.ObjectiveManager;
            manager.CurrentOrders.RemoveAll(o => o.TargetItemComponent is Steering || o.Objective is AIObjectiveOperateItem { Component: Steering });
            c.CurrentOrders?.RemoveAll(o => o.TargetItemComponent is Steering);
            manager.Objectives.RemoveAll(o => o is AIObjectiveOperateItem { Component: Steering });
            // Unless he is mending it: a broken terminal steers nothing.
            if (c.SelectedItem == Helm!.Item && manager.CurrentObjective is not AIObjectiveRepairItem
                && !manager.Objectives.Any(o => o is AIObjectiveRepairItem r && r.Item == Helm.Item)) c.SelectedItem = null;
        }
    }

    /// <summary>Follows a road of waypoints; true once the last one is reached.</summary>
    private float stuckFor;

    private Queue<Vector2>? detour;
    protected int DetourLeft => detour?.Count ?? 0;
    private double detourStepSince;

    /// <summary>How far above the docked place a shuttle lines up before coming down.</summary>
    protected const float LineUp = 600;

    /// <summary>
    /// The last metres to a place by our sub, the way a careful pilot flies them: straight for it, slower the nearer, and carried along
    /// with our sub if she drifts or a player has the helm. The autopilot alone swung about the point, or fell behind a moving sub, and
    /// the shuttle left after six minutes without docking. Farther than <paramref name="within"/> the autopilot flies.
    /// </summary>
    protected void Glide(Submarine us, Vector2 target, float most, float within = 1500)
    {
        var way = target - Sub.WorldPosition;
        if (way.Length() > within || us.Velocity.Length() > 4) return;
        var speed = way / 100 * 0.8f;
        if (speed.Length() > most) speed = Vector2.Normalize(speed) * most;
        Sub.Velocity = us.Velocity + speed;
    }

    /// <summary>Is the water over our hatch wide and high enough for this shuttle to line up and come down (no rock in it)?</summary>
    protected bool RoomAbove(DockingPort hatch)
    {
        var at = hatch.Item.WorldPosition;
        var half = Sub.Borders.Width / 2f + 100;
        var height = Sub.Borders.Height + LineUp + 200;
        foreach (var x in new[] { -half, 0, half })
            if (!Cover.Open(at + new Vector2(0, 150), at + new Vector2(x, height), 0)) return false;
        return Cover.Open(at + new Vector2(-half, height), at + new Vector2(half, height), 0)
            && Cover.Open(at + new Vector2(-half, 150), at + new Vector2(half, 150), 0);
    }

    /// <summary>Starts a fresh approach to the spot above our docking hatch (the way round is worked out on the next call).</summary>
    protected void ResetDetour() => detour = null;

    /// <summary>
    /// To the spot above our hatch the way a pilot would: from beneath or beside our sub it first goes out past our hull's side, then
    /// up past its top, then over the hatch — not straight up into our keel, where the shuttle used to push and stay. True once it
    /// is holding at the spot.
    /// </summary>
    protected bool AlignAbove(Submarine us, Vector2 target)
    {
        if (detour is null)
        {
            detour = Detour(us, target);
            detourStepSince = Timing.TotalTime;
        }
        if (detour.Count > 0)
        {
            var next = detour.Peek();
            HoldAt(next);
            // The autopilot hangs where it is with open water before it: on 30 Dec the Komarik stood five minutes 47 m off and went away. Carried on by hand.
            if (Timing.TotalTime - detourStepSince > 12 && Sub.Velocity.Length() < 0.4f && Cover.Open(Sub.WorldPosition, next, 0)) Glide(us, next, 1.5f, 8000);
            // Reached, or a minute on it (stuck on something): the next one.
            if (Vector2.Distance(Sub.WorldPosition, next) < 400 || Timing.TotalTime - detourStepSince > 60)
            {
                detour.Dequeue();
                detourStepSince = Timing.TotalTime;
            }
            return false;
        }
        HoldAt(target);
        if (Vector2.Distance(Sub.WorldPosition, target) is > 1500 and < 8000 && Sub.Velocity.Length() < 0.4f && Cover.Open(Sub.WorldPosition, target, 0)) Glide(us, target, 1.5f, 8000);
        return true;
    }

    /// <summary>How many of a terminal's two steering outputs lead somewhere.</summary>
    private static int Wired(Item terminal) =>
        terminal.Connections?.Count(c => c.Name is "velocity_x_out" or "velocity_y_out" && c.Recipients.Any()) ?? 0;

    private Queue<Vector2> Detour(Submarine us, Vector2 target)
    {
        var road = new Queue<Vector2>();
        // Our hull's box in world coordinates (Borders: X left, Y top, relative to the sub's position).
        var left = us.WorldPosition.X + us.Borders.X;
        var right = left + us.Borders.Width;
        var top = us.WorldPosition.Y + us.Borders.Y;
        var centre = (left + right) / 2;
        var halfW = Sub.Borders.Width / 2f;
        var halfH = Sub.Borders.Height / 2f;
        var p = Sub.WorldPosition;
        var lowerThanTop = p.Y - halfH < top + 300;
        var overUs = p.X + halfW > left - 300 && p.X - halfW < right + 300;
        if (lowerThanTop && overUs)
        {
            // Under or against our hull: out past the nearer side, keeping its depth, then up beside us.
            var side = p.X >= centre ? 1 : -1;
            var x = side > 0 ? right + halfW + 800 : left - halfW - 800;
            road.Enqueue(new Vector2(x, p.Y));
            road.Enqueue(new Vector2(x, target.Y));
        }
        else if (lowerThanTop)
        {
            // Beside us and low: straight up first, clear of our hull.
            road.Enqueue(new Vector2(p.X, target.Y));
        }
        return road;
    }

    /// <summary>Standing against rock, it soon leaves out that point of its road. Not the patrols: they sailed well as they were.</summary>
    protected virtual bool SkipsRock => true;

    protected bool Travel(Queue<Vector2>? newRoad = null)
    {
        // A road laid anew every 20 s does not start the count of standing still again: it never got to the end, and the sub never left the rock.
        if (newRoad is not null) { road = newRoad; if (!SkipsRock) stuckFor = 0; }
        if (road is null || road.Count == 0) return true;
        var next = road.Peek();
        // Wedged against rock for 20 s (the way past the end outpost may run into the wall): that point is skipped.
        stuckFor = Sub.Velocity.Length() < 0.3f ? stuckFor + (SkipsRock ? 0.5f : 0.25f) : 0;
        if (Vector2.Distance(Sub.WorldPosition, next) < 1000 || stuckFor > 20)
        {
            stuckFor = 0;
            road.Dequeue();
            if (road.Count == 0) return true;
            next = road.Peek();
        }
        HoldAt(next);
        return false;
    }

    /// <summary>Back above the level, out of play, crew and all.</summary>
    private double nextDepartRoute;

    /// <summary>
    /// The way out is done (or took too long): the sub disappears only once it is really gone — past the end outpost, or out of
    /// everyone's sight (200 m from our sub and from every player). Otherwise (stuck, engines dead, still in view) it keeps going for
    /// the exit; before, it vanished wherever it happened to be, even right in front of us.
    /// </summary>
    protected void Depart()
    {
        var exit = Rkkf.OnPath(Rkkf.EndOfLevel());
        var pastEnd = Vector2.Distance(Sub.WorldPosition, exit) < 4000
            || (Rkkf.EndOfLevel().X - Rkkf.StartOfLevel().X) * (Sub.WorldPosition.X - exit.X) > 0;
        var unseen = (Submarine.MainSub is not { } us || Mechanic.DistanceToHull(us, Sub.WorldPosition) > 20000)
            && Character.CharacterList.Where(c => c.IsPlayer && !c.IsDead).All(c => Vector2.Distance(c.WorldPosition, Sub.WorldPosition) > 20000);
        if (departSince < 0) departSince = Timing.TotalTime;
        // Out of sight and stuck on the way for 10 minutes: gone too (nobody sees it vanish).
        if (unseen && (pastEnd || Timing.TotalTime - departSince > 600)) { Hide(); return; }
        if (Timing.TotalTime < nextDepartRoute) return;
        nextDepartRoute = Timing.TotalTime + 60;
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
    }

    /// <summary>When the sub first set out for the exit (for <see cref="Depart"/>).</summary>
    private double departSince = -1;

    protected void Hide()
    {
        if (Level.Loaded is { } level) Sub.SetPosition(new Vector2(level.StartPosition.X, level.Size.Y + Sub.Borders.Height + 1000.0f));
        Done = true;
    }

    /// <summary>The crew turns on us: Team2 is hostile to the players' team; the commander's ship orders target our sub.</summary>
    protected void TurnHostile()
    {
        foreach (var c in Crew.Where(c => !c.IsDead)) c.SetOriginalTeamAndChangeTeam(CharacterTeamType.Team2, processImmediately: true);
        // The sub goes over with them: the game lets nobody weld or mend aboard a sub of another side.
        Sub.TeamID = CharacterTeamType.Team2;
        if (Commander?.AIController is HumanAIController ai && Submarine.MainSub is { } ours)
            ai.InitShipCommandManager(new[] { ours }, Crew.Where(c => !c.IsDead));
    }

    protected static Character? OurCommander => Captain.Bot();

    /// <summary>
    /// The RKKF's own enemies near their sub (monsters, pirates and other hostile NPCs): each of their guards — or anyone free when
    /// there are no guards — takes a turret aimed that way, by the game's own order (the gunner reloads it himself).
    /// </summary>
    protected void ArmTurrets()
    {
        var foe = Character.CharacterList.FirstOrDefault(c => !c.IsDead && !c.Removed && Threat(c) && c.TeamID != CharacterTeamType.FriendlyNPC
            && (c.AIController is EnemyAIController { PetBehavior: null } || (c.IsHuman && c.TeamID is CharacterTeamType.Team2 or CharacterTeamType.None))
            && Mechanic.DistanceToHull(Sub, c.WorldPosition) < 5000);
        if (foe is null || !OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab)) return;
        var turrets = new List<Item>(subTurrets.Count);
        for (int i = 0; i < subTurrets.Count; i++)
        {
            var t = subTurrets[i];
            if (t?.Item != null && !t.Item.Removed && t.Item.Condition > 0f) turrets.Add(t.Item);
        }
        var manned = Crew.SelectMany(c => c.CurrentOrders ?? new List<Order>()).Where(o => o.Identifier == "operateweapons")
            .Select(o => o.TargetItemComponent?.Item).ToHashSet();
        var gunners = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.HasJob("securityofficer")).ToList();
        if (gunners.Count == 0) gunners = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && !c.HasJob("captain")).Take(1).ToList();
        foreach (var gunner in gunners)
        {
            if (gunner.CurrentOrders?.Any(o => o.Identifier == "operateweapons") == true) continue;
            var turret = turrets.Where(t => !manned.Contains(t))
                .OrderBy(t => t.GetComponent<Turret>()!.IsWithinAimingRadius(foe.WorldPosition) ? 0 : 1)
                .ThenBy(t => Vector2.DistanceSquared(t.WorldPosition, foe.WorldPosition)).FirstOrDefault();
            if (turret is null) return;
            manned.Add(turret);
            gunner.SetOrder(new Order(prefab, turret, turret.GetComponent<Turret>()).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
        }
    }

    /// <summary>Whether they fear this enemy at all (the Church does not shoot husks).</summary>
    protected virtual bool Threat(Character c) => true;

    /// <summary>At war the sub turns on us the moment it appears.</summary>
    protected bool StartWar()
    {
        if (Rkkf.Current != Rkkf.Stance.War) return false;
        Say("war");
        TurnHostile();
        return true;
    }
}

/// <summary>
/// Жучара-К2, the RKKF research sub: passes by. With a living Thalamus in the level it goes to that wreck and studies it for three
/// minutes, then goes on; without one it crosses the whole map. Hails the crew once when it passes within 60 m; its guard takes
/// the turrets against monsters and pirates. At war it attacks instead.
/// </summary>
internal sealed class ZhucharaVisit : RkkfVisit
{
    private enum Phase { ToTarget, Study, Exit, Attack }
    private Phase phase;
    private double phaseStart;
    private Vector2 exitPoint;
    private Submarine? thalamus;
    private bool hailed;

    internal ZhucharaVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => phase switch
    {
        Phase.ToTarget => thalamus is null ? "идёт транзитом через карту" : "идёт к таламусу (в эфире не называет)",
        Phase.Study => "изучает таламус",
        Phase.Exit => "уходит к краю карты",
        _ => "атакует",
    };
    internal override bool HoldsUs => false;

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us) return false;
        var path = Rkkf.MainPath();
        if (path.Count < 2) return false;
        thalamus = Rkkf.Thalamus();
        // Out by the start outpost; off past the end outpost.
        var start = Rkkf.StartPoint();
        var end = Rkkf.OnPath(Rkkf.EndOfLevel());
        exitPoint = end;
        Sub.SetPosition(start);
        CrewOrdersOff();
        if (StartWar()) { Go(Phase.Attack); return true; }
        var firstStop = thalamus is not null ? Rkkf.OnPath(thalamus.WorldPosition) : end;
        Travel(Rkkf.Road(start, firstStop));
        Go(Phase.ToTarget);
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        Say("attacked");
        TurnHostile();
        Go(Phase.Attack);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase == Phase.Attack) { War(us); return; }
        CrewOrdersOff();
        ArmTurrets();
        Hail(us);
        if (Emergency(us) || Hunt()) return;

        switch (phase)
        {
            case Phase.ToTarget:
                if (Travel() || Elapsed > 900)
                {
                    if (thalamus is not null && Elapsed <= 900)
                    {
                        Stay();
                        Say("research_arrive");
                        Print($"РККФ: «{Name}» изучает таламус", Color.LightBlue);
                        Go(Phase.Study);
                    }
                    else ExitNow();
                }
                break;
            case Phase.Study:
                Stay();
                if (Elapsed > 180 || thalamus?.WreckAI is not { IsAlive: true })
                {
                    Say("research_done");
                    ExitNow();
                }
                break;
            case Phase.Exit:
                if (Travel() || Elapsed > 900) Depart();
                break;
        }
    }

    private void ExitNow()
    {
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Go(Phase.Exit);
    }

    /// <summary>Art. 26 in passing: identification and course, no docking.</summary>
    private void Hail(Submarine us)
    {
        if (hailed || Vector2.Distance(Sub.WorldPosition, us.WorldPosition) > 6000) return;
        hailed = true;
        Say("hail_research", Ustav.CallSign(us), Name, Ustav.Code(Sub));
        if (OurCommander is { } cmd)
            cmd.Report($"«{Name}», код {Ustav.Code(Sub)} подтверждаю. Проход разрешаю.", delay: 5,
                identifier: "ntcslogistics.rkkfpass".ToIdentifier(), minDurationBetweenSimilar: 30);
        Print($"РККФ: «{Name}» вышел на связь — {State}", Color.LightBlue);
    }
}

/// <summary>
/// U-Boat Shuttle: one man aboard, passing through. Out by the start outpost, along the main passage and away past the far end; no
/// docking, no business, no guns. He greets us on the radio as he comes within 80 m and again every 75 s while we are close (four
/// greetings, in turn), and says goodbye when he leaves us behind. Attacked at war — he answers as the others do.
/// </summary>
internal sealed class UBoatVisit : RkkfVisit
{
    private bool war, farewell;
    private int hails;
    private double lastHail = double.MinValue, started;
    private const float GreetRange = 8000;

    internal UBoatVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => war ? "атакует" : "идёт транзитом через уровень";
    internal override bool HoldsUs => false;
    internal override string Who => $"челнок РККФ «{Name}»";

    protected override bool Place()
    {
        if (Submarine.MainSub is null) return false;
        var start = Rkkf.StartPoint();
        Sub.SetPosition(start);
        CrewOrdersOff();
        started = Timing.TotalTime;
        if (StartWar()) { war = true; return true; }
        Travel(Rkkf.Road(start, Rkkf.OnPath(Rkkf.EndOfLevel())));
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || war) return;
        Say("attacked");
        TurnHostile();
        war = true;
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (war) { War(us); return; }
        CrewOrdersOff();
        Greet(us);
        if (Emergency(us)) return;
        if (Travel() || Timing.TotalTime - started > 1200) Depart();
    }

    private void Greet(Submarine us)
    {
        var near = Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < GreetRange + us.Borders.Width / 2f;
        var now = Timing.TotalTime;
        if (near && now - lastHail > 75)
        {
            lastHail = now;
            Say($"uboat_hail_{hails % 4}", Ustav.CallSign(us), Name);
            if (hails == 0)
            {
                if (OurCommander is { } cmd)
                    cmd.Report($"«{Name}», слышу вас. Проход разрешаю, счастливого пути.", delay: 5,
                        identifier: "ntcslogistics.uboatpass".ToIdentifier(), minDurationBetweenSimilar: 30);
                Print($"РККФ: «{Name}» вышел на связь — {State}", Color.LightBlue);
            }
            hails++;
            return;
        }
        // Left us behind after greeting: goodbye, once.
        if (!near && hails > 0 && !farewell && Vector2.Distance(Sub.WorldPosition, us.WorldPosition) > GreetRange * 1.6f)
        {
            farewell = true;
            Say("uboat_bye", Ustav.CallSign(us));
        }
    }
}

/// <summary>
/// Комарик, the RKKF supply shuttle: comes along the main passage to our sub, hails by the charter (art. 26 — code, purpose,
/// crew, cargo, infection), waits for the Командарм's permission (art. 28), docks on top of the sub with its lower port, and
/// then — excellent relations: drops a crate (medicine, ammunition or minerals); normal: stands by a minute; bad: its guards
/// search the sub (art. 29) — undocks and leaves for the far end of the level, where it disappears. At war it attacks at once.
/// </summary>
internal sealed class KomarikVisit : RkkfVisit
{
    private enum Phase { Approach, Hail, Align, Descend, Docked, Leave, Attack }

    /// <summary>Only on the way: never while lining up, docked to us or fighting us.</summary>
    protected override bool CanHunt => phase is Phase.Approach or Phase.Leave;
    private Phase phase;
    private Rkkf.Stance stance;
    private double phaseStart;
    private DockingPort? theirs, ours;
    private bool crateDropped, searchStarted;
    /// <summary>Our sub is damaged and relations are not bad: the shuttle docks to repair it (plus supplies when excellent).</summary>
    private bool repair, repairStarted, repairDone;
    private double repairStart;
    /// <summary>Trade-union people aboard this time (traders or agitators), chosen on normal or excellent terms.</summary>
    private UnionCrew.Kind? unionKind;
    private UnionCrew? union;
    private static readonly Random unionRandom = new();

    internal KomarikVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => $"{phase}, отношения — {Rkkf.StanceNames[(int)stance]}";
    internal override bool HoldsUs => phase is Phase.Hail or Phase.Align or Phase.Descend or Phase.Docked;

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us) return false;
        var path = Rkkf.MainPath();
        if (path.Count == 0) return false;
        // Out by the start outpost, then along the passage to us.
        Sub.SetPosition(Rkkf.StartPoint());
        stance = Rkkf.Current;
        repair = stance is Rkkf.Stance.Excellent or Rkkf.Stance.Normal && Damage(us).Total > 0;
        // On good terms, three times in five the shuttle carries trade-union people: union workers (its repair crew, when we are
        // damaged), traders or agitators — equally.
        // Called by the Profsoyuz: union people for sure (traders or agitators), unless we are on bad terms or at war.
        if (Rkkf.UnionCalled && stance is Rkkf.Stance.Excellent or Rkkf.Stance.Normal)
        {
            Rkkf.UnionCalled = false;
            unionKind = unionRandom.Next(2) == 0 ? UnionCrew.Kind.Traders : UnionCrew.Kind.Agitators;
        }
        else if (stance is Rkkf.Stance.Excellent or Rkkf.Stance.Normal && unionRandom.NextDouble() < 0.6)
        {
            var pick = unionRandom.Next(3);
            if (pick == 0 && !repair) pick = 1 + unionRandom.Next(2);
            if (pick == 1) unionKind = UnionCrew.Kind.Traders;
            else if (pick == 2) unionKind = UnionCrew.Kind.Agitators;
        }
        CrewOrdersOff();
        if (StartWar()) { Go(Phase.Attack); return true; }
        Go(Phase.Approach);
        Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition));
        return true;
    }

    internal override void OnOffended()
    {
        stance = Rkkf.Current;
        if (stance != Rkkf.Stance.War || phase == Phase.Attack) return;
        ours?.Undock();
        Say("attacked");
        TurnHostile();
        Go(Phase.Attack);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase != Phase.Attack)
        {
            CrewOrdersOff();
            ArmTurrets();
            if (Emergency(us) || Hunt()) return;
        }

        switch (phase)
        {
            case Phase.Approach:
                // Our sub may have moved: re-route now and then.
                if (Elapsed > 0 && (int)Elapsed % 20 == 0) Travel(Rkkf.Road(Sub.WorldPosition, us.WorldPosition + new Vector2(0, 2000)));
                if (Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 6000 || Travel())
                {
                    Stay();
                    Hail(us);
                    Go(Phase.Hail);
                }
                else if (Elapsed > 600) Leave(us, "не дошли до подлодки");
                break;

            case Phase.Hail:
                Stay();
                if (Elapsed > (OurCommander is null ? 15 : 9))
                {
                    ours = OurTopPort(us);
                    theirs = LowerPort();
                    if (ours is null || theirs is null) { Say("dock_unavailable"); Leave(us, "нет подходящих узлов"); break; }
                    Say("dock_approach");
                    ResetDetour();
                    Go(Phase.Align);
                }
                break;

            case Phase.Align:
            {
                var target = DockedPosition() + new Vector2(0, LineUp);
                var over = AlignAbove(us, target);
                if (over) Glide(us, target, 2);
                var off = Sub.WorldPosition - target;
                if (over && Math.Abs(off.X) < 60 && Math.Abs(off.Y) < 200 && (Sub.Velocity - us.Velocity).Length() < 1.2f) Go(Phase.Descend);
                else if (Elapsed > 360) Leave(us, "не смогли встать над узлом");
                break;
            }

            case Phase.Descend:
            {
                var target = DockedPosition();
                HoldAt(target);
                Glide(us, target, 0.8f);
                var gap = theirs!.Item.WorldPosition - ours!.Item.WorldPosition;
                if (Math.Abs(Sub.WorldPosition.X - target.X) > 250) { ResetDetour(); Go(Phase.Align); break; }
                if (Math.Abs(gap.X) < 60 && Math.Abs(gap.Y) < 150 + ours.DockedDistance)
                {
                    theirs.Dock(ours);
                    Boarding.Bridge(ours, Print);
                    Say(stance switch
                    {
                        Rkkf.Stance.Excellent => "docked_excellent",
                        Rkkf.Stance.Bad => "docked_bad",
                        _ => "docked_normal",
                    });
                    Print($"РККФ: «{Name}» пристыковался", Color.LightBlue);
                    SendPractice(us);
                    Go(Phase.Docked);
                }
                else if (Elapsed > 180) Leave(us, "стыковка не удалась");
                break;
            }

            case Phase.Docked:
                Docked(us);
                break;

            case Phase.Leave:
                if (Travel() || Elapsed > 600) Depart();
                break;

            case Phase.Attack:
                // The crew's own ship orders fight; boarders and a saboteur come over; the visit ends when the crew is gone.
                War(us);
                break;
        }
    }

    private void Hail(Submarine us)
    {
        var purpose = stance switch
        {
            _ when repair && stance == Rkkf.Stance.Excellent => "p_repair_supply",
            _ when repair => "p_repair",
            Rkkf.Stance.Excellent => "p_supply",
            Rkkf.Stance.Bad => "p_search",
            _ => "p_planned",
        };
        var alive = Crew.Count(c => !c.IsDead);
        Say("hail_shuttle", Ustav.CallSign(us), Name, Ustav.Code(Sub), Word(purpose), alive, Word(stance == Rkkf.Stance.Excellent ? "cargo_crate" : "cargo_standard"));
        if (OurCommander is { } cmd)
            cmd.Report($"Челнок «{Name}», код {Ustav.Code(Sub)} подтверждаю. Стыковку разрешаю. На время стыковки — повышенная готовность: шлюз, связь, досмотр.",
                delay: 5, identifier: "ntcslogistics.rkkfok".ToIdentifier(), minDurationBetweenSimilar: 30);
        Print($"РККФ: «{Name}» вышел на связь — {RkkfLang.T(RkkfLanguage.Russian, purpose)}; язык на борту — {RkkfLang.Title(Lang)}", Color.LightBlue);
        if (unionKind is { } kind && Commander is { } ucmd)
        {
            var who = kind == UnionCrew.Kind.Traders ? "торговцы профсоюза — снабжение и скупка руды по профсоюзной цене" : "агитаторы профсоюза с политинформацией";
            Ustav.Radio(ucmd, $"[К1] «{Name}», {Rank(ucmd)} {ucmd.Name}: На борту — {who}.", 1, delay: 8,
                identifier: "ntcslogistics.union.hail".ToIdentifier(), minDurationBetweenSimilar: 30);
            Print($"РККФ: на «{Name}» — {who}", Color.LightBlue);
        }
    }

    /// <summary>Bad terms with the Coalition: below this reputation the shuttle sends its soldiers over.</summary>
    private const float CoalitionBad = -20;

    /// <summary>
    /// On docking: its intern (the second engineer or medic aboard) always comes over for this round; with our reputation with the
    /// Coalition below −20 its five soldiers (every guard but the first) come too and take our guns.
    /// </summary>
    private void SendPractice(Submarine us)
    {
        var lang = Lang;
        var alive = Crew.Where(c => !c.IsDead && !c.IsIncapacitated).OrderBy(c => c.ID).ToList();
        var intern = alive.Where(c => c.HasJob("engineer")).Skip(1).Concat(alive.Where(c => c.HasJob("medicaldoctor")).Skip(1)).FirstOrDefault();
        if (intern is not null)
        {
            Crew.Remove(intern);
            Practice.Join(intern, soldier: false, lang, us);
            Say("practice_intern", Word(intern.HasJob("engineer") ? "w_engineer" : "w_medic"), intern.Name);
            Print($"РККФ: стажёр {Rank(intern)} {intern.Name} ({(intern.HasJob("engineer") ? "инженер" : "медик")}) с «{Name}» на практике у нас до конца раунда", Color.LightGreen);
        }
        var coalition = GameMain.GameSession?.Campaign?.GetFaction("coalition".ToIdentifier())?.Reputation.Value ?? 0;
        if (coalition >= CoalitionBad) return;
        var soldiers = alive.Where(c => c.HasJob("securityofficer")).Skip(1).ToList();
        if (soldiers.Count == 0) return;
        foreach (var s in soldiers)
        {
            Crew.Remove(s);
            Practice.Join(s, soldier: true, lang, us);
        }
        Say("practice_soldiers", soldiers.Count);
        Print($"РККФ: {soldiers.Count} краснофлотцев с «{Name}» переходят к нам на орудия до конца раунда (отношения с Коалицией {coalition:0})", Color.LightGreen);
    }

    private void Docked(Submarine us)
    {
        if (repair && !repairDone)
        {
            Repair(us);
            if (!repairDone) return;
            phaseStart = Timing.TotalTime;   // the stance's own business starts after the repair
        }
        // Trade-union people: their business instead of the stance's.
        if (unionKind is { } kind && ours is not null)
        {
            var discount = stance == Rkkf.Stance.Excellent ? 0.30f : 0.15f;
            union ??= new UnionCrew(kind, this, ours, discount, () => phase == Phase.Docked);
            union.Update(us);
            if (!union.Done) return;
            union.Tell(union.FinalLine, "done");
            theirs?.Undock();
            Leave(us, $"{union.Title} — визит окончен");
            return;
        }
        switch (stance)
        {
            case Rkkf.Stance.Excellent:
                if (!crateDropped) { crateDropped = true; DropCrate(); }
                if (Elapsed > 30) Undock(us, "undock_supply");
                break;
            case Rkkf.Stance.Normal:
                if (Elapsed > 60) Undock(us, "undock_stay");
                break;
            default:
                Search(us);
                break;
        }
    }

    /// <summary>Holes in our hull (not open hatches) and broken items aboard.</summary>
    private static (List<Gap> Leaks, List<Item> Broken, int Total) Damage(Submarine us)
    {
        var leaks = Gap.GapList.Where(g => NtcsLogistics.Leaks.Real(g, us)).ToList();
        var broken = Item.ItemList.Where(i => i.Submarine == us && i.Repairables.Any() && i.Condition <= 0).ToList();
        return (leaks, broken, leaks.Count + broken.Count);
    }

    /// <summary>
    /// The repair crew — their mechanics and engineers — comes aboard: mechanics weld the holes, and each broken item goes to
    /// whoever of them is better at it. Up to four minutes; then they return aboard their shuttle.
    /// </summary>
    private void Repair(Submarine us)
    {
        var crew = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && (c.HasJob("mechanic") || c.HasJob("engineer"))).ToList();
        var (leaks, broken, total) = Damage(us);
        if (!repairStarted)
        {
            repairStarted = true;
            repairStart = Timing.TotalTime;
            if (crew.Count == 0 || total == 0) { repairDone = true; return; }
            // Tools, so nobody turns back for want of a welder.
            foreach (var (id, who) in new[] { ("weldingtool", "mechanic"), ("weldingfueltank", "mechanic"), ("screwdriver", "engineer"), ("wrench", "mechanic") })
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var tool))
                    foreach (var c in crew.Where(c => c.HasJob(who) && c.Inventory?.FindItemByIdentifier(tool.Identifier, recursive: true) is null))
                        Entity.Spawner?.AddItemToSpawnQueue(tool, c.Inventory);
            Say("repair_start", leaks.Count, broken.Count);
            Print($"РККФ: «{Name}» ремонтирует подлодку — пробоин {leaks.Count}, поломок {broken.Count}", Color.LightGreen);
        }
        // Hand out the work every tick to whoever is free.
        foreach (var c in crew)
        {
            if (c.AIController is not HumanAIController ai) continue;
            if (ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveFixLeak or AIObjectiveRepairItem)) continue;
            if (c.HasJob("mechanic") && leaks.FirstOrDefault(g => !Assigned(g)) is { } leak)
            {
                ai.ObjectiveManager.AddObjective(new AIObjectiveFixLeak(leak, c, ai.ObjectiveManager, isPriority: true));
                continue;
            }
            var item = broken.Where(i => !Assigned(i))
                .OrderByDescending(i => i.Repairables.Average(r => r.DegreeOfSuccess(c))).FirstOrDefault();
            if (item is not null) ai.ObjectiveManager.AddObjective(new AIObjectiveRepairItem(c, item, ai.ObjectiveManager, isPriority: true));
        }
        if (total > 0 && Timing.TotalTime - repairStart < 240) return;

        // Back aboard the shuttle before the rest.
        var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
        var outside = crew.Where(c => c.Submarine != Sub).ToList();
        if (outside.Count > 0 && Timing.TotalTime - repairStart < 300 && home is not null)
        {
            foreach (var c in outside)
                if (c.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home))
                {
                    ai.ObjectiveManager.Objectives.RemoveAll(o => o is AIObjectiveFixLeak or AIObjectiveRepairItem);
                    ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, c, ai.ObjectiveManager) { CloseEnough = 100 });
                }
            return;
        }
        if (total == 0) Say("repair_done"); else Say("repair_timeout", total);
        repairDone = true;

        bool Assigned(object target) => Crew.Any(c => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o =>
            (o is AIObjectiveFixLeak f && f.Leak == target) || (o is AIObjectiveRepairItem r && r.Item == target)));
    }

    /// <summary>Art. 29 search: the guards walk through rooms of our sub for two minutes, then return aboard.</summary>
    private void Search(Submarine us)
    {
        var guards = Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.HasJob("securityofficer")).ToList();
        if (!searchStarted)
        {
            searchStarted = true;
            var rooms = Hull.HullList.Where(h => h.Submarine == us).ToList();
            var rnd = new Random();
            foreach (var g in guards)
            {
                if (g.AIController is not HumanAIController ai || rooms.Count == 0) continue;
                for (var n = 0; n < 3; n++)
                    ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(rooms[rnd.Next(rooms.Count)], g, ai.ObjectiveManager) { CloseEnough = 150 });
            }
            Print($"РККФ: «{Name}» — досмотр подлодки, гвардейцев {guards.Count}", Color.Orange);
        }
        if (Elapsed < 120) return;
        // Back aboard their own sub before undocking.
        var home = Hull.HullList.FirstOrDefault(h => h.Submarine == Sub);
        var outside = guards.Where(g => g.Submarine != Sub).ToList();
        if (outside.Count > 0 && Elapsed < 200 && home is not null)
        {
            foreach (var g in outside)
                if (g.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home))
                    ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, g, ai.ObjectiveManager) { CloseEnough = 100 });
            return;
        }
        Undock(us, "undock_search");
    }

    /// <summary>A crate of supplies inside our sub under the docking port: medicine, ammunition or minerals, picked at random.</summary>
    private void DropCrate()
    {
        if (ours is null || !ItemPrefab.Prefabs.TryGet("metalcrate".ToIdentifier(), out var cratePrefab)) return;
        var kind = new Random().Next(3);
        List<(string Id, int Count)> contents = kind switch
        {
            0 => [("antibleeding1", 6), ("antidama1", 4), ("suture", 6), ("tourniquet", 4), ("antibloodloss2", 3)],
            1 => AmmoSet(),
            _ => SalvageRules.Minerals.Where(id => ItemPrefab.Prefabs.ContainsKey(id.ToIdentifier()))
                     .OrderBy(_ => Guid.NewGuid()).Take(4).Select(id => (id, 3)).ToList(),
        };
        var where = ours.Item.WorldPosition - new Vector2(0, 150);
        Entity.Spawner?.AddItemToSpawnQueue(cratePrefab, where, onSpawned: crate =>
        {
            foreach (var (id, count) in contents)
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p))
                    for (var n = 0; n < count; n++) Entity.Spawner?.AddItemToSpawnQueue(p, crate.OwnInventory, onSpawned: Census.MarkOwned);
        });
        var whatKey = kind switch { 0 => "k_med", 1 => "k_ammo", _ => "k_min" };
        var what = RkkfLang.T(RkkfLanguage.Russian, whatKey);
        Say("crate", Word(whatKey));
        Print($"РККФ: «{Name}» передал ящик — {what}", Color.LightGreen);
    }

    /// <summary>Ammunition for our own turrets (what their loaders take) plus revolver rounds.</summary>
    private static List<(string, int)> AmmoSet()
    {
        var set = new List<(string, int)> { ("revolverround", 12) };
        if (Submarine.MainSub is not { } us) return set;
        var loaders = Item.ItemList.Where(i => i.Submarine == us && i.GetComponent<Turret>() is not null)
            .SelectMany(t => t.linkedTo.OfType<Item>()).Select(i => i.GetComponent<ItemContainer>()).Where(c => c is not null).Distinct().ToList();
        foreach (var loader in loaders.Take(3))
        {
            var ammo = ItemPrefab.Prefabs.Where(p => loader!.CanBeContained(p) && p.DefaultPrice is { Price: > 0 })
                .OrderBy(p => p.DefaultPrice!.Price).FirstOrDefault();
            if (ammo is not null) set.Add((ammo.Identifier.Value, 2));
        }
        return set;
    }

    private void Undock(Submarine us, string line)
    {
        theirs?.Undock();
        Say(line);
        Leave(us, "визит окончен");
    }

    /// <summary>Off along the main passage to the far end of the level (away from us), where it disappears.</summary>
    private void Leave(Submarine us, string why)
    {
        if (theirs is { Docked: true }) theirs.Undock();
        if (Rkkf.MainPath().Count == 0) { Hide(); return; }
        // Off past the end outpost, far beyond it.
        Travel(Rkkf.ExitRoad(Sub.WorldPosition));
        Print($"РККФ: «{Name}» уходит — {why}", Color.LightBlue);
        Go(Phase.Leave);
    }

    /// <summary>Where the shuttle has to be for its lower port to sit right on top of ours.</summary>
    private Vector2 DockedPosition()
    {
        var offset = theirs!.Item.WorldPosition - Sub.WorldPosition;
        return ours!.Item.WorldPosition + new Vector2(0, ours.DockedDistance) - offset;
    }

    private DockingPort? LowerPort() => LowerPortOf(Sub);

    /// <summary>A sub's free bottom docking port (the one it lands on another sub with).</summary>
    internal static DockingPort? LowerPortOf(Submarine sub) => DockingPort.List
        .Where(p => p.Item.Submarine == sub && !p.IsHorizontal && !p.Docked && p.Item.WorldPosition.Y < sub.WorldPosition.Y)
        .OrderBy(p => p.Item.WorldPosition.Y).FirstOrDefault();

    /// <summary>
    /// Our sub's free top docking port for a visitor: the very port our navigator docks to stations with (not the one the game
    /// leaves us standing at an outpost with — on the Seimanus those differ); else the highest free one.
    /// </summary>
    internal static DockingPort? OurTopPort(Submarine us) =>
        Docking.SubPort(us) ?? DockingPort.List.Where(p => p.Item.Submarine == us && !p.IsHorizontal && !p.Docked && p.Item.WorldPosition.Y > us.WorldPosition.Y)
            .OrderByDescending(p => p.Item.WorldPosition.Y).FirstOrDefault();
}

/// <summary>
/// Сейманус, the RKKF mining sub: goes along the main passage from one end of the level to the other, stopping every ~200 m.
/// At a stop with minerals within 200 m of its hull its mechanics go out with plasma cutters (the same mining trip as ours) and
/// come back; then it moves on, until the route — or the minerals on it — run out, and disappears at the far end.
/// Hails once when it passes the crew; its guards take the turrets against monsters and pirates.
/// </summary>
internal sealed class SeimanusVisit : RkkfVisit
{
    private enum Phase { Travel, Mining, Exit, Attack }
    private Phase phase;
    private double phaseStart, visitStart;
    private readonly Queue<Vector2> stops = new();
    private bool hailed;
    private int trips;

    internal SeimanusVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => phase switch
    {
        Phase.Travel => $"идёт к следующей остановке (осталось {stops.Count}), вылазок {trips}",
        Phase.Mining => $"добыча на остановке, вылазок {trips}",
        Phase.Exit => "уходит за конечный аванпост",
        _ => "атакует",
    };
    internal override bool HoldsUs => false;

    private double Elapsed => Timing.TotalTime - phaseStart;
    private void Go(Phase next) { phase = next; phaseStart = Timing.TotalTime; }

    private IEnumerable<Character> Mechanics => Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.HasJob("mechanic"));

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us) return false;
        var path = Rkkf.MainPath();
        if (path.Count < 2) return false;
        // Out by the start outpost; stops every ~200 m along the passage towards the end outpost; then off past it.
        var start = Rkkf.StartPoint();
        var fromWest = Rkkf.EndOfLevel().X >= start.X;
        var ordered = (fromWest ? path.Where(p => p.X > start.X) : path.Where(p => p.X < start.X).Reverse()).ToList();
        var last = start;
        foreach (var p in ordered)
            if (Vector2.Distance(p, last) > 20000) { stops.Enqueue(p); last = p; }
        Sub.SetPosition(start);
        visitStart = Timing.TotalTime;
        CrewOrdersOff();
        if (StartWar()) { Go(Phase.Attack); return true; }
        // Each mechanic gets a plasma cutter of his own, so no trip fails for want of one.
        if (ItemPrefab.Prefabs.TryGet(MiningObjective.Cutter, out var cutter))
            foreach (var m in Mechanics.Where(m => m.Inventory?.FindItemByIdentifier(MiningObjective.Cutter, recursive: true) is null))
                Entity.Spawner?.AddItemToSpawnQueue(cutter, m.Inventory);
        NextStop();
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        Say("attacked");
        TurnHostile();
        Go(Phase.Attack);
    }

    private void NextStop()
    {
        if (stops.Count == 0)
        {
            Travel(Rkkf.ExitRoad(Sub.WorldPosition));
            Go(Phase.Exit);
            return;
        }
        var stop = stops.Dequeue();
        Travel(Rkkf.Road(Sub.WorldPosition, stop));
        Go(Phase.Travel);
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase == Phase.Attack) { War(us); return; }
        CrewOrdersOff();
        ArmTurrets();
        Hail(us);
        // Mechanics outside: no chase until they are back aboard.
        if (Emergency(us) || phase != Phase.Mining && Hunt()) return;
        // A level's worth of mining at most: 15 minutes, then off it goes.
        if (Timing.TotalTime - visitStart > 900 && phase == Phase.Travel && stops.Count > 1)
        {
            var end = stops.Last();
            stops.Clear();
            stops.Enqueue(end);
        }

        switch (phase)
        {
            case Phase.Travel:
                if (Travel() || Elapsed > 600)
                {
                    Stay();
                    var minerals = Mechanic.Minerals(Sub).ToList();
                    if (minerals.Count == 0) { NextStop(); break; }
                    var sent = 0;
                    foreach (var m in Mechanics)
                    {
                        if (m.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is MiningObjective)) continue;
                        var share = minerals.Skip(sent * MiningObjective.MaxPerTrip).Take(MiningObjective.MaxPerTrip).ToList();
                        if (share.Count == 0) break;
                        ai.ObjectiveManager.AddObjective(new MiningObjective(m, ai.ObjectiveManager, share, Sub));
                        sent++;
                        trips++;
                    }
                    if (sent == 0) { NextStop(); break; }
                    Say("mining_stop", minerals.Count);
                    Print($"РККФ: «{Name}» встал на добычу — минералов {minerals.Count}, вышло механиков {sent}", Color.LightBlue);
                    Go(Phase.Mining);
                }
                break;

            case Phase.Exit:
                if (Travel() || Elapsed > 900) Depart();
                break;

            case Phase.Mining:
                Stay();
                var busy = Mechanics.Any(m => m.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Any(o => o is MiningObjective));
                if (!busy || Elapsed > 300)
                {
                    // More within reach? Another round; otherwise move on.
                    if (busy || Mechanic.Minerals(Sub).Count() == 0 || Elapsed > 300) NextStop();
                    else Go(Phase.Travel);
                }
                break;
        }
    }

    /// <summary>Art. 26 in passing: identification and task, no docking.</summary>
    private void Hail(Submarine us)
    {
        if (hailed || Vector2.Distance(Sub.WorldPosition, us.WorldPosition) > 6000) return;
        hailed = true;
        Say("hail_mining", Ustav.CallSign(us), Name, Ustav.Code(Sub));
        if (OurCommander is { } cmd)
            cmd.Report($"«{Name}», код {Ustav.Code(Sub)} подтверждаю. Работайте, держим дистанцию.", delay: 5,
                identifier: "ntcslogistics.rkkfmine".ToIdentifier(), minDurationBetweenSimilar: 30);
        Print($"РККФ: «{Name}» вышел на связь — добыча по маршруту", Color.LightBlue);
    }
}

/// <summary>
/// Swims over to a sub and gets aboard (the game's own pathing, through its hatches and airlocks); done once inside. Above the game's
/// own "back to safety" outside (80), which would otherwise pull him back into his own flooded sub.
/// </summary>
internal sealed class EvacuateObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics evacuate".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    public override bool KeepDivingGearOn => true;

    private readonly Submarine target;
    private AIObjectiveGoTo? go;

    internal EvacuateObjective(Character character, AIObjectiveManager manager, Submarine target)
        : base(character, manager, priorityModifier: 1) => this.target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 85;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target.Removed) Abandon = true;
        else if (character.Submarine == target && character.CurrentHull is not null) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        var hull = Hull.HullList.Where(h => h.Submarine == target)
            .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (hull is null) { Abandon = true; return; }
        TryAddSubObjective(ref go,
            constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager, getDivingGearIfNeeded: true) { AllowGoingOutside = true, CloseEnough = 100 },
            onCompleted: () => RemoveSubObjective(ref go),
            onAbandon: () => { RemoveSubObjective(ref go); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        go = null;
    }
}

/// <summary>
/// ЛЕГАТ-3, the RKKF staff sub (30 men): out by the start outpost, along the main passage to far past the end outpost. Its 15 guards
/// man every gun all the way; the rest (but the commander and the medics) go out in armed parties against any threat near it —
/// monsters, pirates, the Coalition. Hunts pirates and the Coalition like the others, helps us in a disaster.
/// </summary>
internal sealed class LegatVisit : RkkfVisit
{
    private enum Phase { Transit, Attack }
    private Phase phase;
    private bool hailed;
    private float sortieTimer;

    internal LegatVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => phase == Phase.Transit
        ? $"идёт транзитом, орудия укомплектованы, за бортом {Crew.Count(c => !c.IsDead && c.Submarine is null)}"
        : "атакует";
    internal override bool HoldsUs => false;

    private IEnumerable<Character> Guards => Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c.HasJob("securityofficer"));
    private IEnumerable<Character> Party => Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != Commander
        && !c.HasJob("securityofficer") && !c.HasJob("medicaldoctor"));

    protected override bool Place()
    {
        if (Submarine.MainSub is null || Rkkf.MainPath().Count < 2) return false;
        var start = Rkkf.StartPoint();
        Sub.SetPosition(start);
        CrewOrdersOff();
        if (StartWar()) { phase = Phase.Attack; return true; }
        Travel(Rkkf.ExitRoad(start));
        phase = Phase.Transit;
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        Say("attacked");
        TurnHostile();
        phase = Phase.Attack;
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase == Phase.Attack) { War(us); return; }
        CrewOrdersOff();
        ManAllGuns();
        Hail(us);
        Sorties(deltaTime);
        if (Emergency(us) || Hunt()) return;
        if (Travel()) Depart();
    }

    /// <summary>Every working turret gets a guard (the game's own gunner AI then fires at whatever is hostile).</summary>
    private void ManAllGuns()
    {
        if (!OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab)) return;
        var turrets = Item.ItemList.Where(i => i.Submarine == Sub && i.Condition > 0 && i.GetComponent<Turret>() is not null).ToList();
        var manned = Crew.SelectMany(c => c.CurrentOrders ?? new List<Order>()).Where(o => o.Identifier == "operateweapons")
            .Select(o => o.TargetItemComponent?.Item).ToHashSet();
        foreach (var guard in Guards.Where(g => g.CurrentOrders?.Any(o => o.Identifier == "operateweapons") != true))
        {
            var turret = turrets.FirstOrDefault(t => !manned.Contains(t));
            if (turret is null) return;
            manned.Add(turret);
            guard.SetOrder(new Order(prefab, turret, turret.GetComponent<Turret>()).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
        }
    }

    /// <summary>A threat within 150 m of the sub: the landing party goes out after it, each man at the nearest one.</summary>
    private void Sorties(float deltaTime)
    {
        sortieTimer -= deltaTime;
        if (sortieTimer > 0) return;
        sortieTimer = 3;
        var foes = Character.CharacterList.Where(c => !c.IsDead && !c.Removed && Mechanic.DistanceToHull(Sub, c.WorldPosition) < 15000
            && (c.IsHostile() || c.Submarine is { } s && EnemyKind(s) is not null && !c.IsOurCrew())).ToList();
        if (foes.Count == 0) return;
        var sent = 0;
        foreach (var c in Party)
        {
            if (c.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveCombat)) continue;
            // Only with a suit that holds the depth here: without one the water (and, deep down, the pressure) kills him.
            if (!HumanAIController.HasDivingSuit(c)) continue;
            var foe = foes.OrderBy(f => Vector2.DistanceSquared(f.WorldPosition, c.WorldPosition)).First();
            ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(c, foe, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
            sent++;
        }
        if (sent > 0) Say("sortie", foes[0].IsHuman ? Ustav.ContactName(foes[0]) : foes[0].DisplayName);
    }

    private void Hail(Submarine us)
    {
        if (hailed || Vector2.Distance(Sub.WorldPosition, us.WorldPosition) > 8000) return;
        hailed = true;
        Say("hail_legat", Ustav.CallSign(us), Name, Ustav.Code(Sub));
        OurCommander?.Report($"«{Name}», код {Ustav.Code(Sub)} подтверждаю. Проход разрешаю.", delay: 5,
            identifier: "ntcslogistics.rkkfpass".ToIdentifier(), minDurationBetweenSimilar: 30);
        Print($"РККФ: «{Name}» вышел на связь — {State}", Color.LightBlue);
    }
}

/// <summary>
/// RKKF men on practice aboard our sub, for this round only: the Komarik's soldiers (when we are on bad terms with the Coalition) take
/// our guns — we give them no orders; they talk about Marxism and class consciousness and sing — and its intern, an engineer or a medic,
/// works with our crew (the engineer with ours, the medic treats our people). If they die there are no consequences.
/// </summary>
internal static class Practice
{
    internal static readonly HashSet<Character> Soldiers = new();
    internal static readonly HashSet<Character> Interns = new();
    private static readonly Dictionary<Character, RkkfLanguage> languages = new();
    private static float talkTimer = 60;
    private static readonly Random random = new();

    internal static void Reset()
    {
        Soldiers.Clear();
        Interns.Clear();
        languages.Clear();
        talkTimer = 60;
        songs = null;
    }

    /// <summary>
    /// Songs of the player's own, from the mod's Rkkf/Songs folder (copied there from content/Rkkf/Songs by deploy.ps1): one .txt
    /// file per song, UTF-8, verses and choruses separated by an empty line. Each time the soldiers sing, the next part of a song.
    /// </summary>
    private static List<(string Title, string[] Parts)>? songs;
    private static readonly Dictionary<string, int> nextPart = new();

    private static List<(string Title, string[] Parts)> Songs()
    {
        if (songs is not null) return songs;
        songs = new();
        var dirs = new List<string> { Path.Combine("LocalMods", "NtcsLogistics", "Rkkf", "Songs") };
        var dll = typeof(Practice).Assembly.Location;
        if (!string.IsNullOrEmpty(dll)) dirs.Insert(0, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll)!, "..", "..", "Rkkf", "Songs")));
        foreach (var dir in dirs.Where(Directory.Exists))
        {
            foreach (var file in Directory.GetFiles(dir, "*.txt"))
            {
                try
                {
                    var text = File.ReadAllText(file, System.Text.Encoding.UTF8).Replace("\r", "");
                    var parts = System.Text.RegularExpressions.Regex.Split(text, @"\n\s*\n")
                        .Select(p => string.Join(" / ", p.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0)))
                        .Where(p => p.Length > 0).ToArray();
                    if (parts.Length > 0) songs.Add((Path.GetFileNameWithoutExtension(file), parts));
                }
                catch (Exception) { /* an unreadable file is skipped */ }
            }
            break;
        }
        return songs;
    }

    private static string? NextSongPart()
    {
        var list = Songs();
        if (list.Count == 0) return null;
        var (title, parts) = list[random.Next(list.Count)];
        var i = nextPart.GetValueOrDefault(title);
        nextPart[title] = (i + 1) % parts.Length;
        return $"♪ {parts[i]} ♪";
    }

    internal static void Join(Character c, bool soldier, RkkfLanguage lang, Submarine us)
    {
        (soldier ? Soldiers : Interns).Add(c);
        languages[c] = lang;
        if (c.AIController is HumanAIController ai) ai.ObjectiveManager.AddObjective(new EvacuateObjective(c, ai.ObjectiveManager, us));
    }

    /// <summary>The practising engineers, for our engineer's work.</summary>
    internal static IEnumerable<Character> Engineers => Interns.Where(c => !c.IsDead && !c.Removed && !c.IsIncapacitated && c.HasJob("engineer")
        && c.Submarine == Submarine.MainSub);

    internal static void Update(float deltaTime)
    {
        Soldiers.RemoveWhere(c => c.Removed);
        Interns.RemoveWhere(c => c.Removed);
        if (Submarine.MainSub is not { } us) return;
        var aboard = Soldiers.Where(c => !c.IsDead && !c.IsIncapacitated && c.Submarine == us).ToList();
        if (aboard.Count == 0) return;
        // Our guns: one soldier on each, the rest stand by.
        if (OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab))
        {
            var turrets = Item.ItemList.Where(i => i.Submarine == us && i.Condition > 0 && i.GetComponent<Turret>() is not null).ToList();
            var manned = Character.CharacterList.SelectMany(c => c.CurrentOrders ?? new List<Order>()).Where(o => o.Identifier == "operateweapons")
                .Select(o => o.TargetItemComponent?.Item).ToHashSet();
            foreach (var s in aboard.Where(s => s.CurrentOrders?.Any(o => o.Identifier == "operateweapons") != true))
            {
                var turret = turrets.FirstOrDefault(t => !manned.Contains(t));
                if (turret is null) break;
                manned.Add(turret);
                s.SetOrder(new Order(prefab, turret, turret.GetComponent<Turret>()).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                    isNewOrder: true, speak: false, force: true);
            }
        }
        // Talk: now and then one of them speaks of Marxism, or they sing.
        talkTimer -= deltaTime;
        if (talkTimer > 0) return;
        talkTimer = 75 + random.Next(60);
        var speaker = aboard[random.Next(aboard.Count)];
        var lang = languages.GetValueOrDefault(speaker, RkkfLanguage.Russian);
        var roll = random.Next(6);
        var key = roll switch { 0 => "song_internationale", 1 => "song_forward", _ => $"marx_{random.Next(4) + 1}" };
        // The player's own songs, when there are any, instead of the mod's two lines.
        var line = key == "song_forward" && NextSongPart() is { } part ? part : RkkfLang.T(lang, key);
        speaker.Speak($"{RkkfVisit.Rank(speaker)} {speaker.Name}: {line}",
            identifier: $"ntcslogistics.practice.{line.GetHashCode()}".ToIdentifier(), minDurationBetweenSimilar: 120);
    }
}


/// <summary>At war: over to our sub (through its hatches), then shoots our crew, nearest first.</summary>
internal sealed class BoardObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics board".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    private readonly Submarine target;
    private AIObjectiveGoTo? go;
    private AIObjectiveCombat? combat;

    internal BoardObjective(Character character, AIObjectiveManager manager, Submarine target)
        : base(character, manager, priorityModifier: 1) => this.target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 86;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        var foe = Character.CharacterList.Where(c => c.IsOurCrew() && c.IsHuman && !c.IsDead && c.Submarine == target)
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (foe is null) { IsCompleted = true; return; }
        if (character.Submarine != target)
        {
            var hull = Hull.HullList.Where(h => h.Submarine == target)
                .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault();
            if (hull is null) { Abandon = true; return; }
            TryAddSubObjective(ref go,
                constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager, getDivingGearIfNeeded: true) { AllowGoingOutside = true, CloseEnough = 100 },
                onCompleted: () => RemoveSubObjective(ref go),
                onAbandon: () => { RemoveSubObjective(ref go); Abandon = true; });
            return;
        }
        TryAddSubObjective(ref combat,
            constructor: () => new AIObjectiveCombat(character, foe, AIObjectiveCombat.CombatMode.Offensive, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref combat),
            onAbandon: () => RemoveSubObjective(ref combat));
    }

    public override void Reset()
    {
        base.Reset();
        go = null;
        combat = null;
    }
}

/// <summary>
/// At war: makes for our reactor, stuffs it with fuel rods, turns automatic temperature control off and the fission rate to full,
/// turbine to nothing — a meltdown unless our engineers get there in time. Then fights on.
/// </summary>
internal sealed class SabotageObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics sabotage".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;

    private readonly Submarine target;
    private AIObjectiveGoTo? go;
    private bool done;

    internal SabotageObjective(Character character, AIObjectiveManager manager, Submarine target)
        : base(character, manager, priorityModifier: 1) => this.target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 87;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        var reactorItem = Item.ItemList.FirstOrDefault(i => i.Submarine == target && i.GetComponent<Reactor>() is not null);
        if (reactorItem?.GetComponent<Reactor>() is not { } reactor) { Done(); return; }
        if (Vector2.Distance(character.WorldPosition, reactorItem.WorldPosition) > 150)
        {
            TryAddSubObjective(ref go,
                constructor: () => new AIObjectiveGoTo(reactorItem, character, objectiveManager, getDivingGearIfNeeded: true) { AllowGoingOutside = true, CloseEnough = 100 },
                onCompleted: () => RemoveSubObjective(ref go),
                onAbandon: () => { RemoveSubObjective(ref go); Done(); });
            return;
        }
        if (!done)
        {
            done = true;
            if (reactorItem.OwnInventory is { } fuelSlots && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rod))
                for (var n = 0; n < 4; n++) Entity.Spawner?.AddItemToSpawnQueue(rod, fuelSlots, spawnIfInventoryFull: false);
            reactor.AutoTemp = false;
            reactor.PowerOn = true;
            reactor.TargetFissionRate = 100;
            reactor.TargetTurbineOutput = 0;
#if SERVER
            reactorItem.CreateServerEvent(reactor);
#endif
            Rkkf.Log($"РККФ: диверсант {character.Name} перегрузил наш реактор стержнями — автоматика выключена, деление на максимум!", Color.Red);
        }
        Done();
    }

    /// <summary>The job is done (or impossible): fights on like the other boarders.</summary>
    private void Done()
    {
        IsCompleted = true;
        objectiveManager.AddObjective(new BoardObjective(character, objectiveManager, target));
    }

    public override void Reset()
    {
        base.Reset();
        go = null;
    }
}
