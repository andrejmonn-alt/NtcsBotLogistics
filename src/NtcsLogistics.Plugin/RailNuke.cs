using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Nuclear shells for the railgun, and only under the plan «Бездна» with a creature of the abyss about: then the bots load them and fire them at
/// whatever they like, near or far (the captain's word, 31 Dec: no other bans). With the plan over, those the bots put in come out of the gun again.
/// </summary>
internal static class RailNuke
{
    private static readonly HashSet<Item> stood = new(), loaded = new();
    private static double seenAt = -1000, unloadAt;
    private static bool on;
    private static Character? shooter, last;
    private static double lastAt = -1000;

    internal static void Reset()
    {
        stood.Clear();
        loaded.Clear();
        seenAt = -1000;
        unloadAt = 0;
        on = false;
        shooter = last = null;
        lastAt = -1000;
    }

    internal static bool On => on;

    internal static bool Shell(ItemPrefab p) => Blasts.Nuclear(p) && p.Identifier.Value.Contains("shell", StringComparison.OrdinalIgnoreCase);

    internal static bool Next(Turret gun)
    {
        try { return gun.GetLoadedProjectiles().Any(p => Blasts.Nuclear(p.Item.Prefab)); }
        catch { return false; }
    }

    /// <summary>From the guard's round, every 3 s.</summary>
    internal static void Update(Submarine sub, List<Character> bots, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (Readiness.PlanOn("Бездна") && SubCache.GetHostiles().Any(c => AbyssWatch.Is(c) && Mechanic.DistanceToHull(sub, c.WorldPosition) < 20000)) seenAt = now;
        var was = on;
        on = now - seenAt is >= 0 and < 30;
        if (on && !was)
        {
            // What a player had put into the guns himself is his.
            stood.Clear();
            foreach (var i in Item.ItemList) if (!i.Removed && i.Submarine == sub && Shell(i.Prefab) && Ammo.InLoader(i)) stood.Add(i);
            var have = Item.ItemList.Count(i => !i.Removed && i.Submarine == sub && Shell(i.Prefab) && i.Condition > 0);
            if (have > 0)
            {
                print($"СБ: план «Бездна» — ядерные снаряды рельсотрона разрешены, на борту {have}", Color.OrangeRed);
                Captain.Bot()?.Report("Разрешаю ядерные снаряды рельсотрона!", channel: Channel.Guard,
                    identifier: "ntcslogistics.nukeon".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
        }
        else if (!on && was) print("СБ: план «Бездна» снят — ядерные снаряды снова под запретом", Color.LightBlue);
        if (on)
        {
            foreach (var i in Item.ItemList) if (!i.Removed && i.Submarine == sub && Shell(i.Prefab) && Ammo.InLoader(i) && !stood.Contains(i)) loaded.Add(i);
            return;
        }
        loaded.RemoveWhere(i => i.Removed || !Ammo.InLoader(i));
        if (loaded.Count == 0 || now < unloadAt) return;
        unloadAt = now + 20;
        var shell = loaded.First();
        if (shell.Container?.GetComponent<ItemContainer>() is not { } from) return;
        if (bots.Any(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is AIObjectiveMoveItem m && loaded.Contains(m.TargetItem)))) return;
        var man = bots.Where(b => b.Submarine == sub && Life.Able(b) && b.HasBothHands).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, shell.WorldPosition)).FirstOrDefault();
        if (man?.AIController is not HumanAIController ai) return;
        var shelf = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.ParentInventory is null && !Ammo.InLoader(i) && i != from.Item && i.GetComponent<Turret>() is null
                && i.GetComponent<Fabricator>() is null && i.GetComponent<Deconstructor>() is null && i.GetComponent<Pickable>() is null)
            .Select(i => i.GetComponent<ItemContainer>()).Where(c => c is not null && c.Inventory.CanBePut(shell) && !Ammo.Loader(c.Item))
            .OrderBy(c => Vector2.DistanceSquared(c!.Item.WorldPosition, shell.WorldPosition)).FirstOrDefault();
        shell.OrderedToBeIgnored = false;
        ai.ObjectiveManager.AddObjective(new AIObjectiveMoveItem(man, shell, ai.ObjectiveManager, sourceContainer: from, targetContainer: shelf) { Equip = true });
        print($"СБ: {man.Name} вынимает ядерный снаряд из «{from.Item.Name}»", Color.LightBlue);
    }

    /// <summary>One is about to go: who fires it.</summary>
    internal static void About(Character who) => shooter = who;

    /// <summary>After the trigger: gone, or not.</summary>
    internal static void Fired(bool gone)
    {
        if (shooter is not { } who) return;
        shooter = null;
        if (!gone) return;
        last = who;
        lastAt = Timing.TotalTime;
        Rkkf.Log($"СБ: {who.Name} — ядерный снаряд пошёл (план «Бездна»)", Color.OrangeRed);
    }

    /// <summary>Somebody died of that shell, whoever it was: the order «Военный Атом».</summary>
    internal static void OnDeath(Character dead)
    {
        if (last is not { Removed: false } who || Timing.TotalTime - lastAt is < 0 or > 12) return;
        if (dead.CauseOfDeath?.Killer != who && !dead.LastAttackers.Any(a => a.Character == who)) return;
        Awards.OnDeed(who, "nuke");
        Nicknames.OnDeed(who, "nuke");
        Rkkf.Log($"СБ: от ядерного снаряда ({who.Name}) погиб {(dead.IsHuman ? dead.Name : dead.DisplayName)}", Color.OrangeRed);
    }
}
