using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The Church of Husk on the «Квизах»: sails the main passage from the start of the level to its end and is gone there. Silent all the
/// way — no hail, no distress call when it sinks, nothing of it on our radio or in the console (only in the log file).
/// Robes from the game's own cultists, syringe guns loaded with calyx extract. Neutral while our standing with the Church is not bad
/// (above <see cref="BadStanding"/>) and we have not attacked them; else hostile: with bad standing once we come within 60 m.
/// Its own enemies — clowns, the Coalition, the RKKF, pirates, monsters other than husks — it fights on the way, without turning off
/// its course: the turret at their subs, syringe guns at their people nearby (never aboard our sub while it is neutral to us).
/// </summary>
internal sealed class CultVisit : RkkfVisit
{
    internal static readonly Identifier Tag = "ntcscult".ToIdentifier();
    internal const string Church = "huskcult";
    /// <summary>The game starts the Church at −5: a new campaign is neutral.</summary>
    private const float BadStanding = -20;
    private static readonly string[] Foes = ["clowns", "coalition", "rkkf"];

    private static readonly Dictionary<Structure, Structure.OnHealthChangedHandler> watchedWalls = new();
    private static CultVisit? current;

    private bool war, boarding;
    private double started, nextLook;
    private readonly HashSet<(ushort, ushort)> fights = new();
    private Submarine? enemy;

    internal CultVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    protected override bool Rkkfish => false;
    internal override bool Silent => true;
    internal override string Faction => Church;
    internal override string Who => $"подлодка Церкви Хаска «{Name}»";
    internal override string State => war ? "враждебны" : "идут через уровень молча";
    internal override bool HoldsUs => false;

    /// <summary>Husks are holy: not a target.</summary>
    protected override bool Threat(Character c) => !c.IsHusk && !c.SpeciesName.Value.Contains("husk", StringComparison.OrdinalIgnoreCase);

