using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The service weapon of the security officers: a submachine gun with magazines, always on them. In the round of 25 December the
/// officers met two endworms inside the hull with stun guns, diving knives and a baton, while six submachine guns lay in the Legat's arsenal.
/// <list type="bullet">
/// <item>Issue: a submachine gun and spare magazines out of the sub's stores; in the mission mode (no shops) what is missing is
/// given out at the start; with no submachine gun at all — a rifle, a shotgun or a revolver from the stores.</item>
/// <item>Choice in a fight (not an arrest): while he has a gun with rounds, on him or in the magazine, he takes neither stun gun nor
/// knife nor baton. The game's own choice drops an empty gun when the enemy is near even with full magazines in the pocket, and takes
/// the knife at one metre. The stun gun stays for arrests.</item>
/// <item>Fire: no bot of ours shoots with one of ours in front of the barrel. The game looks along the line to the enemy only, and
/// fires with the barrel up to 45° off it: the captain hit five of her own that way.</item>
/// </list>
/// </summary>
internal static class OfficerArms
{
    private const int SpareMagazines = 4;
    private static readonly Identifier Smg = "smg".ToIdentifier();
    private static readonly Identifier Magazine = "smgmagazine".ToIdentifier();
    private static readonly Identifier[] Automatic = [Smg, "assaultrifle".ToIdentifier(), "machinepistol".ToIdentifier()];
    private static readonly Identifier[] Fallback = ["rifle".ToIdentifier(), "autoshotgun".ToIdentifier(), "shotgun".ToIdentifier(), "revolver".ToIdentifier()];
    private static readonly Identifier[] Spareable = ["harpoongun".ToIdentifier(), "divingknife".ToIdentifier()];

    private static readonly Dictionary<ushort, double> nextTry = new();
    private static readonly HashSet<ushort> issued = new(), complained = new();
    private static Harmony? harmony;
    internal static string Status = "не проверялось";

    internal static void Reset()
    {
        nextTry.Clear();
        issued.Clear();
        complained.Clear();
    }

    // ---- the issue ----

    internal static void Issue(Character bot, Submarine sub, Action<string, Color?> print)
    {
        if (bot.Inventory is not { } inv || bot.Submarine != sub) return;
        if (nextTry.TryGetValue(bot.ID, out var at) && Timing.TotalTime < at) return;
        nextTry[bot.ID] = Timing.TotalTime + 10;
        bool Stored(Item i) => !i.Removed && i.Submarine == sub && i.GetRootInventoryOwner() is not Character;

        var mission = GameMain.GameSession is { Campaign: null };
        if (inv.FindItem(i => Automatic.Contains(i.Prefab.Identifier), recursive: true) is not { } gun)
        {
            var stored = Item.ItemList.Where(i => Automatic.Contains(i.Prefab.Identifier) && Stored(i))
                .OrderByDescending(Loaded).FirstOrDefault();
            var spawn = stored is null && mission && !issued.Contains(bot.ID);
            if (stored is null && !spawn)
            {
                // No submachine gun aboard: any other gun, if he has none.
                if (inv.FindItem(i => Fallback.Contains(i.Prefab.Identifier), recursive: true) is { } own) { Rounds(own, bot, inv, Stored); return; }
                stored = Fallback.Select(id => Item.ItemList.Where(i => i.Prefab.Identifier == id && Stored(i)).OrderByDescending(Loaded).FirstOrDefault())
                    .FirstOrDefault(i => i is not null);
                if (stored is null)
                {
                    if (complained.Add(bot.ID)) print($"СБ: {bot.Name} без огнестрела — на лодке свободного нет", Color.Orange);
                    return;
                }
            }
            if (!MakeRoom(bot, inv))
            {
                if (complained.Add(bot.ID)) print($"СБ: {bot.Name} — для оружия нет места в карманах", Color.Orange);
                return;
            }
            if (stored is not null)
            {
                if (!inv.TryPutItem(stored, bot, CharacterInventory.AnySlot)) return;
                Rounds(stored, bot, inv, Stored);
                print($"СБ: {bot.Name} получил со склада «{stored.Name}»", null);
                gun = stored;
                if (!Automatic.Contains(stored.Prefab.Identifier)) return;
            }
            else
            {
                if (ItemPrefab.FindByIdentifier(Smg) is not ItemPrefab smg || Entity.Spawner is null) return;
                issued.Add(bot.ID);
                Entity.Spawner.AddItemToSpawnQueue(smg, inv, onSpawned: g =>
                {
                    Census.MarkOwned(g);
                    if (g.OwnInventory is { } into && ItemPrefab.FindByIdentifier(Magazine) is ItemPrefab first)
                        Entity.Spawner?.AddItemToSpawnQueue(first, into, onSpawned: Census.MarkOwned);
                });
                Spare(inv, SpareMagazines);
                print($"СБ: {bot.Name} — выдан ПП и магазинов: {SpareMagazines + 1} (режим миссий)", Color.LightGreen);
                return;
            }
        }

        Rounds(gun, bot, inv, Stored);
        // The mission mode: what the arsenal lacks (two magazines for six guns on the Legat), once for each.
        if (!mission || !issued.Add(bot.ID)) return;
        var missing = SpareMagazines - (gun.GetComponent<ItemContainer>() is { } mag ? inv.FindAllItems(i => Fits(mag, i) && i.Container != gun, recursive: true).Count : 0);
        if (gun.Prefab.Identifier == "assaultrifle" || missing <= 0) return;
        if (!Loaded(gun) && gun.OwnInventory is { } empty && empty.AllItems.All(i => i.Prefab.Identifier != Magazine)
            && ItemPrefab.FindByIdentifier(Magazine) is ItemPrefab fresh)
            Entity.Spawner?.AddItemToSpawnQueue(fresh, empty, onSpawned: Census.MarkOwned);
        Spare(inv, missing);
        print($"СБ: {bot.Name} — к «{gun.Name}» выдано магазинов: {missing} (режим миссий)", Color.LightGreen);
    }

