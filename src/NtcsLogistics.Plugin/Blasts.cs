using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Bots never carry blast weapons. Round 5 (02:14:41): a security volunteer, shot three times by a player, answered with a
/// nuclear gun inside the ballast under the bomb bay — explosion, radiation, EMP; the hull burst at 1477 m and four of our crew
/// died of the pressure, him included. The game's combat AI takes the strongest weapon in the bot's own pockets and does not ask
/// where it is fired. So every second each of our bots gives up what blows up: a nuclear gun, a grenade launcher, a rocket
/// launcher; grenades (stun grenades excepted); explosive and nuclear rounds, also out of a loaded gun (a harpoon gun keeps its
/// plain spears). They go into a cabinet aboard our sub — the arsenal first — and are marked as ignored by the crew, so no bot
/// takes them back. Turret ammunition the loaders carry is left alone, unless it is nuclear.
/// </summary>
internal static class Blasts
{
    private static float timer;
    private static readonly Dictionary<ItemPrefab, bool> ammo = new();

    private static readonly string[] BlastWords = ["nuclear", "nuke", "fraggrenade", "incendiumgrenade", "empgrenade", "uex", "c4block",
        "dynamite", "explosive", "grenade", "rocket", "missile", "bomb", "volatile"];
    private static readonly string[] TurretWords = ["torpedo", "depthcharge", "shell", "ammobox", "coilgun", "chaingun", "flak",
        "railgun", "pulselaser", "swarm", "crate", "emitter"];

    /// <summary>Weapons that fire nothing but blasts.</summary>
    internal static bool BlastGun(Item item)
    {
        if (item.GetComponent<RangedWeapon>() is null) return false;
        var id = item.Prefab.Identifier.Value.ToLowerInvariant();
        return id.Contains("nuclear") || id.Contains("nuke") || id.Contains("launcher");
    }

    /// <summary>A round, a grenade or a charge that explodes (a stun grenade only flashes).</summary>
    internal static bool BlastAmmo(ItemPrefab p)
    {
        if (ammo.TryGetValue(p, out var known)) return known;
        var id = p.Identifier.Value.ToLowerInvariant();
        bool result;
        // Every 40-mm round out of the rifle's launcher, the stun one too: at 00:29:38 on 31 Dec one of them, fired indoors at a scorpion, killed three of
        // ours, and the stun ones before it had blinded the medics who ran to them.
        if (id.Contains("40mm")) result = !id.Contains("crate");
        else if (id.Contains("stun") || id.Contains("flash") || id.Contains("smoke") || id.Contains("flare")) result = false;
        else if (id.Contains("emitter") || id.Contains("crate")) result = false;
        else if (id.Contains("nuclear") || id.Contains("nuke")) result = true;
        else if (TurretWords.Any(id.Contains)) result = false;
        else if (p.ConfigElement?.Descendants().Any(e => e.Name.LocalName.Equals("RangedWeapon", StringComparison.OrdinalIgnoreCase)) == true) result = false;
        else result = BlastWords.Any(id.Contains)
            || p.Tags.Any(t => t == "explosive" || t == "handgrenade" || t == "nuclearexplosive");
        ammo[p] = result;
        return result;
    }

    /// <summary>
    /// A blast weapon or round in the bot's things — not one sealed inside something else that is no gun: every fuel rod carries the
    /// nuclear gun's hidden bolt (nucleargunbolt) for the engineers' talent, and the first build took it out of each rod a bot held
    /// (it vanishes out of the rod: "сдал «nucleargunbolt» на пол", round 6).
    /// </summary>
    internal static bool Forbidden(Item i) => (BlastGun(i) || BlastAmmo(i.Prefab))
        && (i.Container is null || i.Container.GetComponent<RangedWeapon>() is not null);

    /// <summary>A nuclear round (a railgun shell, a torpedo, a charge).</summary>
    internal static bool Nuclear(ItemPrefab p) => p.Identifier.Value.ToLowerInvariant() is var id && (id.Contains("nuclear") || id.Contains("nuke"))
        && !id.Contains("emitter") && id != "nucleargunbolt";

    internal static void Reset() => timer = 0;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        foreach (var bot in SubCache.GetOurBots())
        {
            if (bot.IsDead || bot.Removed || bot.Inventory is not { } inv) continue;
            var found = inv.FindAllItems(Forbidden, recursive: true);
            if (found.Count == 0) continue;
            foreach (var item in found)
            {
                if (item.Removed) continue;
                var into = Stow(bot, item);
                item.OrderedToBeIgnored = true;
                print($"СБ: {bot.Name} сдал «{item.Name}» {(into is null ? "на пол" : $"в «{into.Name}»")} — взрывчатка и ядерное оружие ботам запрещены (разнесёт корпус)", Color.Orange);
            }
        }
    }

    /// <summary>A cabinet aboard our sub (the arsenal first, then the bot's room, then the nearest); with none, onto the floor.</summary>
    private static Item? Stow(Character bot, Item item)
    {
        var sub = Submarine.MainSub ?? bot.Submarine;
        var cabinet = Item.ItemList.Where(i => !i.Removed && i.Submarine == sub && i.GetComponent<ItemContainer>() is { } c && c.Inventory.CanBePut(item)
                && i.GetRootInventoryOwner() is not Character && i.ParentInventory is null && i.GetComponent<Pickable>() is null
                && i.GetComponent<Reactor>() is null && i.GetComponent<Deconstructor>() is null && i.GetComponent<Fabricator>() is null)
            .OrderBy(i => i.CurrentHull?.DisplayName.Value is { } n && (n.Contains("рсенал", StringComparison.OrdinalIgnoreCase) || n.Contains("rsenal", StringComparison.OrdinalIgnoreCase) || n.Contains("rmory", StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
            .ThenBy(i => i.CurrentHull == bot.CurrentHull ? 0 : 1)
            .ThenBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition)).FirstOrDefault();
        if (cabinet?.OwnInventory is { } box && box.TryPutItem(item, bot)) return cabinet;
        item.Drop(bot);
        return null;
    }
}