    protected override bool Place()
    {
        if (Submarine.MainSub is null) return false;
        var start = Rkkf.StartPoint();
        Sub.SetPosition(start);
        current = this;
        started = Timing.TotalTime;
        CrewOrdersOff();
        foreach (var c in Crew) ArmSyringe(c);
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == Sub && !w.Removed && !watchedWalls.ContainsKey(w)).ToList())
        {
            Structure.OnHealthChangedHandler handler = (attacker, damage) =>
            {
                if (damage > 0 && attacker is not null && attacker.IsOurCrew() && current?.Sub == wall.Submarine) current.Provoke($"обстрел ({attacker.Name})");
            };
            watchedWalls[wall] = handler;
            wall.OnHealthChanged += handler;
        }
        Travel(Rkkf.Road(start, Rkkf.OnPath(Rkkf.EndOfLevel())));
        return true;
    }

    /// <summary>Takes the fire handlers off its walls (round end and unload; called with the patrol's).</summary>
    internal static void ClearWalls()
    {
        foreach (var (wall, handler) in watchedWalls)
        {
            try { wall.OnHealthChanged -= handler; }
            catch { /* closing */ }
        }
        watchedWalls.Clear();
        current = null;
    }

    /// <summary>
    /// A syringe gun loaded with calyx extract, and eight more. The game gives that gun no combat priority, so its bots never shoot it at
    /// anyone: it is set on these guns.
    /// </summary>
    private static void ArmSyringe(Character c)
    {
        if (c.IsDead || c.Inventory is null || c.Inventory.FindItemByIdentifier("syringegun".ToIdentifier(), recursive: true) is not null) return;
        if (!ItemPrefab.Prefabs.TryGet("syringegun".ToIdentifier(), out var gun) || !ItemPrefab.Prefabs.TryGet("huskeggs".ToIdentifier(), out var extract)) return;
        Entity.Spawner?.AddItemToSpawnQueue(gun, c.Inventory, onSpawned: item =>
        {
            if (item.GetComponent<RangedWeapon>() is { } weapon)
                HarmonyLib.AccessTools.PropertySetter(typeof(ItemComponent), nameof(ItemComponent.CombatPriority))?.Invoke(weapon, [80f]);
            for (var i = 0; i < 4; i++) Entity.Spawner?.AddItemToSpawnQueue(extract, item.OwnInventory);
        });
        for (var i = 0; i < 8; i++) Entity.Spawner?.AddItemToSpawnQueue(extract, c.Inventory);
    }

    protected override void OnCrewHurt(Character attacker, Character victim)
    {
        if (!victim.IsDead) Provoke($"нападение на {victim.Name} ({attacker.Name})");
    }

    private void Provoke(string why)
    {
        if (war || Done) return;
        war = true;
        TurnHostile();
        Print($"культисты «{Name}» стали враждебны — {why}", null);
    }

    private static bool OnBadTerms =>
        GameMain.GameSession?.Campaign?.GetFaction(Church.ToIdentifier())?.Reputation.Value is { } r && r <= BadStanding;

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { Done = true; return; }   // no beacon, no word: it lies where it sank
        var distance = Mechanic.DistanceToHull(us, Sub.WorldPosition);
        if (!war && distance < 6000 && OnBadTerms) Provoke("плохие отношения с Церковью Хаска");
        if (war)
        {
            // The turret and the helm by the commander's ship orders; once near, the others come aboard.
            if (!boarding && distance < 8000) { boarding = true; War(us); }
            return;
        }
        CrewOrdersOff();
        ArmTurrets();
        FightFoes();
        var arrived = Travel();
        var end = Rkkf.OnPath(Rkkf.EndOfLevel());
        var forward = Rkkf.EndOfLevel().X - Rkkf.StartOfLevel().X;
        if (Vector2.Distance(Sub.WorldPosition, end) < 4000 || forward * (Sub.WorldPosition.X - end.X) > 0)
        {
            // The end of the level: gone, in sight or not — but never with one of ours aboard.
            if (Character.CharacterList.Any(c => c.IsOurCrew() && !c.Removed && c.Submarine == Sub)) { HoldAt(Sub.WorldPosition); return; }
            Print($"культисты «{Name}» прошли уровень и исчезли", null);
            Hide();
        }
        else if (arrived || Timing.TotalTime - started > 1800) Depart();   // stuck on the way
    }

    private void FightFoes()
    {
        if (Timing.TotalTime >= nextLook)
        {
            nextLook = Timing.TotalTime + 1.5;
            enemy = Submarine.Loaded.Where(s => s != Sub && FoeSub(s) && Vector2.Distance(s.WorldPosition, Sub.WorldPosition) < 8000)
                .OrderBy(s => Vector2.DistanceSquared(s.WorldPosition, Sub.WorldPosition)).FirstOrDefault();
            var foes = Character.CharacterList.Where(v => v.IsHuman && !v.IsDead && !v.IsIncapacitated && !v.IsOurCrew() && !Crew.Contains(v)
                && v.Submarine != Submarine.MainSub && Hated(v)).ToList();
            foreach (var foe in foes)
                foreach (var c in Crew.Where(c => !c.IsDead && !c.IsIncapacitated && Vector2.Distance(c.WorldPosition, foe.WorldPosition) < 1500 && c.CanSeeTarget(foe)))
                {
                    if (c.AIController is not HumanAIController ai || !fights.Add((c.ID, foe.ID))) continue;
                    ai.ObjectiveManager.AddObjective(new AIObjectiveCombat(c, foe, AIObjectiveCombat.CombatMode.Offensive, ai.ObjectiveManager));
                    Print($"культисты: {c.Name} стреляет по {foe.Name} ({Executions.FactionOf(foe) ?? "пират"})", null);
                }
        }
        if (enemy is { Removed: false }) Gunnery(enemy);
    }

    private static bool Hated(Character c) => Executions.FactionOf(c) is { } f && Foes.Contains(f)
        || c.TeamID is CharacterTeamType.Team2 or CharacterTeamType.None && !c.IsHusk;

    private static bool FoeSub(Submarine s) => !s.Removed && s != Submarine.MainSub
        && s.Info is { Type: not (SubmarineType.Outpost or SubmarineType.OutpostModule or SubmarineType.Wreck or SubmarineType.BeaconStation or SubmarineType.Ruin) }
        && !Rkkf.Hidden(s) && !Submarine.MainSub!.DockedTo.Contains(s)
        && Character.CharacterList.Any(c => c.Submarine == s && c.IsHuman && !c.IsDead && !c.IsOurCrew() && Hated(c));

    // ---------------------------------------------------------------- silence

    private static bool HisSub(Character c) =>
        GameMain.GameSession?.Missions.Any(m => m is SubmarineEncounterMission e && e.Prefab.Tags.Contains(Tag) && e.MissionSub is { } s && s == c.Submarine) == true;

    /// <summary>They say nothing, not even the game's own lines (its SOS of a sub under attack, bots' reports by radio), hidden or out.</summary>
    internal static bool Mute(Character c) => !c.IsOurCrew() && (current is { } v && v.Crew.Contains(c) || HisSub(c));
}
