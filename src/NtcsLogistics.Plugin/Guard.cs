using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The security officers' service, beyond the guns (<see cref="Security"/>):
/// <list type="bullet">
/// <item>Three minutes before undocking they fall in: in the security room (a room with «СБ», «security» or «guard» in its name and
/// the most periscopes; else the room with the most periscopes — the Legat's «Орудийный СБ»), in one line, one behind the other,
/// all facing the same way, until the sub casts off (or a monster comes).</item>
/// <item>On duty they walk about with a gun in their hands — an assault rifle, else a submachine gun, else any firearm — not with a
/// baton. The batons go into a cabinet: an arrest is made with the stun gun's darts (the game's arrest picks the stunner they carry),
/// and the darts are topped up from the sub's stock.</item>
/// <item>A monster close: officers drop the escort and the nest for the guns; those left without a turret repair the turrets'
/// supercapacitors (their charge is what the coilguns and railguns fire).</item>
/// </list>
/// </summary>
internal static class Guard
{
    private const string Job = "securityofficer";
    internal const float FormationFrom = 170;
    private const float BattleRange = 5000;

    private static readonly Identifier[] Guns = new[] { "assaultrifle", "smg", "machinepistol", "rifle", "autoshotgun", "shotgun", "revolver" }
        .Select(s => s.ToIdentifier()).ToArray();
    private static readonly Identifier Baton = "stunbaton".ToIdentifier();
    private static readonly Identifier StunGun = "stungun".ToIdentifier();
    private static readonly string[] Darts = ["stungundart", "stungundartfulgurium"];

    private static float timer;
    private static bool formationCalled;

    internal static void Reset()
    {
        formationCalled = false;
        timer = 0;
        foreach (var i in ignored) if (!i.Removed) i.OrderedToBeIgnored = false;
        ignored.Clear();
        nuked.Clear();
        dryFor.Clear();
        cleaned = null;
        capTried.Clear();
        armed.Clear();
        OfficerArms.Reset();
    }

    // ---- torpedoes ----

    private static readonly HashSet<Item> ignored = new();
    /// <summary>Torpedoes and swarm rockets fly only at what is this far from the hull (30 m; a torpedo's blast is 7.5 m), and up to <see cref="FarReach"/>.</summary>
    internal const float FarFrom = 3000;
    internal const float FarReach = 9500;

    /// <summary>
    /// The torpedo tube is for something big and not at the hull. A gunner fired two high-explosive torpedoes at crawlers and an ice
    /// spire right by the Legat (16:03): the blast holed the big ballast, the sub filled, sank onto the rocks, and 19 died of the
    /// pressure. Bots fire the tube and the swarm launcher only at what is 30–95 m from the hull, on the Legat too (<see cref="FarFire"/>); and they never load a nuclear, supernuke or singularity torpedo — that is for a human hand.
    /// </summary>
    internal static bool Explosive(Item turret) => turret.Prefab.Identifier.Value is var id
        && (id.Contains("torpedo") || id.Contains("swarm") || id.Contains("depthcharge") || id.Contains("missile") || id.Contains("rocket"));

    private static Submarine? cleaned;