    private static void Spare(CharacterInventory inv, int count)
    {
        if (ItemPrefab.FindByIdentifier(Magazine) is not ItemPrefab prefab) return;
        for (var n = 0; n < count; n++) Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: Census.MarkOwned);
    }

    /// <summary>Rounds from the stores: into the gun if it is empty, and two loads (four magazines) in the pockets.</summary>
    private static void Rounds(Item gun, Character bot, CharacterInventory inv, Func<Item, bool> stored)
    {
        if (gun.GetComponent<ItemContainer>() is not { } mag) return;
        var want = Automatic.Contains(gun.Prefab.Identifier) ? SpareMagazines : Math.Max(1, mag.Capacity * mag.MaxStackSize) * 2;
        var have = inv.FindAllItems(i => Fits(mag, i) && i.Container != gun, recursive: true).Count;
        if (have >= want && Loaded(gun)) return;
        foreach (var round in Item.ItemList.Where(i => stored(i) && Fits(mag, i)).OrderByDescending(i => i.Condition).Take(want - have + (Loaded(gun) ? 0 : 1)).ToList())
            if (Loaded(gun) || !mag.Inventory.TryPutItem(round, bot))
                if (!inv.TryPutItem(round, bot, CharacterInventory.AnySlot)) return;
    }

    /// <summary>A round or a magazine with something in it that goes into the gun (not a flashlight, not a grenade).</summary>
    private static bool Fits(ItemContainer mag, Item i) => i.Condition > 0 && i.GetComponent<LightComponent>() is null && i.GetComponent<RangedWeapon>() is null
        && !Blasts.BlastAmmo(i.Prefab) && mag.CanBeContained(i);

    private static bool Loaded(Item gun) => gun.GetComponent<ItemContainer>() is { } mag && mag.Inventory.AllItems.Any(i => Fits(mag, i));

    /// <summary>A free pocket; with none, the harpoon gun or the knife goes into a cabinet.</summary>
    private static bool MakeRoom(Character bot, CharacterInventory inv)
    {
        bool Free() => Enumerable.Range(0, inv.Capacity).Any(n => inv.SlotTypes[n] == InvSlotType.Any && inv.GetItemAt(n) is null);
        if (Free()) return true;
        foreach (var id in Spareable)
        {
            if (inv.FindItem(i => i.Prefab.Identifier == id, recursive: false) is not { } spare) continue;
            Guard.Stow(bot, spare);
            if (Free()) return true;
        }
        return false;
    }

    // ---- the choice and the shot ----

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.officerarms");
            var priority = AccessTools.Method(typeof(AIObjectiveCombat), "GetWeaponPriority");
            var use = AccessTools.Method(typeof(AIObjectiveCombat), "UseWeapon");
            if (priority is not null) harmony.Patch(priority, postfix: new HarmonyMethod(typeof(OfficerArms), nameof(AfterPriority)));
            if (use is not null) harmony.Patch(use, prefix: new HarmonyMethod(typeof(OfficerArms), nameof(BeforeUse)));
            Status = priority is null || use is null ? "часть методов игры не найдена" : "СБ бьётся из ПП, по своим не стреляют";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        Reset();
    }

    private static void AfterPriority(AIObjectiveCombat __instance, ItemComponent weapon, ref float __result)
    {
        try
        {
            if (__instance.Mode == AIObjectiveCombat.CombatMode.Arrest || weapon?.Item is not { } item) return;
            var bot = __instance.character;
            if (bot is not { IsBot: true, Inventory: { } inv } || !bot.HasJob("securityofficer") || !bot.IsOurCrew()) return;
            if (Service(item))
            {
                // Empty in the hand, magazines in the pocket: still his weapon — he reloads it, near the enemy too.
                if (__result < weapon.CombatPriority * 0.9f && Ready(item, inv)) __result = weapon.CombatPriority * 0.9f;
                return;
            }
            if (__result > 0.5f && (weapon.GetType().Name == "MeleeWeapon" || item.HasTag(Tags.StunnerItem) || item.Prefab.Identifier == "harpoongun")
                && inv.FindItem(i => Service(i) && Ready(i, inv), recursive: true) is not null)
                __result = 0.5f;   // under 1 the game does not take it
        }
        catch { /* the game's own choice stands */ }
    }

    private static bool Service(Item i) => Automatic.Contains(i.Prefab.Identifier) || Fallback.Contains(i.Prefab.Identifier);

    private static bool Ready(Item gun, CharacterInventory inv) => Loaded(gun)
        || gun.GetComponent<ItemContainer>() is { } mag && inv.FindItem(i => Fits(mag, i), recursive: true) is not null;

    /// <summary>One of ours within half a metre of the barrel's line, seen, nearer than the enemy (or up to 3 m behind a small one): no shot.</summary>
    private static bool BeforeUse(AIObjectiveCombat __instance)
    {
        try
        {
            var bot = __instance.character;
            if (bot is not { IsBot: true } || !bot.IsOurCrew() || __instance.Weapon is not { } gun || gun.GetComponent<RangedWeapon>() is null
                || gun.body is null || __instance.Enemy is not { } enemy) return true;
            // A blast round got into the gun after all: out with it, and no shot.
            if (gun.OwnInventory?.AllItems.FirstOrDefault(i => Blasts.BlastAmmo(i.Prefab)) is { } blast && Submarine.MainSub is { } ours && bot.Submarine == ours)
            {
                blast.Drop(bot);
                blast.OrderedToBeIgnored = true;
                bot.ClearInput(InputType.Shoot);
                return false;
            }
            var from = gun.WorldPosition;
            var angle = gun.body.TransformedRotation;
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var reach = Vector2.Distance(from, enemy.WorldPosition) + (enemy.Mass < 200 ? 300 : 0);
            foreach (var c in Character.CharacterList)
            {
                if (c == bot || c == enemy || c.IsDead || c.Removed || !c.IsHuman || !c.IsOurCrew()) continue;
                var to = c.WorldPosition - from;
                var along = Vector2.Dot(to, dir);
                if (along < 0 || along > reach) continue;
                if ((to - dir * along).LengthSquared() > 50 * 50 || !bot.CanSeeTarget(c)) continue;
                bot.ClearInput(InputType.Shoot);
                return false;
            }
        }
        catch { /* the game's own check stands */ }
        return true;
    }
}
