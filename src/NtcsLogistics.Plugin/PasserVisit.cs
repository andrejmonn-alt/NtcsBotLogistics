using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// An ordinary vanilla sub on its way from one station to the next, of no faction at all (content/Rkkf/passers.xml, written by
/// tools/passers.py). It minds its own business: no docking, no searches, not a word till we are right beside it. Struck by us it fights
/// back; sunk by us, every faction thinks the worse of us. A stray shell of our bots is forgiven once; a player's shot is not.
/// </summary>
internal sealed class PasserVisit : RkkfVisit
{
    internal static readonly Identifier Tag = "ntcspasser".ToIdentifier();
    /// <summary>What every faction takes off for a peaceful sub sunk.</summary>
    private const float Penalty = 10;
    /// <summary>"Right beside": 35 m from hull to hull.</summary>
    private const float Close = 3500;

    private static readonly Random random = new();
    private static readonly Dictionary<Structure, Structure.OnHealthChangedHandler> watchedWalls = new();
    /// <summary>Their people this round: of no faction, and no pirates even when they fight back.</summary>
    private static readonly HashSet<Character> people = new();
    private static PasserVisit? current;

    private bool war, blamed;
    private int hails;
    private double started, lastHail = -1000, warnedAt = -1000, bumpedAt = -1000, blockedSince = -1, nextCare;

    internal PasserVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    protected override bool Rkkfish => false;
    internal override bool Silent => true;
    internal override string Faction => "";
    internal override string Who => $"обычная подлодка «{Name}»";
    internal override string State => war ? "отбивается от нас" : "идёт своим курсом";
    internal override bool HoldsUs => false;

    internal static bool Was(Character c) => people.Contains(c);

    // ---------------------------------------------------------------- which one

    /// <summary>The sub tier by biome: Cold Caverns and Europan Ridge 1, Aphotic Plateau and Great Sea 2, Hydrothermal Wastes 3, the end none.</summary>
    private static readonly int[] TierOf = [1, 1, 2, 2, 3, 0];