    /// <summary>
    /// «Ignored by bots» marks that came in with the submarine's own file. The Legat had been saved while the mod's marks stood: its
    /// swarm launcher, torpedo tube, both their periscopes, the deconstructor and an airlock hatch were closed to bots for good in every
    /// round since, and whatever opened the tubes took off only marks of its own (25 Dec). Cleared once a round, before the mod sets its
    /// own marks; in a campaign only from the guns and their periscopes, machines and hatches (a player's order to ignore a thing stays).
    /// </summary>
    private static void ClearStale(Submarine sub, Action<string, Color?> print)
    {
        if (cleaned == sub) return;
        cleaned = sub;
        var campaign = GameMain.GameSession?.Campaign is not null;
        var controls = SubCache.GetTurrets(sub).SelectMany(t => t.Item.GetConnectedComponents<Controller>()).Select(c => c.Item).ToHashSet();
        var stale = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.OrderedToBeIgnored && !ignored.Contains(i)
            && !Blasts.Nuclear(i.Prefab) && !(i.GetComponent<Door>() is { } d && (Airlocks.Holds(d) || Brig.IsDisposal(d)))
            && (!campaign || controls.Contains(i) || i.GetComponent<Turret>() is not null || i.GetComponent<Door>() is not null
                || i.GetComponent<Deconstructor>() is not null || i.GetComponent<Fabricator>() is not null)).ToList();
        if (stale.Count == 0) return;
        foreach (var i in stale) i.OrderedToBeIgnored = false;
        print($"лодка: сняты старые метки «ботам не трогать», сохранённые в файле подлодки — {string.Join(", ", stale.Select(i => i.Name).Distinct().Take(10))} ({stale.Count} шт.)", Color.LightGreen);
    }

    private static void Torpedoes(Submarine sub, Action<string, Color?> print)
    {
        ClearStale(sub, print);
        foreach (var t in Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && !i.OrderedToBeIgnored
                     && i.Prefab.Identifier.Value is "torpedo_nuclear" or "torpedo_supernuke" or "torpedo_singularity" or "nucleardepthcharge" or "40mmnuke" or "nuclearshell" or "nuclearshellcheap"))
        {
            if (RailNuke.On && RailNuke.Shell(t.Prefab)) continue;
            t.OrderedToBeIgnored = true;
            ignored.Add(t);
        }
        if (RailNuke.On)
            foreach (var t in ignored.Where(i => !i.Removed && RailNuke.Shell(i.Prefab)).ToList()) { ignored.Remove(t); t.OrderedToBeIgnored = false; }
        // Every gun that bursts: torpedo tubes, the swarm launcher (its rockets tore into the Legat by the hull at 16:30 and 11 died of
        // the pressure), depth-charge tubes.
        // Turrets and hostiles from the shared cache (tester's fix).
        var tubes = new List<Item>();
        var depth = new List<Item>();
        var turrets = SubCache.GetTurrets(sub);
        for (int i = 0; i < turrets.Count; i++)
        {
            var item = turrets[i].Item;
            if (item.Removed || !Explosive(item)) continue;
            if (FarFire.Far(item))
            {
                tubes.Add(item);
                // The game lets a gunner fire at 35 m from the gun at most, which is by the hull here.
                if (turrets[i].Turret.AIRange < FarReach) turrets[i].Turret.AIRange = FarReach;
            }
            else depth.Add(item);
        }
        RailNuke.Update(sub, Security.Bots(), print);
        NukeTurrets(turrets, print);
        // Every other gun with nothing to fire: a gunner stood at the empty railgun of the Legat for an hour on 30 Dec, «заряжаю» and «не удалось» twice a minute.
        // Judged by the gun itself, after a minute of it: what lies in somebody's pocket or behind a locked door loads nothing.
        foreach (var (item, turret) in turrets)
        {
            if (item.Removed || depth.Contains(item)) continue;
            var dry = Ammo.Dry(item, turret);
            if (!dry) dryFor.Remove(item);
            else dryFor[item] = dryFor.GetValueOrDefault(item) + 3;
            if (!tubes.Contains(item)) Close(item, dryFor.GetValueOrDefault(item) > 60);
        }
        if (tubes.Count + depth.Count == 0) return;
        // Depth-charge tubes are never a gunner's: DepthCharges drops them. Torpedoes and the swarm launcher always have their man: with the
        // tubes closed whenever anything was within 50 m he was called off to other guns, and in ten minutes they were open for 37 s, not one
        // shot. Whether to fire is decided at every shot (FarFire).
        foreach (var tube in depth) Close(tube, true);
        // Nothing the bots may load it with: closed till there is. The gunner stood there the whole voyage, «заряжаю» and «не удалось» every 20 s.
        foreach (var tube in tubes) Close(tube, dryFor.GetValueOrDefault(tube) > 60 || Ammo.NothingFor(tube, sub));
    }

    private static void Close(Item tube, bool close)
    {
        if (!close && nuked.Contains(tube)) return;
        foreach (var item in tube.GetConnectedComponents<Controller>(recursive: true).Select(c => c.Item).Prepend(tube))
        {
            if (!close) { if (ignored.Remove(item)) item.OrderedToBeIgnored = false; }
            else if (!item.OrderedToBeIgnored) { item.OrderedToBeIgnored = true; ignored.Add(item); }
        }
    }

    private static readonly HashSet<Item> nuked = new();
    /// <summary>For how many seconds a gun has had nothing in its loaders.</summary>
    private static readonly Dictionary<Item, float> dryFor = new();
    private static readonly Dictionary<(ushort, ushort), double> capTried = new();

    /// <summary>
    /// A gun whose next shot is nuclear is not for bots, whatever the target. Round 6 (02:54:47): a security bot at the railgun
    /// fired a nuclear shell at the cyber-raptors 30 m off — explosion, radiation and EMP through fifteen of our people, the hull
    /// opened, and 25 s later twelve died of the pressure at once. The nuclear shells on the racks were already ignored; the ones
    /// in the loader still fired. Now the gun and its controls are ignored while a nuclear round is next in line (security leaves
    /// that post), and given back when it is not.
    /// </summary>
    private static void NukeTurrets(List<(Item Item, Turret Turret)> turrets, Action<string, Color?> print)
    {
        for (int i = 0; i < turrets.Count; i++)
        {
            var (item, turret) = turrets[i];
            if (item.Removed) continue;
            bool nuke;
            try { nuke = turret.GetLoadedProjectiles().Any(p => Blasts.Nuclear(p.Item.Prefab)); }
            catch { nuke = false; }
            var loaded = nuke;
            // Under the plan «Бездна» the railgun may fire them (RailNuke watches at what).
            if (nuke && RailNuke.On && turret.GetLoadedProjectiles().All(p => !Blasts.Nuclear(p.Item.Prefab) || RailNuke.Shell(p.Item.Prefab))) nuke = false;
            var controls = item.GetConnectedComponents<Controller>(recursive: true).Select(c => c.Item).Prepend(item).ToList();
            if (nuke)
            {
                if (!nuked.Add(item)) continue;
                foreach (var c in controls) if (!c.OrderedToBeIgnored) { c.OrderedToBeIgnored = true; ignored.Add(c); }
                foreach (var bot in Security.Bots())
                    if (bot.SelectedItem is { } at && controls.Contains(at)) bot.SelectedItem = null;
                print($"СБ: «{item.Name}» заряжен ядерным снарядом — ботам за него нельзя", Color.Orange);
            }
            else if (nuked.Remove(item) && !(Explosive(item) && !FarFire.Far(item)))
            {
                foreach (var c in controls) if (ignored.Remove(c)) c.OrderedToBeIgnored = false;
                print(loaded ? $"СБ: «{item.Name}» заряжен ядерным — при плане «Бездна» можно" : $"СБ: «{item.Name}» — ядерного снаряда в очереди нет, орудие снова у ботов", null);
            }
        }
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is not { } sub) return;
        Torpedoes(sub, print);
        var bots = Security.Bots();
        if (bots.Count == 0) return;
        var range = BattleRange + sub.Borders.Width / 2f;
        var rangeSq = range * range;
        var monsters = false;
        var hostiles = SubCache.GetHostiles();
        for (int i = 0; i < hostiles.Count; i++)
        {
            var c = hostiles[i];
            if (!c.IsHuman && Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition) < rangeSq) { monsters = true; break; }
        }
        InBattle = monsters;
        MissionKit.SpareTanks(print);
        MissionKit.TopUp(print);
        Formation(bots, sub, monsters, print);
        if (monsters) Battle(bots, sub, print);
        foreach (var bot in bots)
        {
            OfficerArms.Issue(bot, sub, print);
            Arm(bot);
        }
    }

    // ---- the line-up before undocking ----

    private static void Formation(List<Character> bots, Submarine sub, bool monsters, Action<string, Color?> print)
    {
        var left = Captain.SecondsToDepart;
        var due = left is { } l && l <= FormationFrom && l > 0 && !monsters;
        if (!due)
        {
            if (left is null) formationCalled = false;
            foreach (var bot in bots) Drop<FormationObjective>(bot);
            return;
        }
        if (FormationRoom(sub) is not { } room) return;
        // Those still at the crew meeting (five minutes before undocking) join the line when it is over.
        var line = bots.Where(b => b.Submarine == sub && !Engaged(b) && !AtMeeting(b) && !(b.CurrentOrders ?? []).Any(o => o.Identifier != "dismissed" && o.OrderGiver is not null))
            .OrderByDescending(b => Ranks.Of(b)).ThenBy(b => b.ID).ToList();
        for (var n = 0; n < line.Count; n++)
        {
            if (line[n].AIController is not HumanAIController ai) continue;
            var x = Slot(room, n, line.Count);
            if (ai.ObjectiveManager.Objectives.OfType<FormationObjective>().FirstOrDefault() is { } f) { f.X = x; continue; }
            ai.ObjectiveManager.AddObjective(new FormationObjective(line[n], ai.ObjectiveManager, room, x));
        }
        if (!formationCalled && line.Count > 0)
        {
            formationCalled = true;
            var head = line[0];
            head.Report($"СБ — построение! «{room.DisplayName}», в одну шеренгу, до отстыковки {(int)(left!.Value / 60) + 1} мин.", Channel.Guard,
                identifier: "ntcslogistics.formation".ToIdentifier(), minDurationBetweenSimilar: 120);
            print($"СБ: построение в «{room.DisplayName}» — {line.Count} чел. (до отстыковки {(int)left.Value} с)", Color.LightBlue);
        }
    }

    /// <summary>Busy with something that must not be dropped for the line-up: an arrest, a rescue, a disarming, a confiscation.</summary>
    private static bool Engaged(Character b) => b.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Any(o =>
        o is CasualtyObjective or ConfiscateObjective or RescueObjective or DisarmObjective or DrunkArrestObjective or ReloadObjective or AIObjectiveCombat);

    private static bool AtMeeting(Character b) => b.AIController is HumanAIController ai
        && ai.ObjectiveManager.Objectives.Any(o => o is GatherObjective g && !g.IsCompleted && !g.Abandon);

    internal static Hull? FormationRoom(Submarine sub)
    {
        var scopes = Item.ItemList.Where(i => i.Submarine == sub && i.CurrentHull is not null && i.Prefab.Identifier.Value == "periscope")
            .GroupBy(i => i.CurrentHull!).ToDictionary(g => g.Key, g => g.Count());
        bool Guardish(Hull h)
        {
            var n = (h.RoomName ?? "").ToLowerInvariant();
            return (n.Contains("сб") && !n.Contains("арсенал")) || n.Contains("security") || n.Contains("guard");
        }
        var hulls = SubCache.GetHulls(sub);
        return hulls.Where(Guardish).OrderByDescending(h => scopes.GetValueOrDefault(h)).ThenByDescending(h => h.Rect.Width).FirstOrDefault(h => scopes.GetValueOrDefault(h) > 0)
               ?? hulls.Where(h => scopes.GetValueOrDefault(h) > 0).OrderByDescending(h => scopes[h]).FirstOrDefault()
               ?? hulls.Where(Guardish).OrderByDescending(h => h.Rect.Width).FirstOrDefault();
    }

    /// <summary>The n-th place of the line: evenly along the floor, 70 units apart where there is room.</summary>
    private static float Slot(Hull room, int n, int count)
    {
        var left = room.WorldRect.X + 60f;
        var width = Math.Max(0, room.WorldRect.Width - 120f);
        var step = count > 1 ? Math.Min(70f, width / (count - 1)) : 0;
        var start = left + (width - step * (count - 1)) / 2;
        return start + step * n;
    }

    private static void Drop<T>(Character bot) where T : AIObjective
    {
        if (bot.AIController is HumanAIController ai) ai.ObjectiveManager.Objectives.RemoveAll(o => o is T);
    }

    // ---- the fight with a monster ----

    /// <summary>Monsters in battle range at the last look.</summary>
    internal static bool InBattle { get; private set; }

    private static void Battle(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        // The guns first: the escort and the nest wait (a rescue, an arrest and a disarming do not).
        foreach (var bot in bots)
        {
            if (bot.AIController is not HumanAIController ai) continue;
            if (ai.ObjectiveManager.Objectives.RemoveAll(o => o is NestObjective
                    // Already in the water beside a man at work: he stays with him, his gun is needed there.
                    || o is EscortObjective e && !(bot.Submarine is null && e.Target.Submarine is null && SecurityTeam.Of(bot) is SbRole.Guard or SbRole.All)) > 0)
                print($"СБ: {bot.Name} — тварь рядом, к орудиям", Color.Orange);
        }
        // Those without a turret post: the supercapacitors that feed the turrets, the most damaged first.
        var gunners = bots.Where(b => b.CurrentOrders?.Any(o => o.Identifier == "operateweapons") == true).ToHashSet();
        var repairing = bots.Where(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is AIObjectiveRepairItem))
            .SelectMany(b => ((HumanAIController)b.AIController).ObjectiveManager.Objectives.OfType<AIObjectiveRepairItem>().Select(r => r.Item)).ToHashSet();
        var caps = Item.ItemList.Where(i => i.Submarine == sub && !i.Removed && i.Prefab.Identifier.Value.Contains("supercapacitor")
                && i.GetComponent<PowerContainer>() is not null && i.Repairables.Any(r => r.IsBelowRepairThreshold) && !repairing.Contains(i))
            .OrderBy(i => i.ConditionPercentage).ToList();
        // Only the guard (or anyone off the guns where there is no guard) — not the hydrophone operator at his sonar.
        foreach (var bot in bots.Where(b => !gunners.Contains(b) && !Engaged(b) && SecurityTeam.Of(b) != SbRole.Hydro
                     && (SecurityTeam.Of(b) is SbRole.Guard or SbRole.All || !SecurityTeam.HasGuard())))
        {
            if (caps.Count == 0) break;
            if (bot.AIController is not HumanAIController ai || ai.ObjectiveManager.Objectives.Any(o => o is AIObjectiveRepairItem)) continue;
            // One he was sent to and dropped at once (under water, no way there) is not given to him again for 25 s: the same order went out
            // every 3 s for a minute, and in all that time he loaded nothing and mended nothing else.
            var cap = caps.Where(c => !(capTried.TryGetValue((bot.ID, c.ID), out var at) && Timing.TotalTime - at < 25))
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, bot.WorldPosition)).FirstOrDefault();
            if (cap is null) continue;
            capTried[(bot.ID, cap.ID)] = Timing.TotalTime;
            caps.Remove(cap);
            ai.ObjectiveManager.AddObjective(new AIObjectiveRepairItem(bot, cap, ai.ObjectiveManager, priorityModifier: 1, isPriority: true));
            bot.Report($"Чиню конденсатор у {cap.CurrentHull?.DisplayName ?? "орудий"} — {(int)cap.ConditionPercentage}%.", Channel.Guard,
                identifier: $"ntcslogistics.capfix.{cap.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            print($"СБ: {bot.Name} чинит суперконденсатор ({(int)cap.ConditionPercentage}%) — тварь рядом, турели без питания не стреляют", Color.Orange);
        }
    }

    // ---- arms ----

    /// <summary>
    /// A gun in his hands while he walks his rounds (not while he works a turret, fights or carries someone); the baton away into a
    /// cabinet; the stun gun loaded.
    /// </summary>
    private static void Arm(Character bot)
    {
        if (bot.Inventory is not { } inv || bot.SelectedCharacter is not null || bot.SelectedItem is not null) return;
        if (bot.AIController is HumanAIController ai && ai.ObjectiveManager.CurrentObjective is AIObjectiveCombat or AIObjectiveRepairItem) return;
        foreach (var baton in inv.FindAllItems(i => i.Prefab.Identifier == Baton, recursive: true).ToList()) Stow(bot, baton);
        LoadStunGun(bot, inv);
        // The harpoon gun or the stun gun left in his hands after a fight: back into the pocket, the service weapon out.
        if (!Engaged(bot))
            foreach (var idle in bot.HeldItems.Where(i => i.Prefab.Identifier == StunGun || i.Prefab.Identifier == "harpoongun").ToList())
                inv.TryPutItem(idle, bot, CharacterInventory.AnySlot);
        if (bot.HeldItems.Any(i => i.GetComponent<RangedWeapon>() is not null && !i.HasTag(Tags.StunnerItem))) return;
        if (bot.HeldItems.Any()) return;   // a tool in his hands: he is working
        var gun = Guns.Select(id => inv.FindItem(i => i.Prefab.Identifier == id, recursive: true)).FirstOrDefault(i => i is not null);
        if (gun is null) return;
        // Put away again the moment he took it (his task keeps the hands free): not every three seconds, 1200 times a voyage.
        var now = Timing.TotalTime;
        if (armed.TryGetValue(bot.ID, out var at) && now - at is >= 0 and < 30) return;
        armed[bot.ID] = now;
        if (!inv.TryPutItem(gun, bot, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }))
            inv.TryPutItem(gun, bot, new List<InvSlotType> { InvSlotType.RightHand });
    }

    private static readonly HashSet<ushort> stowed = new();
    private static readonly Dictionary<ushort, double> armed = new();

    /// <summary>Into a cabinet in his room or the nearest one aboard; with none, it stays with him.</summary>
    internal static void Stow(Character bot, Item baton)
    {
        var cabinet = Item.ItemList.Where(i => !i.Removed && i.Submarine == bot.Submarine && i.GetComponent<ItemContainer>() is { } c && c.Inventory.CanBePut(baton)
                && i.GetRootInventoryOwner() is not Character && i.ParentInventory is null && i.GetComponent<Pickable>() is null)
            .OrderBy(i => i.CurrentHull == bot.CurrentHull ? 0 : 1).ThenBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition)).FirstOrDefault();
        if (cabinet?.OwnInventory is not { } into || !into.TryPutItem(baton, bot)) return;
        if (baton.Prefab.Identifier == Baton && stowed.Add(bot.ID)) Rkkf.Log($"СБ: {bot.Name} убрал дубинку в «{cabinet.Name}» — на службе с автоматом, задержание шокером", null);
    }

    /// <summary>The stun gun with a dart in it, and two spare: from the sub's stock (the Legat's arsenal), else out of the quartermaster's pocket.</summary>
    private static void LoadStunGun(Character bot, CharacterInventory inv)
    {
        if (inv.FindItem(i => i.Prefab.Identifier == StunGun, recursive: true) is not { OwnInventory: { } mag } gun) return;
        var spare = inv.FindAllItems(i => Darts.Contains(i.Prefab.Identifier.Value) && i.ParentInventory != mag, recursive: true).Count;
        if (mag.AllItems.Any() && spare >= 2) return;
        var stock = Item.ItemList.Where(i => !i.Removed && Darts.Contains(i.Prefab.Identifier.Value) && i.Submarine == bot.Submarine
            && i.GetRootInventoryOwner() is not Character).Take(3).ToList();
        foreach (var dart in stock)
        {
            if (!mag.AllItems.Any()) { mag.TryPutItem(dart, bot); continue; }
            if (spare++ >= 2) break;
            inv.TryPutItem(dart, bot, [InvSlotType.Any]);
        }
        if (!mag.AllItems.Any() && stock.Count == 0 && ItemPrefab.Prefabs.TryGet("stungundart".ToIdentifier(), out var prefab))
            Entity.Spawner?.AddItemToSpawnQueue(prefab, mag);
    }
}

/// <summary>His place in the line: to the room, then along the floor to his spot, and he stands there facing the bow.</summary>
internal sealed class FormationObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics formation".ToIdentifier();
    private readonly Hull room;
    internal float X;
    private AIObjectiveGoTo? walk;

    internal FormationObjective(Character character, AIObjectiveManager manager, Hull room, float x) : base(character, manager, priorityModifier: 1)
    {
        this.room = room;
        X = x;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 65;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (character.CurrentHull != room)
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(room, character, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        var dx = X - character.WorldPosition.X;
        if (Math.Abs(dx) > 18)
        {
            character.AIController.SteeringManager.SteeringManual(deltaTime, new Vector2(Math.Sign(dx), 0));
            return;
        }
        character.AIController.SteeringManager.Reset();
        character.AnimController.TargetDir = Direction.Right;
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
