using Barotrauma;
using NtcsLogistics.Core;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The mission mode has no outposts and no money: what the medic would buy at a stop never comes. So at the start of each mission
/// round the medicine cabinets are topped up to a minimum kit. In the last fight on the Сейманус there was no needle for three
/// collapsed lungs, no O− blood for a dozen gunshot wounds, no plaster for a broken leg and one bag of saline for the whole crew.
/// The campaign is left alone: there the medic buys and makes his own.
/// </summary>
internal static class MissionKit
{
    /// <summary>Item and how many the cabinets hold at least.</summary>
    private static readonly (string Id, int Min)[] Kit =
    [
        ("antibleeding1", 10),   // bandage
        ("tourniquet", 3),
        ("antibloodloss1", 6),   // saline
        ("antibloodloss2", 6),   // O− blood: anyone can take it
        ("ringerssolution", 2),
        ("needle", 6),           // collapsed lung
        ("gypsum", 3),           // plaster cast
        ("adrenaline", 3),
        ("bvm", 1),              // breathes for a patient whose breathing stopped (the medic loads the tank)
        ("oxygentank", 2),
        ("surgerykit", 2),       // scalpel, hemostat, retractors… — without it no operation at all
        ("drainage", 6),         // two aboard went to two medics in the first fight; an engineer lived 35 minutes on needles, never operated
        ("tweezers", 1),         // crush injury and foreign bodies
        ("gelipack", 2),         // ice for a heavy bruise
        ("ointment", 3),
        ("antiparalysis", 6),    // wakes the operated: the anaesthesia left in them stops the heart
        ("suture", 10),          // stitches: the medic stood at the navigator twelve times with "no item" — none on board
        ("antisepticspray", 1),  // washes an infected abdominal cavity (loaded with saline) — without it a gut wound ends in sepsis
        ("stasisbag", 2),        // the hopeless wait in it for the surgeon
        ("organtoolbox", 2),     // refrigerated: donor organs, six to a box
        // The addon «NTCS Thermal» (skipped without it): warmth for the frozen — on the Legat there was not one heat pad aboard.
        ("heatcontainer", 1),    // the medic moves the rags and drips into it: cold, they do nothing
        ("heatpads", 8),
        ("towel", 1),
        ("warm_rag", 2),
        ("warm_iv_bag", 2),
        ("alteplase", 2),        // clots after frostbite
        ("furosemide", 2),       // water in the lungs
        ("aafn", 1),             // frozen vessels
    ];

