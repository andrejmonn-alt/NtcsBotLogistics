using Barotrauma;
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
        ("needle", 3),           // collapsed lung
        ("gypsum", 3),           // plaster cast
        ("adrenaline", 3),
        ("bvm", 1),              // breathes for a patient whose breathing stopped (the medic loads the tank)
        ("oxygentank", 2),
        ("surgerykit", 1),       // scalpel, hemostat, retractors… — without it no operation at all
        ("tweezers", 1),         // crush injury and foreign bodies
        ("gelipack", 2),         // ice for a heavy bruise
        ("ointment", 3),
        ("antisepticspray", 1),  // washes an infected abdominal cavity (loaded with saline) — without it a gut wound ends in sepsis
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
        foreach (var (id, min) in Kit)
        {
            if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is not ItemPrefab prefab) continue;   // not this medical mod
            var have = Item.ItemList.Count(i => i.Prefab == prefab && !i.Removed && i.Submarine == sub);
            for (var n = have; n < min; n++)
            {
                var cabinet = cabinets[turn++ % cabinets.Count];
                Entity.Spawner.AddItemToSpawnQueue(prefab, cabinet.Inventory, onSpawned: Census.MarkOwned);
            }
            if (have < min) added.Add($"{prefab.Name} ×{min - have}");
        }
        if (added.Count > 0) print($"режим миссий: медшкафы пополнены — {string.Join(", ", added)}", Color.LightGreen);
    }
}
