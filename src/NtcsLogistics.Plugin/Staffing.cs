using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A full crew of bots, always: a few seconds into each round, every profession of the roster short of bots (players do not count — the
/// bots are there whoever plays) gets a new bot
/// of ours, at its own spawn point, with its job's gear and ID card — whatever the server's bot count says. The roster: one captain,
/// engineer, medic and assistant, two mechanics and two security officers. They join the campaign crew and stay.
/// </summary>
internal static class Staffing
{
    private static readonly (string Job, int Count)[] Basic =
        [("captain", 1), ("engineer", 1), ("mechanic", 2), ("securityofficer", 2), ("medicaldoctor", 1), ("assistant", 1)];

    /// <summary>
    /// The Legat's complement, counted from the sub itself. Security by the guns: five periscopes in «Орудийный СБ» (two coilguns,
    /// railgun, chaingun, pulse laser), the depth charges at «Бомбосброс СБ», the coilgun over «Концлагерь», and one at the ammunition
    /// feed (torpedo and swarm loaders) — 8. Mechanics by the hull: 34 rooms, 4 large and 13 small pumps — one per ~8 rooms, 4.
    /// Engineers by the power: the reactor, 2 large engines, 17 junction boxes and the batteries to charge and make — the one at the
    /// reactor and two on the lines, 3. Medics by the department: reanimation, surgery, trauma — 3. With the captain and the navigator, 20.
    /// </summary>
    internal static readonly (string Job, int Count)[] Legat =
        [("captain", 1), ("assistant", 1), ("engineer", 3), ("mechanic", 4), ("securityofficer", 8), ("medicaldoctor", 3)];

    /// <summary>The roster of the chosen mode (none with «без ботов»).</summary>
    internal static (string Job, int Count)[] Roster => ModSettings.LegatRoster ? Legat : ModSettings.BotRoster ? Basic : [];

    private static bool done, kitted;
    private static float wait = 5;

    internal static void Reset()
    {
        done = false;
        kitted = false;
        wait = 5;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        if (done && !kitted && wait <= -10) Kit(print);
        if (done) { wait -= deltaTime; return; }
        wait -= deltaTime;
        if (wait > 0) return;
        done = true;
        // The menu's «боты экипажа: без ботов» — the mod adds none (the server's own bot count still applies).
        if (!ModSettings.BotRoster) return;   // the menu's «боты экипажа»: «без ботов» (the default) — the mod adds none
        // The campaign, and with the Legat's complement the mission mode too (there the bots are for the round).
        if (GameMain.GameSession?.Campaign is null && !ModSettings.LegatRoster) return;
        if (GameMain.GameSession?.CrewManager is not { } crewManager || Submarine.MainSub is not { } sub || Level.Loaded is null) return;
        var crew = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew()).ToList();
        foreach (var (job, count) in Roster)
        {
            if (!JobPrefab.Prefabs.TryGet(job.ToIdentifier(), out var prefab)) continue;
            for (var n = crew.Count(c => c.IsBot && c.HasJob(job)); n < count; n++) Spawn(prefab, sub, crewManager, print);
        }
    }

    /// <summary>
    /// The Legat's complement, ten seconds after the crew is mustered: a diving suit for every soul aboard. The Legat came with 4 suits and
    /// 14 empty suit lockers; at full alert the rest ran about shouting for diving gear and died of the pressure (16:04). The missing
    /// suits, each with a full oxygen tank, go into the empty lockers (and, with no locker left, by them).
    /// </summary>
    private static void Kit(Action<string, Color?> print)
    {
        kitted = true;
        // In any mode: the sub's own suit lockers are filled up to the crew (they are its kit); the Legat's complement also by them.
        if (Submarine.MainSub is not { } sub || !ItemPrefab.Prefabs.TryGet("divingsuit".ToIdentifier(), out var suitPrefab)) return;
        var diving = "diving".ToIdentifier();
        var crew = Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine == sub);
        var deep = "deepdiving".ToIdentifier();
        var suits = Item.ItemList.Count(i => !i.Removed && (i.HasTag(deep) || i.HasTag(diving) && i.AllowedSlots.Any(s => s.HasFlag(InvSlotType.OuterClothes)))
            && (i.Submarine == sub || i.GetRootInventoryOwner() is Character { } o && o.Submarine == sub));
        var missing = crew - suits;
        var emptyLockers = Item.ItemList.Count(i => !i.Removed && i.Submarine == sub && i.Prefab.Identifier.Value.Contains("divingsuitlocker") && i.OwnInventory is { } li && li.IsEmpty());
        print($"скафандры: на борту {suits}, экипаж {crew}, пустых шкафчиков {emptyLockers}{(missing > 0 ? "" : " — хватает")}", null);
        if (missing <= 0) return;
        ItemPrefab.Prefabs.TryGet("oxygentank".ToIdentifier(), out var tank);
        var lockers = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.Prefab.Identifier.Value.Contains("divingsuitlocker")
            && i.OwnInventory is { } inv && inv.IsEmpty()).ToList();
        void WithTank(Item s) { if (tank is not null && s.OwnInventory is { } si) Entity.Spawner?.AddItemToSpawnQueue(tank, si); }
        for (var n = 0; n < missing; n++)
        {
            if (n < lockers.Count) Entity.Spawner?.AddItemToSpawnQueue(suitPrefab, lockers[n].OwnInventory, onSpawned: WithTank);
            else if (!ModSettings.LegatRoster) { missing = n; break; }   // outside the Legat's mode: only into the lockers there are
            else if (lockers.Count > 0) Entity.Spawner?.AddItemToSpawnQueue(suitPrefab, lockers[n % lockers.Count].WorldPosition, onSpawned: WithTank);
            else Entity.Spawner?.AddItemToSpawnQueue(suitPrefab, sub.WorldPosition, onSpawned: WithTank);
        }
        if (missing > 0) print($"скафандры: было {suits} на {crew} человек — разложено по пустым шкафчикам {missing}", Color.LightGreen);
    }

    private static void Spawn(JobPrefab job, Submarine sub, CrewManager crewManager, Action<string, Color?> print)
    {
        var info = new CharacterInfo(CharacterPrefab.HumanSpeciesName, jobOrJobPrefab: job) { TeamID = CharacterTeamType.Team1 };
        var point = WayPoint.GetRandom(SpawnType.Human, job, sub) ?? WayPoint.GetRandom(SpawnType.Human, null, sub);
        var position = point?.WorldPosition ?? sub.WorldPosition;
        Entity.Spawner?.AddCharacterToSpawnQueue(CharacterPrefab.HumanSpeciesName, position, info, character =>
        {
            Ranks.NameNow(character);
            crewManager.AddCharacter(character, createNetworkEvent: true);
            character.GiveJobItems(isPvPMode: false, point);
            character.GiveIdCardTags(point, createNetworkEvent: true);
            print($"штат: в экипаж добавлен бот — {job.Name.Value} {character.Name}", Color.LightGreen);
        });
    }
}

