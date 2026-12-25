using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Clearing a site by security: a wreck (with a living Thalamus too), an alien ruin, a beacon station, an outpost held by enemies.
/// Ordered by a player with a single revolver round handed to a security bot, or to the captain bot away from a peaceful outpost (at one
/// it is the <see cref="Storm"/>); a second round is the recall. The captain bot orders it himself, once a site a round, when the sub
/// lies still within 80 m of a site with enemies in it.
/// The group: every fit officer (all but one, who stays at the guns, when there are three or more), armed from the sub's stores with rounds, a
/// spare oxygen tank and something to force doors with. They set out together, fight what is hostile there, force the shut doors of a
/// wreck or station on their way, destroy the Thalamus's brain, bring out their fallen, and come home. A man badly hurt or low on air
/// goes home by himself. What nobody can get to is left after a while, and said so. The sub waits for them.
/// </summary>
internal static class Sweep
{
    private const float Interval = 2;
    private const float OrderRange = 25000, CaptainRange = 8000;
    private const float MaxSeconds = 900, MusterSeconds = 75;

    internal static Submarine? Site { get; private set; }
    internal static bool Active => Site is not null;
    /// <summary>The group sets out (everyone ready, or the wait is over).</summary>
    internal static bool Go { get; private set; }
    internal static bool Recalled { get; private set; }

    private static readonly HashSet<Character> team = new();
    private static readonly HashSet<Submarine> done = new();
    /// <summary>Enemies (or the brain) nobody got to: until when they are left alone, and how often it failed.</summary>
    private static readonly Dictionary<Entity, (double At, int Fails)> passed = new();
    private static float timer, captainTimer, elapsed, clearFor;
    private static double orderAt = -10;
    private static int startFoes;
    private static bool hadBrain, entered;
    private static Action<string, Color?> log = (_, _) => { };

    internal static void Reset()
    {
        Site = null;
        Go = Recalled = false;
        team.Clear();
        done.Clear();
        passed.Clear();
        orderAt = -10;
        timer = captainTimer = elapsed = clearFor = 0;
    }

    // ---------------------------------------------------------------- sites

    internal static bool Ruin(Submarine s) => s.Info is { Type: SubmarineType.Ruin };
    private static bool OnFoot(Submarine s) => Submarine.MainSub is { } sub && sub.IsConnectedTo(s);

    internal static Item? Brain(Submarine s) => s.WreckAI is { IsAlive: true, Config: { } config }
        ? Item.ItemList.FirstOrDefault(i => i.Submarine == s && i.HasTag(config.Brain.ToIdentifier()) && !i.Removed && i.Condition > 0) : null;

    internal static IEnumerable<Character> Foes(Submarine s) => Character.CharacterList.Where(c => c.Submarine == s && c.IsHostile() && !c.IsIncapacitated);

    /// <summary>An outpost in enemy hands: enemies there and nobody peaceful. (One bandit at a living outpost is not a site.)</summary>
    internal static bool Held(Submarine s) => Foes(s).Any() && !Character.CharacterList.Any(c => c.Submarine == s && c.IsHuman && !c.IsDead
        && c.TeamID == CharacterTeamType.FriendlyNPC && !c.IsHostile() && c.CampaignInteractionType != CampaignMode.InteractionType.None);

    /// <summary>Another mod's own order (Crew Initiative has its officers' sorties too): two minds would pull the man apart.</summary>
    private static bool OthersOrder(Character c) => c.CurrentOrders?.Any(o => o.Prefab?.ContentPackage?.Name.Contains("Crew Initiative", StringComparison.OrdinalIgnoreCase) == true) == true;

    private static bool IsSite(Submarine s) => !s.Removed && s != Submarine.MainSub
        && (s.Info is { Type: SubmarineType.Wreck or SubmarineType.Ruin or SubmarineType.BeaconStation }
            || s.Info is { IsOutpost: true } && Held(s));

    private static string NameOf(Submarine s) => s.WreckAI is { IsAlive: true } ? "Таламус" : s.Info.Type switch
    {
        SubmarineType.Wreck => "обломки",
        SubmarineType.Ruin => "руины",
        SubmarineType.BeaconStation => "маяк",
        _ => "аванпост",
    };

    private static Submarine? Nearest(float range, Func<Submarine, bool> fits) => Submarine.MainSub is not { } sub ? null : Submarine.Loaded
        .Where(s => IsSite(s) && (OnFoot(s) || Gap(sub, s) < range) && fits(s)).OrderBy(s => OnFoot(s) ? 0 : 1).ThenBy(s => Gap(sub, s)).FirstOrDefault();