    internal static void Stock(Action<string, Color?> print)
    {
        if (GameMain.GameSession is not { Campaign: null } || Submarine.MainSub is not { } sub || Entity.Spawner is null) return;
        var cabinets = Item.ItemList
            .Where(i => i.Prefab.Identifier.Value == "medcabinet" && i.Submarine == sub)
            .Select(i => i.GetComponent<ItemContainer>()).Where(c => c is not null).Select(c => c!).ToList();
        if (cabinets.Count == 0) return;
        var added = new List<string>();
        var turn = 0;
        var crew = GamePolicy.CrewCount();
        // By the number of people aboard, never less than the kit's own.
        var need = CrewNorms.For(crew).ToDictionary(n => n.Key, n => n.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, min) in Kit) need[id] = Math.Max(min, need.GetValueOrDefault(id));
        foreach (var (id, min) in need)
        {
            if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is not ItemPrefab prefab) continue;   // not this medical mod
            var have = Item.ItemList.Count(i => i.Prefab == prefab && !i.Removed && i.Submarine == sub);
            for (var n = have; n < min; n++)
            {
                // The cold box stands in the surgery, where the organs are taken out and put in.
                var cabinet = id == "organtoolbox" && NtcsBotAi.MedicTeam.SurgeryRoomOf(sub) is { } surgery && cabinets.FirstOrDefault(c => c.Item.CurrentHull == surgery) is { } there
                    ? there : cabinets[turn++ % cabinets.Count];
                Entity.Spawner.AddItemToSpawnQueue(prefab, cabinet.Inventory, onSpawned: Census.MarkOwned);
            }
            if (have < min) added.Add($"{prefab.Name} ×{min - have}");
        }
        if (added.Count > 0) print($"режим миссий: медшкафы пополнены на {crew} чел. — {string.Join(", ", added)}", Color.LightGreen);
        Suits(sub, cabinets[0].Item, print);
    }

    /// <summary>
    /// A spare oxygen tank in each bot's pocket, once a round. Under a long alarm the suits stay on: they were put on at 20:34–20:38, at
    /// 20:45 the crew changed to the last tanks («кроме этого больше нет»), at 20:49 half of the officers suffocated.
    /// </summary>
    internal static void SpareTanks(Action<string, Color?> print)
    {
        if (tanksGiven || GameMain.GameSession is not { Campaign: null } || Submarine.MainSub is not { } sub || Entity.Spawner is null) return;
        if (ItemPrefab.FindByIdentifier("oxygentank".ToIdentifier()) is not ItemPrefab tank) return;
        var crew = Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine == sub && c.Inventory is not null).ToList();
        if (crew.Count == 0) return;
        tanksGiven = true;
        var given = 0;
        foreach (var bot in crew)
        {
            if (!Enumerable.Range(0, bot.Inventory.Capacity).Any(n => bot.Inventory.SlotTypes[n] == InvSlotType.Any && bot.Inventory.GetItemAt(n) is null)) continue;
            Entity.Spawner.AddItemToSpawnQueue(tank, bot.Inventory, onSpawned: Census.MarkOwned);
            given++;
        }
        print($"режим миссий: запасной кислородный баллон выдан — {given} из {crew.Count}", Color.LightGreen);
    }

    private static bool tanksGiven;

    private static double stockAgain;

    /// <summary>Once more twenty seconds into the round: at its start the crew was not all there, and the minimum goes by its number.</summary>
    internal static void TopUp(Action<string, Color?> print)
    {
        if (stockAgain < 0 || Timing.TotalTime < stockAgain) return;
        stockAgain = -1;
        Stock(print);
    }

    internal static void Reset()
    {
        tanksGiven = false;
        stockAgain = Timing.TotalTime + 20;
    }

    /// <summary>
    /// A suit (with a tank) for every man of our crew: the mission crew is set by hand and can be bigger than the sub's lockers — on
    /// the Комарик eight men had suits for few, and two drowned at the airlock shouting «мне нужно подводное снаряжение».
    /// </summary>
    private static void Suits(Submarine sub, Item near, Action<string, Color?> print)
    {
        if (ItemPrefab.FindByIdentifier("divingsuit".ToIdentifier()) is not ItemPrefab suit) return;
        var tank = ItemPrefab.FindByIdentifier("oxygentank".ToIdentifier()) as ItemPrefab;
        var crew = Character.CharacterList.Count(c => c.IsHuman && !c.IsDead && c.IsOurCrew()
            && c.Submarine is { } where && (where == sub || sub.IsConnectedTo(where)));
        var suits = Item.ItemList.Count(i => !i.Removed && i.Submarine == sub && i.HasTag(Tags.HeavyDivingGear));
        if (crew == 0 || suits >= crew) return;
        for (var n = suits; n < crew; n++)
            Entity.Spawner.AddItemToSpawnQueue(suit, near.WorldPosition, onSpawned: s =>
            {
                Census.MarkOwned(s);
                if (tank is not null && s.OwnInventory is { } inv) Entity.Spawner.AddItemToSpawnQueue(tank, inv, onSpawned: Census.MarkOwned);
            });
        print($"режим миссий: скафандров {suits} на {crew} человек — добавлено {crew - suits} (у медшкафа)", Color.LightGreen);
    }
}
