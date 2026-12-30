using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Nuclear shells for the railgun, and only under the plan «Бездна» with a creature of the abyss about: then the bots may load them and fire
/// them, at that creature alone and no nearer than 50 m to our hull. Fired at raptors 30 m off, one such shell killed twelve of ours. With
/// the plan over, those the bots put in come out of the gun again.
/// </summary>
internal static class RailNuke
{
    private const float Safe = 5000;
    private static readonly HashSet<Item> stood = new(), loaded = new();
    private static readonly Dictionary<ushort, float> range = new();
    private static double seenAt = -1000, unloadAt;
    private static bool on;
    private static Character? shooter;

    internal static void Reset()
    {
        stood.Clear();
        loaded.Clear();
        range.Clear();
        seenAt = -1000;
        unloadAt = 0;
        on = false;
        shooter = null;
    }

    internal static bool On => on;

    internal static bool Shell(ItemPrefab p) => Blasts.Nuclear(p) && p.Identifier.Value.Contains("shell", StringComparison.OrdinalIgnoreCase);

    internal static bool Next(Turret gun)
    {
        try { return gun.GetLoadedProjectiles().Any(p => Blasts.Nuclear(p.Item.Prefab)); }
        catch { return false; }
    }

    internal static bool Target(Character c, Turret gun, Submarine sub) => AbyssWatch.Is(c) && c.Submarine is null
        && Mechanic.DistanceToHull(sub, c.WorldPosition) >= Safe && Vector2.Distance(c.WorldPosition, gun.Item.WorldPosition) < Guard.FarReach
        && gun.IsWithinAimingRadius(c.WorldPosition)
        && !Character.CharacterList.Any(o => !o.IsDead && o.IsHuman && o.IsOurCrew() && o.Submarine is null && Vector2.Distance(o.WorldPosition, c.WorldPosition) < 6000);

    /// <summary>From the guard's round, every 3 s.</summary>
    internal static void Update(Submarine sub, List<(Item Item, Turret Turret)> turrets, List<Character> bots, Action<string, Color?> print)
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
                Captain.Bot()?.Report("Разрешаю ядерные снаряды рельсотрона. Только по твари бездны и не ближе пятидесяти метров!", channel: Channel.Guard,
                    identifier: "ntcslogistics.nukeon".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
        }
        else if (!on && was) print("СБ: план «Бездна» снят — ядерные снаряды снова под запретом", Color.LightBlue);
        foreach (var (item, turret) in turrets)
        {
            if (on && Next(turret))
            {
                // The game looks for a target within its own range, and these must be farther off than it.
                range.TryAdd(item.ID, turret.AIRange);
                turret.AIRange = Math.Max(turret.AIRange, Guard.FarReach);
            }
            else if (range.Remove(item.ID, out var before)) turret.AIRange = before;
        }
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
        Awards.OnDeed(who, "nuke");
        Rkkf.Log($"СБ: {who.Name} — ядерный снаряд по твари бездны (план «Бездна»)", Color.OrangeRed);
    }
}