    /// <summary>Between the two hulls, not their middles.</summary>
    private static float Gap(Submarine a, Submarine b)
    {
        var box = b.Borders;
        var near = new Vector2(Math.Clamp(a.WorldPosition.X, b.WorldPosition.X - box.Width / 2f, b.WorldPosition.X + box.Width / 2f),
            Math.Clamp(a.WorldPosition.Y, b.WorldPosition.Y - box.Height / 2f, b.WorldPosition.Y + box.Height / 2f));
        return Mechanic.DistanceToHull(a, near);
    }

    // ---------------------------------------------------------------- orders

    /// <summary>A player's revolver round in an officer's or the captain's inventory: go, or (with a sweep on) come back.</summary>
    internal static void OnHandover(Character giver, Character bot)
    {
        // A stack of rounds comes one by one: all of them are one order.
        var again = Timing.TotalTime - orderAt < 4;
        orderAt = Timing.TotalTime;
        if (again) return;
        void Say(string text) => bot.Report(text, channel: Channel.Guard, identifier: "ntcslogistics.sweep.answer".ToIdentifier(), minDurationBetweenSimilar: 3);
        if (Active) { Recall($"приказ {giver.Name}"); return; }
        if (Storm.Active) { Say("Сначала закончим штурм."); return; }
        var site = Nearest(OrderRange, s => Foes(s).Any() || Brain(s) is not null) ?? Nearest(OrderRange, _ => true);
        if (site is null)
        {
            Say(Outpost.Docked() ? "Врагов на аванпосте нет. Штурм мирного — только через капитана." : $"Зачищать нечего: в {OrderRange / 100:0} м ни обломков, ни руин, ни станций.");
            return;
        }
        if (Start(site, $"приказ {giver.Name}", bot) is { } why) Say($"Не выйдет: {why}.");
    }

    internal static string FromConsole(string verb)
    {
        if (verb == "stop") return Active ? Recall("приказ из консоли") : "зачистки нет";
        if (Active) return "зачистка уже идёт";
        var site = Nearest(OrderRange, s => Foes(s).Any() || Brain(s) is not null) ?? Nearest(OrderRange, _ => true);
        return site is null ? "рядом нет ни обломков, ни руин, ни станций" : Start(site, "команда из консоли", null) ?? "зачистка начата";
    }

    /// <summary>Null when it started, else why not.</summary>
    private static string? Start(Submarine site, string why, Character? leader, int least = 1)
    {
        if (Submarine.MainSub is not { } sub) return "нет подлодки";
        var foot = OnFoot(site);
        if (!foot)
        {
            if (sub.Velocity.Length() > 1.5f) return "лодка на ходу, сначала остановимся";
            var depth = Math.Max(Level.Loaded?.GetRealWorldDepth(sub.WorldPosition.Y) ?? 0, Level.Loaded?.GetRealWorldDepth(site.WorldPosition.Y) ?? 0);
            var best = Item.ItemList.Where(i => !i.Removed && Shop.Aboard(i, sub)).Select(i => i.GetComponent<Wearable>()?.PressureProtection ?? 0).DefaultIfEmpty(0).Max();
            if (best < depth) return $"там {depth:0} м, а лучший скафандр держит {best:0} м";
        }
        var fit = Security.Bots().Where(b => b.Submarine is not null && (b.Submarine == sub || foot) && !Hurt(b) && b.AIController is HumanAIController
                && !Rescuing(b) && !OthersOrder(b) && (foot || !Morale.AfraidOutside(b)))
            .OrderBy(b => b == leader ? 0 : 1).ThenBy(SecurityTeam.GuardRank).ToList();
        // Everyone goes but one, who stays at the guns (the last in the order, a gunner); of two both go: nobody is sent alone. When a
        // healthy man stays anyway (afraid of the water, under another mod's order), he is the one.
        var stays = Security.Bots().Any(b => b.Submarine == sub && !fit.Contains(b) && !Hurt(b) && !Rescuing(b));
        if (fit.Count >= 3 && !stays) fit.RemoveAt(fit.Count - 1);
        if (fit.Count < least || fit.Count == 0) return fit.Count == 0 ? "нет годных бойцов СБ" : $"бойцов мало ({fit.Count})";

        Site = site;
        Go = Recalled = entered = false;
        elapsed = clearFor = timer = 0;
        passed.Clear();
        team.Clear();
        done.Add(site);
        startFoes = Foes(site).Count();
        hadBrain = Brain(site) is not null;
        foreach (var b in fit)
        {
            team.Add(b);
            if (b.CurrentOrders?.FirstOrDefault(o => o.OrderGiver is null && o.Identifier != "dismissed") is { } post)
                b.SetOrder(post.GetDismissal(), isNewOrder: true, speak: false, force: true);
            Equip(b, foot);
            var manager = ((HumanAIController)b.AIController).ObjectiveManager;
            manager.AddObjective(new SweepObjective(b, manager, site, foot));
        }
        var known = hadBrain ? "Внутри живой Таламус: цель — мозг." : startFoes > 0 ? $"Противник: {startFoes}." : "Противник не замечен, осмотреть.";
        (Captain.Bot() ?? fit[0]).Report($"СБ, зачистка: {NameOf(site)}. {known} Группа: {string.Join(", ", fit.Select(b => b.Name))}.",
            channel: Channel.Guard, identifier: "ntcslogistics.sweep.start".ToIdentifier(), minDurationBetweenSimilar: 5);
        log($"зачистка: {NameOf(site)} «{site.Info.Name}» ({why}), бойцов {fit.Count}, врагов {startFoes}{(hadBrain ? ", живой Таламус" : "")}", Color.OrangeRed);
        return null;
    }