    /// <summary>A sub of the biome's tier, each as likely — never the one we sail ourselves.</summary>
    internal static MissionPrefab? Draw(int biome)
    {
        var tier = TierOf[Math.Clamp(biome, 0, 5)];
        var ours = Submarine.MainSub?.Info?.Name ?? "";
        var pool = MissionPrefab.Prefabs.Where(m => m.Tags.Contains(Tag) && m.ConfigElement.GetAttributeInt("passertier", 0) == tier
            && !ours.Equals(m.ConfigElement.GetAttributeString("passersub", ""), StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.UintIdentifier).ToList();
        return pool.Count == 0 ? null : pool[random.Next(pool.Count)];
    }

    // ---------------------------------------------------------------- the voyage

    protected override bool Place()
    {
        if (Submarine.MainSub is not { } us) return false;
        // Out of the start station behind us, or already somewhere on the way, out of sight.
        var from = Rkkf.StartPoint();
        var end = Rkkf.EndOfLevel();
        var spots = Rkkf.MainPath().Where(p => Vector2.Distance(p, us.WorldPosition) > 15000 && Vector2.Distance(p, end) > 15000).ToList();
        if (spots.Count > 0 && random.Next(2) == 0) from = spots[random.Next(spots.Count)];
        Sub.SetPosition(from);
        current = this;
        started = Timing.TotalTime;
        CrewOrdersOff();
        foreach (var c in Crew) people.Add(c);
        ArmCrew();
        LoadGuns();
        foreach (var wall in Structure.WallList.Where(w => w.Submarine == Sub && !w.Removed && !watchedWalls.ContainsKey(w)).ToList())
        {
            Structure.OnHealthChangedHandler handler = (attacker, damage) =>
            {
                if (damage <= 0 || current is not { Done: false } me || me.Sub != wall.Submarine) return;
                if (attacker is null) me.Bumped();
                else if (attacker.IsOurCrew()) me.Struck(attacker, "обстрел корпуса");
            };
            watchedWalls[wall] = handler;
            wall.OnHealthChanged += handler;
        }
        Travel(Rkkf.ExitRoad(from));
        return true;
    }

    internal static void ClearWalls()
    {
        foreach (var (wall, handler) in watchedWalls)
        {
            try { wall.OnHealthChanged -= handler; }
            catch { /* closing */ }
        }
        watchedWalls.Clear();
        people.Clear();
        current = null;
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        var dead = Crew.All(c => c.IsDead || c.Removed);
        // Also when the very first volley, the one taken for a stray, was enough.
        if ((war || warnedAt > 0 && Timing.TotalTime - warnedAt < 120) && (dead || Flooding(Sub) > 0.6f)) Sunk(dead);
        if (dead) { Done = true; return; }
        if (war)
        {
            // Its crew fights by the game's own ship orders. Over once we are far away.
            if (Mechanic.DistanceToHull(us, Sub.WorldPosition) > 25000
                && Character.CharacterList.Where(c => c.IsPlayer && !c.IsDead).All(c => Vector2.Distance(c.WorldPosition, Sub.WorldPosition) > 25000)) Hide();
            return;
        }
        CrewOrdersOff();
        ArmTurrets();
        Care();
        Greet(us);
        if (PassBy(us)) return;
        if (Travel() || Timing.TotalTime - started > 1500) Depart();
    }

    /// <summary>The small ones have no reactor: their batteries last the whole way.</summary>
    private void Care()
    {
        if (Timing.TotalTime < nextCare) return;
        nextCare = Timing.TotalTime + 10;
        if (Item.ItemList.Any(i => i.Submarine == Sub && i.GetComponent<Reactor>() is not null)) return;
        foreach (var item in Item.ItemList)
            if (item.Submarine == Sub && item.GetComponent<PowerContainer>() is { } battery) battery.Charge = battery.GetCapacity();
    }

    /// <summary>
    /// We are in its way: over us or under us, whichever is open water; neither — it waits a minute and a half, then goes on along the
    /// passage. True while it steers round us.
    /// </summary>
    private bool PassBy(Submarine us)
    {
        var way = Math.Sign(Rkkf.EndOfLevel().X - Rkkf.StartOfLevel().X);
        if (way == 0) way = 1;
        var halfW = (us.Borders.Width + Sub.Borders.Width) / 2f;
        var halfH = (us.Borders.Height + Sub.Borders.Height) / 2f;
        var off = us.WorldPosition - Sub.WorldPosition;
        var ahead = off.X * way;
        if (ahead < -halfW - 300 || ahead > halfW + 2500 || Math.Abs(off.Y) > halfH + 1500) { blockedSince = -1; return false; }
        foreach (var side in off.Y <= 0 ? new[] { 1, -1 } : new[] { -1, 1 })
        {
            var y = us.WorldPosition.Y + side * (halfH + 500);
            var beside = new Vector2(Sub.WorldPosition.X, y);
            var past = new Vector2(us.WorldPosition.X + way * (halfW + 600), y);
            // Already level with that lane, only what is ahead matters.
            var inLane = (Sub.WorldPosition.Y - us.WorldPosition.Y) * side > halfH + 200;
            if (!inLane && !Cover.Open(Sub.WorldPosition, beside, 0) || !Cover.Open(beside, past, 0)
                || !Cover.Open(beside + new Vector2(0, side * Sub.Borders.Height / 2f), past + new Vector2(0, side * Sub.Borders.Height / 2f), 0)) continue;
            blockedSince = -1;
            HoldAt(inLane ? new Vector2(Sub.WorldPosition.X + way * 2500, y) : beside);
            return true;
        }
        if (blockedSince < 0) blockedSince = Timing.TotalTime;
        if (Timing.TotalTime - blockedSince > 90) return false;
        Tell("Дайте дорогу, тут не разойтись. Ждём, пока отойдёте.", "way", 60);
        HoldAt(Sub.WorldPosition);
        return true;
    }

    // ---------------------------------------------------------------- the radio

    private static readonly string[] Hails =
    [
        "Вижу вас совсем рядом. Идём своим курсом, держите дистанцию.",
        "Эй, на «{0}»! Не прижимайтесь, у нас обшивка не казённая.",
        "«{0}», привет. Мы мимо, нам от вас ничего не нужно.",
        "Мирное судно, идём к следующей станции. Разойдёмся бортами и забудем друг о друге.",
        "Обычный рейс, никого не трогаем. И вы нас не трогайте.",
        "«{0}», вижу ваши орудия. Надеюсь, смотрят они не на нас.",
        "Тесновато тут вдвоём. Проходим и не задерживаемся.",
        "Мы ни за Коалицию, ни за сепаратистов. Просто работаем. Счастливого пути.",
    ];

    /// <summary>A line when we come right up to it, another if we hang about: three at most.</summary>
    private void Greet(Submarine us)
    {
        if (hails >= 3 || Timing.TotalTime - lastHail < 150 || Mechanic.DistanceToHull(us, Sub.WorldPosition) - Sub.Borders.Width / 2f > Close) return;
        lastHail = Timing.TotalTime;
        Tell(string.Format(Hails[random.Next(Hails.Length)], Ustav.CallSign(us)), $"hail{hails++}", 30);
    }

    private void Tell(string text, string key, float pause)
    {
        if (Commander is not { } cmd) return;
        if (Ustav.Radio(cmd, $"[К1] «{Name}», {cmd.Name}: {text}", 1, identifier: $"ntcslogistics.passer.{key}".ToIdentifier(), minDurationBetweenSimilar: pause))
            Ustav.Banner($"«{Name}»: {text}");
    }

    // ---------------------------------------------------------------- struck

    protected override void OnCrewHurt(Character attacker, Character victim)
    {
        if (!victim.IsDead) Struck(attacker, $"ранен {victim.Name}");
    }

    /// <summary>Hull against hull (nobody's shot, and we are right there): a word, no fight.</summary>
    private void Bumped()
    {
        if (war || Timing.TotalTime - bumpedAt < 60 || Submarine.MainSub is not { } us || us.Velocity.Length() + Sub.Velocity.Length() < 0.3f) return;
        var off = us.WorldPosition - Sub.WorldPosition;
        if (Math.Abs(off.X) > (us.Borders.Width + Sub.Borders.Width) / 2f + 200 || Math.Abs(off.Y) > (us.Borders.Height + Sub.Borders.Height) / 2f + 200) return;
        bumpedAt = Timing.TotalTime;
        Tell("Смотрите, куда прёте! Вы нам борт помяли!", "bump", 60);
    }

    private void Struck(Character attacker, string why)
    {
        if (war || Done) return;
        var now = Timing.TotalTime;
        // A bot shooting at a monster beside them: the first volley is taken for a stray one.
        if (attacker.IsBot && (warnedAt < 0 || now - warnedAt < 8))
        {
            if (warnedAt < 0)
            {
                warnedAt = now;
                Tell("Вы по нам попали! Ещё один выстрел — откроем ответный огонь!", "warn", 30);
                Print($"«{Name}»: попадание с нашей лодки ({attacker.Name}) — предупреждение", null);
            }
            return;
        }
        war = true;
        Tell("По нам открыли огонь! К орудиям, отвечаем!", "fire", 30);
        TurnHostile();
        Print($"«{Name}» отбивается от нас — {why} ({attacker.Name})", null);
    }

    /// <summary>Sunk, or its crew dead, after we struck it: every faction hears of it.</summary>
    private void Sunk(bool dead)
    {
        if (blamed) return;
        blamed = true;
        var factions = GameMain.GameSession?.Campaign?.Factions;
        if (factions is not null)
            foreach (var f in factions) f.Reputation?.AddReputation(-Penalty);
        var what = dead ? "экипаж погиб" : "подлодка затоплена";
        Ustav.Banner($"Мирная подлодка «{Name}»: {what} по нашей вине." + (factions is null ? "" : $" Репутация у всех фракций: −{Penalty:0}."));
        Rkkf.Log($"мирная подлодка «{Name}»: {what} по нашей вине{(factions is null ? "" : $" — репутация у всех фракций −{Penalty:0}")}", Color.OrangeRed);
    }

    // ---------------------------------------------------------------- arms

    /// <summary>One sort of gun for the whole crew — revolvers, submachine guns or shotguns — or whatever each could get.</summary>
    private void ArmCrew()
    {
        var kits = new[] { ("revolver", "revolverround", 12), ("smg", "smgmagazine", 2), ("shotgun", "shotgunshell", 10) };
        var pick = random.Next(4);
        foreach (var c in Crew.Where(c => !c.IsDead && c.Inventory is not null))
        {
            var (gun, ammo, count) = kits[pick < 3 ? pick : random.Next(3)];
            if (!ItemPrefab.Prefabs.TryGet(gun.ToIdentifier(), out var gunPrefab) || !ItemPrefab.Prefabs.TryGet(ammo.ToIdentifier(), out var ammoPrefab)) continue;
            // The game's captain and guards come with a revolver of their own.
            if (c.Inventory.FindItemByIdentifier(gunPrefab.Identifier, recursive: true) is null) Entity.Spawner?.AddItemToSpawnQueue(gunPrefab, c.Inventory);
            for (var i = 0; i < count; i++) Entity.Spawner?.AddItemToSpawnQueue(ammoPrefab, c.Inventory);
        }
        Print($"«{Name}»: {Crew.Count} чел., оружие — {(pick < 3 ? kits[pick].Item1 : "разное")}", null);
    }

    /// <summary>
    /// The game puts shells only into the players' own sub and into its own enemy subs: a player's sub in an encounter comes with empty guns.
    /// Every loader gets the plainest ammunition it takes.
    /// </summary>
    private void LoadGuns()
    {
        var loaders = Item.ItemList.Where(i => i.Submarine == Sub && i.GetComponent<Turret>() is not null).SelectMany(i => i.linkedTo).OfType<Item>()
            .Where(l => l.GetComponent<ItemContainer>() is not null && l.OwnInventory is not null && !l.Prefab.Identifier.Value.Contains("depthcharge")).Distinct().ToList();
        foreach (var loader in loaders)
        {
            if (loader.OwnInventory.AllItems.Any(i => i.Condition > 0)) continue;
            var shell = ItemPrefab.Prefabs.Where(p => p.DefaultPrice is { Price: > 0 } && !p.Tags.Contains("nuclearexplosive".ToIdentifier())
                && loader.OwnInventory.CanProbablyBePut(p)).OrderBy(p => p.DefaultPrice!.Price).FirstOrDefault();
            if (shell is null) continue;
            for (var i = 0; i < Math.Min(loader.OwnInventory.Capacity, 6); i++) Entity.Spawner?.AddItemToSpawnQueue(shell, loader.OwnInventory, spawnIfInventoryFull: false);
        }
    }
}