/// <summary>
/// Off duty: now and then a bot of ours with nothing to do takes up an instrument aboard (guitar, harmonica, accordion — anything
/// tagged as an instrument), plays it for half a minute where it lay, and puts it back.
/// </summary>
internal static class Music
{
    private static readonly Identifier InstrumentTag = "instrument".ToIdentifier();
    private static readonly Random random = new();
    private static float timer = 90;

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 60 + random.Next(120);
        if (Submarine.MainSub is not { } sub) return;
        if (Character.CharacterList.Any(c => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is MusicObjective))) return;
        if (MusicObjective.NotNow(sub)) return;
        var instrument = Item.ItemList.Where(i => !i.Removed && i.HasTag(InstrumentTag) && Shop.Aboard(i, sub) && i.GetRootInventoryOwner() is not Character)
            .OrderBy(_ => random.Next()).FirstOrDefault();
        if (instrument is null) return;
        var musician = Character.CharacterList
            .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.Submarine == sub
                && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: null or AIObjectiveIdle })
            .OrderBy(_ => random.Next()).FirstOrDefault();
        if (musician?.AIController is not HumanAIController ai) return;
        ai.ObjectiveManager.AddObjective(new MusicObjective(musician, ai.ObjectiveManager, instrument));
    }
}

internal sealed class MusicObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics music".ToIdentifier();

    private readonly Item instrument;
    private readonly ItemInventory? from;
    private AIObjectiveGoTo? walk;
    private float played;
    /// <summary>How long he plays: the accordion and the guitar (with the mod's melodies of 30 s to 3.5 min) longer.</summary>
    private readonly float length;

    internal MusicObjective(Character character, AIObjectiveManager manager, Item instrument) : base(character, manager, priorityModifier: 1)
    {
        this.instrument = instrument;
        from = instrument.ParentInventory as ItemInventory;
        length = instrument.Prefab.Identifier.Value is "accordion" or "guitar" ? 90 + new Random().Next(90) : 30;
    }

    /// <summary>Just above idling: any real work comes first.</summary>
    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 21;
        return Priority;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    /// <summary>
    /// No music under an alert, in a fire or a flood: Dewitt Whitely played the accordion at «Полная боевая готовность» (22:33), Tanya
    /// Collins while the sub was taking water (22:37) — Legat-3.
    /// </summary>
    internal static bool NotNow(Submarine sub) => Readiness.Current >= Readiness.Grade.Повышенная
        || Hull.HullList.Any(h => h.Submarine == sub && (h.FireSources.Count > 0 || !h.IsWetRoom && h.WaterPercentage > 20));

    protected override void Act(float deltaTime)
    {
        if (instrument.Removed || (instrument.GetRootInventoryOwner() is Character other && other != character)) { Abandon = true; return; }
        if (character.Submarine is { } here && NotNow(here))
        {
            if (character.HeldItems.Contains(instrument)) PutBack();
            Abandon = true;
            return;
        }
        if (subObjectives.Any()) return;
        if (!character.HeldItems.Contains(instrument))
        {
            if (Vector2.Distance(character.WorldPosition, instrument.WorldPosition) > 100)
            {
                TryAddSubObjective(ref walk,
                    constructor: () => new AIObjectiveGoTo(instrument, character, objectiveManager) { CloseEnough = 80 },
                    onCompleted: () => RemoveSubObjective(ref walk),
                    onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
                return;
            }
            if (!character.Inventory.TryPutItem(instrument, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand })
                && !character.Inventory.TryPutItem(instrument, character, new List<InvSlotType> { InvSlotType.RightHand }))
            {
                Abandon = true;
                return;
            }
            return;
        }
        // Playing: the instrument is "used" while held, like any held item (its sound loops while used).
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        played += deltaTime;
        if (played < length) return;
        if (Character.CharacterList.Any(c => c != character && !c.IsDead && c.IsHuman && c.IsOurCrew() && Vector2.Distance(c.WorldPosition, character.WorldPosition) < 700))
            Esteem.Deed(character, 1, "music", $"играл для экипажа на {(instrument.Prefab.Identifier == "guitar" ? "гитаре" : "баяне")}", cap: 3);
        PutBack();
        IsCompleted = true;
    }

    private void PutBack()
    {
        if (!character.HeldItems.Contains(instrument)) return;
        if (from is null || !from.TryPutItem(instrument, character)) instrument.Drop(character);
    }

    protected override void OnAbandon()
    {
        PutBack();
        base.OnAbandon();
    }

    public override void OnDeselected()
    {
        PutBack();
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