    private static string Recall(string why)
    {
        if (!Recalled)
        {
            Recalled = true;
            (Captain.Bot() ?? team.FirstOrDefault(b => !b.IsDead))?.Report($"СБ, отбой зачистки: {why}. Всем на борт.", channel: Channel.Guard,
                identifier: "ntcslogistics.sweep.back".ToIdentifier(), minDurationBetweenSimilar: 5);
            log($"зачистка: отход — {why} ({elapsed / 60:0.#} мин)", Color.OrangeRed);
        }
        return $"отбой зачистки — {why}";
    }

    // ---------------------------------------------------------------- the group

    internal static bool Hurt(Character c) => c.HealthPercentage < 50 || c.Bleeding > 20;
    private static bool Rescuing(Character c) => c.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.Any(o => o is RescueObjective { IsCompleted: false, Abandon: false });

    /// <summary>What he needs, from the sub's stores into his pockets: a gun with rounds, a door tool, a spare tank for the water.</summary>
    private static void Equip(Character bot, bool foot)
    {
        Storm.Arm(bot);
        if (!HasPry(bot)) Draw(bot, IsPry);
        if (!foot && bot.Inventory.FindItem(FullTank, recursive: false) is null) Draw(bot, FullTank);
    }

    private static bool FullTank(Item i) => i.HasTag("oxygensource".ToIdentifier()) && i.ConditionPercentage > 90 && i.GetComponent<Holdable>() is not null;
    private static bool IsPry(Item i) => i.HasTag("dooropeningtool".ToIdentifier()) || i.HasTag("crowbaritem".ToIdentifier());
    internal static bool HasPry(Character c) => c.Inventory?.FindItem(IsPry, recursive: true) is not null;

    private static void Draw(Character bot, Func<Item, bool> what)
    {
        if (Submarine.MainSub is not { } sub) return;
        var item = Item.ItemList.Where(i => !i.Removed && i.Submarine is { Info.IsPlayer: true } s && (s == sub || sub.IsConnectedTo(s)) && what(i)
                && i.GetRootInventoryOwner() is not Character && !i.IgnoreByAI(bot) && i.HasAccess(bot)
                // Not out of a suit on its rack: whoever takes that suit needs the air.
                && (i.Container is null || i.Container.GetComponent<Wearable>() is null))
            .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, bot.WorldPosition)).FirstOrDefault();
        if (item is not null) bot.Inventory.TryPutItem(item, bot, CharacterInventory.AnySlot);
    }

    /// <summary>He could not get to it: left alone for a minute, for good after three times.</summary>
    internal static void Pass(Entity target)
    {
        var fails = passed.TryGetValue(target, out var p) ? p.Fails + 1 : 1;
        passed[target] = (Timing.TotalTime, fails);
    }

    internal static bool Passed(Entity target) => passed.TryGetValue(target, out var p) && (p.Fails >= 3 || Timing.TotalTime < p.At + 60);
    /// <summary>Just tried and failed: one who stands right before him is fought again after 8 s even when nobody goes for him any more.</summary>
    internal static bool JustPassed(Entity target) => passed.TryGetValue(target, out var p) && Timing.TotalTime < p.At + 8;
    private static bool GivenUp(Entity target) => passed.TryGetValue(target, out var p) && p.Fails >= 3;

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        log = print;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (!Active) { CaptainsOrder(); return; }
        elapsed += Interval;

        var site = Site!;
        if (site.Removed || Submarine.MainSub is not { } sub) { Finish(); return; }
        team.RemoveWhere(b => b.Removed);
        var up = team.Where(b => !b.IsDead && !b.IsIncapacitated).ToList();
        var fighting = up.Where(b => Job(b) is { Leaving: false }).ToList();

        if (!Go && (fighting.All(b => Job(b)!.Ready) || elapsed > MusterSeconds))
        {
            Go = true;
            if (fighting.Count > 0)
                fighting[0].Report(OnFoot(site) ? "Группа готова. Заходим." : "Группа готова. Шлюз — на выход.", channel: Channel.Guard,
                    identifier: "ntcslogistics.sweep.go".ToIdentifier(), minDurationBetweenSimilar: 10);
        }

        // The fallen out there: the nearest man with no enemy in sight brings him home.
        foreach (var down in team.Where(b => b.IsIncapacitated && !b.IsDead && b.Submarine != sub && b.SelectedBy is null).ToList())
        {
            if (Character.CharacterList.Any(c => c.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is RescueObjective { IsCompleted: false, Abandon: false } r && r.Target == down))) continue;
            var mate = up.Where(b => b.Submarine != sub && !Rescuing(b) && !SweepObjective.EnemyInSight(b)).OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, down.WorldPosition)).FirstOrDefault();
            if (mate?.AIController is not HumanAIController ai) continue;
            ai.ObjectiveManager.AddObjective(new RescueObjective(mate, ai.ObjectiveManager, down, Logistics.FindMedbay(mate), log));
            mate.Report($"{down.Name} ранен, выношу!", channel: Channel.Guard, identifier: $"ntcslogistics.sweep.carry.{down.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
        }

        if (!Recalled)
        {
            var foes = Foes(site).ToList();
            var brain = Brain(site);
            var left = foes.Count(f => !GivenUp(f)) + (brain is not null && !GivenUp(brain) ? 1 : 0);
            if (up.Any(b => b.Submarine == site)) entered = true;
            // Quiet for 10 s and the rooms looked through (or found shut): nothing left to do there.
            clearFor = left == 0 && Go && fighting.All(b => Job(b)!.Looked) ? clearFor + Interval : 0;
            if (fighting.Count == 0) Recall(up.Count == 0 ? "группа выбита" : "все отходят");
            else if (up.Count * 2 < team.Count) Recall("большие потери");
            else if (elapsed > MaxSeconds) Recall("вышло время");
            else if (!OnFoot(site) && sub.Velocity.Length() * 3.6f > MiningObjective.LeaveSpeedKmh) Recall("лодка уходит");
            else if (clearFor >= 10)
            {
                var stuck = foes.Count + (brain is not null ? 1 : 0);
                Recall(!entered ? "внутрь не попасть" : stuck == 0 ? "чисто" : brain is not null ? "до мозга Таламуса не добраться" : $"до оставшихся ({stuck}) не добраться");
            }
        }
        if (Recalled && team.All(b => b.IsDead || Job(b) is null && !Rescuing(b) || b.Submarine == sub && Job(b) is null)) Finish();
        else if (Recalled && elapsed > MaxSeconds + 300) Finish();
    }

    private static SweepObjective? Job(Character b) => b.AIController is HumanAIController ai
        ? ai.ObjectiveManager.Objectives.OfType<SweepObjective>().FirstOrDefault(o => !o.IsCompleted && !o.Abandon) : null;

    private static void Finish()
    {
        var dead = team.Count(b => b.IsDead);
        log($"зачистка окончена: {elapsed / 60:0.#} мин, погибло {dead} из {team.Count}, врагов было {startFoes}{(hadBrain ? $", Таламус {(Site is { Removed: false } s && s.WreckAI is { IsAlive: true } ? "жив" : "уничтожен")}" : "")}", Color.OrangeRed);
        foreach (var b in team)
            if (b.AIController is HumanAIController ai) ai.ObjectiveManager.Objectives.RemoveAll(o => o is SweepObjective);
        Site = null;
        Go = Recalled = false;
        team.Clear();
        passed.Clear();
    }

    /// <summary>The captain bot's own order: the sub lies still by a site with enemies; for a Thalamus only with three officers or more.</summary>
    private static void CaptainsOrder()
    {
        captainTimer += Interval;
        if (captainTimer < 6) return;
        captainTimer = 0;
        if (Captain.Bot() is not { } captain || Storm.Active || Submarine.MainSub is not { } sub || sub.Velocity.Length() > 0.5f || Navigator.Approaching || Rkkf.HoldUs) return;
        var site = Nearest(CaptainRange, s => !done.Contains(s) && (Foes(s).Any() || Brain(s) is not null));
        if (site is null) return;
        // First what threatens the sub itself: monsters at the hull, leaks.
        if (SubCache.GetHostiles().Any(c => c.Submarine != site && Mechanic.DistanceToHull(sub, c.WorldPosition) < 4000)) return;
        if (SubCache.GetOuterGaps(sub).Any(g => Leaks.Real(g, sub))) return;
        if (Start(site, $"приказ капитана {captain.Name}", null, least: Brain(site) is not null ? 3 : 2) is { } why)
            log($"зачистка: капитан не посылает СБ — {why}", null);
    }

    internal static IEnumerable<string> Describe()
    {
        if (!Active)
        {
            yield return "зачистки нет (дай СБ-боту револьверный патрон или: ntcslog sweep start)";
            if (Submarine.MainSub is { } sub)
                foreach (var s in Submarine.Loaded.Where(IsSite))
                    yield return $"  {NameOf(s)} «{s.Info.Name}»: {(OnFoot(s) ? "пристыкованы" : $"{Gap(sub, s) / 100:0} м")}, врагов {Foes(s).Count()}{(Brain(s) is not null ? ", живой Таламус" : "")}";
            yield break;
        }
        yield return $"зачистка: {NameOf(Site!)}, {elapsed / 60:0.#} мин, врагов {Foes(Site!).Count()}{(Recalled ? ", отход" : Go ? "" : ", сбор")}";
        foreach (var b in team) yield return $"  {b.Name}: {(b.IsDead ? "погиб" : b.IsIncapacitated ? "без сознания" : Job(b)?.Doing ?? "дома")}";
    }
}

/// <summary>One officer in a <see cref="Sweep"/>.</summary>
internal sealed class SweepObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics sweep".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    /// <summary>He keeps thinking while he walks or fights (hurt, air, an enemy in sight, the recall).</summary>
    protected override bool ConcurrentObjectives => true;
    /// <summary>The suit stays on in dry rooms: waiting for the others and inside the wreck.</summary>
    public override bool KeepDivingGearOn => !foot;

    private const float Sight = 1200, BrainReach = 450;
    private const float PrySeconds = 8, BareSeconds = 25;

    private readonly Submarine site;
    private readonly bool foot;
    private AIObjectiveGoTo? go;
    private AIObjectiveCombat? combat;
    private AIObjectiveFindDivingGear? getSuit;
    private Entity? goal;
    private Door? door;
    private readonly HashSet<Door> forced = new();
    private readonly Queue<Hull> look = new();
    private bool lookPlanned;
    private float pry, fight, brainTimer, trip, think;
    private Item? brain;
    private int shots, homeFails;

    internal bool Ready { get; private set; }
    /// <summary>Has nothing left to look at (with no known enemies he walks a few rooms first).</summary>
    internal bool Looked => lookPlanned && look.Count == 0;
    internal bool Leaving { get; private set; }
    internal string Doing { get; private set; } = "собирается";

    internal SweepObjective(Character character, AIObjectiveManager manager, Submarine site, bool foot) : base(character, manager, priorityModifier: 1)
    {
        this.site = site;
        this.foot = foot;
        // An enemy out of reach or a way not found ends that step, not the whole sortie.
        AbandonWhenCannotCompleteSubObjectives = false;
    }

    private bool Safe => character.CurrentHull is null || character.CurrentHull.WaterPercentage > 50 || character.Submarine == site && !foot
        ? Mechanic.SafeOutside(character) : !character.IsLowInOxygen;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 86;
        return Priority;
    }

    /// <summary>
    /// The game's "find safety" does not know this errand and would pull him home from every flooded room (its priority grows with
    /// every frame there). While his suit and air are good it is held down, as the game's own fights do; when not, it takes over.
    /// </summary>
    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (Priority > 0 && character.Submarine != Submarine.MainSub && Safe && objectiveManager.GetObjective<AIObjectiveFindSafety>() is { } safety) safety.Priority = 0;
    }

    protected override bool CheckObjectiveState() => !Abandon && IsCompleted;

    private static IEnumerable<Character> InSight(Character c) => Character.CharacterList.Where(f => f.IsHostile() && !f.IsIncapacitated
        && Vector2.DistanceSquared(f.WorldPosition, c.WorldPosition) < Sight * Sight && c.CanSeeTarget(f));
    internal static bool EnemyInSight(Character c) => InSight(c).Any();

    private int Air()
    {
        if (foot) return 100;
        var suit = character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) ?? character.Inventory.GetItemInLimbSlot(InvSlotType.Head);
        return suit?.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier())) is { } tank ? (int)tank.ConditionPercentage : 0;
    }

    /// <summary>A spare tank for the spent one in the suit.</summary>
    private void ChangeTank()
    {
        if ((character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) ?? character.Inventory.GetItemInLimbSlot(InvSlotType.Head))?.OwnInventory is not { } suit) return;
        if (suit.AllItems.FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier())) is not { } old) return;
        var spare = character.Inventory.FindItem(i => i.HasTag("oxygensource".ToIdentifier()) && i.ConditionPercentage > 60 && i.ParentInventory == character.Inventory, recursive: false);
        if (spare is null) return;
        old.Drop(character);
        suit.TryPutItem(spare, character);
    }

    private bool AtBrain => brain is { Removed: false, Condition: > 0 } && character.CurrentHull is not null && character.CurrentHull == brain.CurrentHull
        && Vector2.Distance(character.WorldPosition, brain.WorldPosition) < BrainReach;

    private void Leave(string why)
    {
        if (Leaving) return;
        Leaving = true;
        Drop();
        if (!Sweep.Recalled) character.Report($"Отхожу на борт: {why}.", channel: Channel.Guard, identifier: "ntcslogistics.sweep.leave".ToIdentifier(), minDurationBetweenSimilar: 20);
    }

    private void Drop()
    {
        if (go is not null) RemoveSubObjective(ref go);
        if (combat is not null) RemoveSubObjective(ref combat);
        goal = null;
    }

    protected override void Act(float deltaTime)
    {
        var home = Submarine.MainSub;
        if (home is null || site.Removed) { Abandon = true; return; }
        if (!Leaving && (Sweep.Recalled || !Sweep.Active)) Leave("отбой");
        if (!Leaving && Sweep.Go && character.Submarine != home)
        {
            if (Sweep.Hurt(character)) Leave("ранен");
            else if (Air() < 25) { ChangeTank(); if (Air() < 25) Leave($"кислород {Air()}%"); }
        }
        if (Leaving) { GoHome(home); return; }

        // Ready: a suit for the water, then wait for the others.
        if (getSuit is not null) return;
        if (!foot && !Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                onCompleted: () => RemoveSubObjective(ref getSuit),
                onAbandon: () => { RemoveSubObjective(ref getSuit); character.Report("Скафандра на эту глубину нет — остаюсь.", channel: Channel.Guard); Abandon = true; }))) return;
        Ready = true;
        if (!Sweep.Go) { Doing = "готов, ждёт группу"; return; }

        // An enemy in sight comes before everything.
        if (combat is not null)
        {
            Doing = "ведёт бой";
            fight += deltaTime;
            if (combat.Enemy is { } foe && (foe.Removed || foe.IsDead || foe.IsIncapacitated)) { RemoveSubObjective(ref combat); return; }
            if (fight > 40 && !character.CanSeeTarget(combat.Enemy)) { Sweep.Pass(combat.Enemy); RemoveSubObjective(ref combat); }
            return;
        }
        // Every frame: the door, the shooting. The rest of the thinking (it looks over all creatures and items) 3 times a second.
        think -= deltaTime;
        if (think > 0)
        {
            if (door is not null) Force(deltaTime);
            else if (AtBrain) Shoot(brain!, deltaTime);
            return;
        }
        think = 0.33f;
        if (InSight(character).Where(f => !Sweep.JustPassed(f)).OrderBy(f => Vector2.DistanceSquared(f.WorldPosition, character.WorldPosition)).FirstOrDefault() is { } enemy)
        {
            Drop();
            door = null;
            fight = 0;
            TryAddSubObjective(ref combat,
                constructor: () => new AIObjectiveCombat(character, enemy, AIObjectiveCombat.CombatMode.Offensive, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref combat),
                onAbandon: () => { RemoveSubObjective(ref combat); Sweep.Pass(enemy); });
            return;
        }

        if (door is not null) { Force(deltaTime); return; }

        trip += 0.33f;   // since he set out for where he goes now
        // The Thalamus dies with its brain, and its cells with it; then whoever is left, the nearest first; then a look round.
        brain = Sweep.Brain(site);
        if (brain is not null && !Sweep.Passed(brain))
        {
            if (AtBrain)
            {
                if (go is not null) RemoveSubObjective(ref go);
                Shoot(brain, deltaTime);
                return;
            }
            Doing = "идёт к мозгу Таламуса";
            Approach(brain, brain.CurrentHull, 120);
            return;
        }
        var next = Sweep.Foes(site).Where(f => !Sweep.Passed(f)).OrderBy(f => Vector2.DistanceSquared(f.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (next is not null)
        {
            Doing = $"идёт к цели: {Ustav.ContactName(next)}";
            Approach(next, next.CurrentHull, 100);
            return;
        }
        if (!lookPlanned)
        {
            lookPlanned = true;
            // Four rooms, spread over the site by their order along it; each man starts from another end.
            var rooms = Hull.HullList.Where(h => h.Submarine == site && h.Rect.Width > 100).OrderBy(h => h.WorldPosition.X * (character.ID % 2 == 0 ? 1 : -1)).ToList();
            for (var i = 0; i < 4 && rooms.Count > 0; i++) look.Enqueue(rooms[Math.Min(rooms.Count - 1, i * rooms.Count / 4)]);
        }
        if (look.Count == 0)
        {
            Doing = "прикрывает";
            // Stands there until the word comes; not left in the open water.
            if (character.Submarine != site && site.GetHulls(false).OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault() is { } door1)
                Approach(door1, door1, 150);
            return;
        }
        var room = look.Peek();
        if (character.CurrentHull == room) { look.Dequeue(); Drop(); return; }
        Doing = $"осматривает: {room.DisplayName}";
        Approach(room, room, 100);
    }

    /// <summary>Walks or swims there by the game's own pathing; when there is no way, looks for the shut door in between.</summary>
    private void Approach(Entity target, Hull? hull, float close)
    {
        if (goal != target)
        {
            Drop();
            goal = target;
            trip = 0;
        }
        if (trip > 120) { Blocked(target, hull); return; }
        if (go is not null) return;
        TryAddSubObjective(ref go,
            constructor: () => new AIObjectiveGoTo((ISpatialEntity)target, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = close, SpeakIfFails = false },
            onCompleted: () =>
            {
                RemoveSubObjective(ref go);
                // There, and still nothing to shoot at: something stands between.
                if (target is Hull h ? character.CurrentHull != h : !character.CanSeeTarget((ISpatialEntity)target)) Blocked(target, hull);
            },
            onAbandon: () => { RemoveSubObjective(ref go); Blocked(target, hull); });
    }

    private void Blocked(Entity target, Hull? hull)
    {
        Drop();
        // An alien ruin's doors are not forced; nor any door of a sub of ours.
        if (hull is not null && !Sweep.Ruin(site) && ShutDoor(hull) is { } shut) { door = shut; pry = 0; trip = 0; return; }
        if (look.Count > 0 && look.Peek() == target) look.Dequeue();
        else Sweep.Pass(target);
    }

    /// <summary>
    /// The first shut door on the cheapest way through the site's rooms to that one, from where he is (or from the water): an open
    /// passage costs its length, a shut door 20 m more. Null when the way is open or there is none.
    /// </summary>
    private Door? ShutDoor(Hull target)
    {
        var outside = new object();
        object from = character.Submarine == site && character.CurrentHull is { } h ? h : outside;
        var cost = new Dictionary<object, float> { [from] = 0 };
        var first = new Dictionary<object, Door?> { [from] = null };
        var queue = new PriorityQueue<object, float>();
        queue.Enqueue(from, 0);
        var links = new Dictionary<object, List<(object To, Gap Gap)>>();
        void Link(object a, object b, Gap g) { (links.TryGetValue(a, out var l) ? l : links[a] = new()).Add((b, g)); }
        foreach (var g in Gap.GapList.Where(g => g.Submarine == site && !g.Removed))
        {
            var rooms = g.linkedTo.OfType<Hull>().ToList();
            if (rooms.Count == 0) continue;
            object other = rooms.Count > 1 ? rooms[1] : outside;
            Link(rooms[0], other, g);
            Link(other, rooms[0], g);
        }
        while (queue.TryDequeue(out var at, out var c))
        {
            if (at == (object)target) return first[at];
            if (c > cost[at] || !links.TryGetValue(at, out var ways)) continue;
            foreach (var (to, gap) in ways)
            {
                var shut = gap.ConnectedDoor is { } d && !d.IsOpen && !d.IsBroken ? d : null;
                if (shut is null && gap.Open < 0.4f) continue;                            // a wall with a crack
                if (shut is not null && (shut.Impassable || forced.Contains(shut))) continue;
                var here = at is Hull a ? a.WorldPosition : character.WorldPosition;
                var price = c + Vector2.Distance(here, gap.WorldPosition) + (shut is null ? 0 : 2000);
                if (cost.TryGetValue(to, out var known) && known <= price) continue;
                cost[to] = price;
                first[to] = first[at] ?? shut;
                queue.Enqueue(to, price);
            }
        }
        return null;
    }

    /// <summary>At the shut door: 8 s with a crowbar or a cutter, 25 s with bare hands; it stays open.</summary>
    private void Force(float deltaTime)
    {
        var d = door!;
        if (d.Item.Removed || d.IsOpen || d.IsBroken) { door = null; return; }
        Doing = "вскрывает дверь";
        trip += deltaTime;
        if (trip > 90) { forced.Add(d); door = null; return; }
        if (Vector2.Distance(character.WorldPosition, d.Item.WorldPosition) > 180)
        {
            if (go is not null) return;
            TryAddSubObjective(ref go,
                constructor: () => new AIObjectiveGoTo(d.Item, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 130, SpeakIfFails = false },
                onCompleted: () => RemoveSubObjective(ref go),
                onAbandon: () => { RemoveSubObjective(ref go); forced.Add(d); door = null; });
            return;
        }
        if (go is not null) RemoveSubObjective(ref go);
        SteeringManager.Reset();
        character.CursorPosition = d.Item.WorldPosition - (character.Submarine?.Position ?? Vector2.Zero);
        if (pry == 0) character.Report("Дверь заперта. Вскрываю.", channel: Channel.Guard, identifier: "ntcslogistics.sweep.door".ToIdentifier(), minDurationBetweenSimilar: 60);
        pry += deltaTime;
        if (pry < (Sweep.HasPry(character) ? PrySeconds : BareSeconds)) return;
        forced.Add(d);
        d.IsJammed = false;
        d.Stuck = 0;
        d.TrySetState(open: true, isNetworkMessage: false, sendNetworkMessage: true);
        if (!d.IsOpen) d.Item.Condition = 0;   // still shut (a controlled door): broken open
        door = null;
    }

    /// <summary>At the brain: his gun into the hands, aimed at it, fired; with nothing to shoot, he cuts it up by hand.</summary>
    private void Shoot(Item brain, float deltaTime)
    {
        Doing = "уничтожает мозг Таламуса";
        character.CursorPosition = brain.WorldPosition - (character.Submarine?.Position ?? Vector2.Zero);
        SteeringManager.Reset();
        HumanAIController.FaceTarget(brain);
        brainTimer += deltaTime;
        var gun = character.Inventory.FindItem(i => i.GetComponent<RangedWeapon>() is { } w && !w.IsEmpty(character) && !Blasts.Forbidden(i)
            && !i.Prefab.Category.HasFlag(MapEntityCategory.Medical), recursive: true) ?? Reloaded();
        if (gun is null)
        {
            // Out of rounds: slowly, with the knife or whatever is at hand (150 points in about 40 s).
            if (brainTimer < 1) return;
            brainTimer = 0;
            brain.Condition -= 4;
            return;
        }
        if (!character.HeldItems.Contains(gun))
        {
            if (!character.Inventory.TryPutItem(gun, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }))
                character.Inventory.TryPutItem(gun, character, new List<InvSlotType> { InvSlotType.RightHand });
            brainTimer = 0;
            return;
        }
        character.SetInput(InputType.Aim, hit: false, held: true);
        if (brainTimer < 0.8f) return;   // the barrel comes round
        // One of ours in the line of fire: wait.
        if (Character.CharacterList.Any(c => c != character && !c.IsDead && c.IsOurCrew() && c.CurrentHull == character.CurrentHull && InLine(c, brain))) return;
        character.SetInput(InputType.Shoot, hit: false, held: true);
        gun.Use(deltaTime, user: character);
        // Thirty seconds of fire and it still lives (the shots do not reach it): by hand.
        if (++shots > 1800) brain.Condition -= deltaTime * 4;
    }

    private bool InLine(Character c, Item target)
    {
        var line = target.WorldPosition - character.WorldPosition;
        var length = line.Length();
        if (length < 1) return false;
        line /= length;
        var to = c.WorldPosition - character.WorldPosition;
        var along = Vector2.Dot(to, line);
        return along > 0 && along < length && (to - line * along).Length() < 60;
    }

    /// <summary>A gun he has rounds for in his pockets, loaded.</summary>
    private Item? Reloaded()
    {
        foreach (var gun in character.Inventory.FindAllItems(i => i.GetComponent<RangedWeapon>() is not null && !Blasts.Forbidden(i) && !i.Prefab.Category.HasFlag(MapEntityCategory.Medical), recursive: true))
        {
            if (gun.GetComponent<ItemContainer>() is not { } mag) continue;
            var fresh = character.Inventory.FindItem(i => i != gun && i.Condition > 0 && mag.CanBeContained(i) && i.Container != gun && !Blasts.BlastAmmo(i.Prefab), recursive: true);
            if (fresh is null) continue;
            foreach (var spent in mag.Inventory.AllItems.Where(i => i.Condition <= 0).ToList()) spent.Drop(character);
            if (mag.Inventory.TryPutItem(fresh, character)) return gun;
        }
        return null;
    }

    private void GoHome(Submarine home)
    {
        Doing = "возвращается";
        if (character.Submarine == home) { IsCompleted = true; return; }
        // Shut in on the way: the same doors.
        if (door is not null) { Force(0.016f); return; }
        if (go is not null) return;
        var hull = Hull.HullList.Where(h => h.Submarine == home).OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (hull is null) { Abandon = true; return; }
        TryAddSubObjective(ref go,
            constructor: () => new AIObjectiveGoTo(hull, character, objectiveManager) { AllowGoingOutside = true, SpeakIfFails = false },
            onCompleted: () => RemoveSubObjective(ref go),
            onAbandon: () =>
            {
                RemoveSubObjective(ref go);
                if (++homeFails < 5) return;
                character.Report("Не могу выбраться, нужна помощь!", channel: Channel.Guard, identifier: "ntcslogistics.sweep.stuck".ToIdentifier(), minDurationBetweenSimilar: 30);
                Abandon = true;
            });
    }

    public override void Reset()
    {
        base.Reset();
        go = null;
        combat = null;
        getSuit = null;
        goal = null;
        door = null;
    }
}
