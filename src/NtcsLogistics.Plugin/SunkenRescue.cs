using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A sinking sub of the RKKF, with a bot for our captain: we come alongside, every officer of the guard goes out for her people, each with a
/// spare suit for the one he brings, the wounded go to our medics, those on their feet swim over themselves; then we all sail on together. For every
/// man who is alive when we dock, the RKKF pays 500 € to the crew's bank. On 30 Dec the Komarik went down a few hundred metres from the Legat with
/// six still on their feet, and she sailed by.
/// Nobody is moved by the mod itself: whoever cannot be reached, or has no suit to cross in, stays, and is named in the log.
/// </summary>
internal static class SunkenRescue
{
    internal const int Reward = 500;
    /// <summary>Hull to hull, 50 m: near enough to send people out.</summary>
    private const float NearEnough = 5000;
    private const double WayLimit = 600, SceneLimit = 720;

    private static RkkfVisit? visit;
    private static double startedAt, sceneAt, nextOrders, homeAt;
    private static bool granted, homeward;
    private static readonly HashSet<RkkfVisit> done = new();
    private static readonly HashSet<Character> saved = new();
    private static readonly HashSet<Character> lost = new();
    private static readonly Dictionary<Character, int> fails = new();
    private static float timer;

    internal static bool Active => visit is not null;
    /// <summary>Her sub, while we are at it.</summary>
    internal static Submarine? Wreck => visit?.Sub;
    internal static string Label => $"спасение «{visit?.Name}»";
    internal static bool OnScene => visit is not null && sceneAt > 0;

    internal static void Reset()
    {
        visit = null;
        done.Clear();
        saved.Clear();
        lost.Clear();
        fails.Clear();
        startedAt = sceneAt = nextOrders = homeAt = 0;
        granted = homeward = false;
        timer = 0;
    }

    private static List<Character> Living(RkkfVisit v) => v.Crew.Where(c => !c.IsDead && !c.Removed && c.Submarine != Submarine.MainSub).ToList();
    private static List<Character> Guard() => Security.Bots().Where(b => !b.IsDead && !b.IsIncapacitated && !b.LockHands && b.AIController is HumanAIController).ToList();
    private static List<Character> Away(Submarine us) => SubCache.GetOurBots().Where(c => !c.IsDead && !c.IsIncapacitated && c.Submarine != us
        && (c.Submarine is null || c.Submarine == visit?.Sub)).ToList();

    /// <summary>From one hull's outline to the other's.</summary>
    internal static float Between(Submarine a, Submarine b)
    {
        static (float L, float R, float T, float B) Box(Submarine s)
        {
            float l = s.WorldPosition.X + s.Borders.X, t = s.WorldPosition.Y + s.Borders.Y;
            return (l, l + s.Borders.Width, t, t - s.Borders.Height);
        }
        var (p, q) = (Box(a), Box(b));
        var dx = Math.Max(0, Math.Max(q.L - p.R, p.L - q.R));
        var dy = Math.Max(0, Math.Max(q.B - p.T, p.B - q.T));
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Twice a second from the visit in play. True while we are at it: her own plan waits, she stays where she is.
    /// Begins when more than half of her is under water, or one man at most is left on his feet, and somebody lives.
    /// </summary>
    internal static bool Run(RkkfVisit v, Submarine us, float flooding)
    {
        var now = Timing.TotalTime;
        if (visit is null)
        {
            if (done.Contains(v) || v.Faction != "rkkf" || v.Silent || v.HoldsUs || Rkkf.Current == Rkkf.Stance.War) return false;
            if (Captain.Bot() is not { IsBot: true } boss || Outpost.Docked() || RkkfVisit.Flooding(us) > 0.35f) return false;
            var alive = Living(v);
            var up = alive.Count(c => !c.IsIncapacitated);
            if (alive.Count == 0 || flooding < 0.5f && up > 1 || Guard().Count == 0) return false;
            visit = v;
            startedAt = now;
            sceneAt = homeAt = nextOrders = 0;
            granted = homeward = false;
            fails.Clear();
            boss.Report($"«{v.Name}» тонет, там {alive.Count} живых. Идём к ним. Вся СБ — готовить скафандры, медикам — ждать раненых.",
                channel: Channel.Command, identifier: "ntcslogistics.sunken".ToIdentifier(), minDurationBetweenSimilar: 60);
            v.Print($"спасение: идём к «{v.Name}» — живых {alive.Count}, на ногах {up}, затоплена на {flooding * 100:0}%, до неё {Between(us, v.Sub) / 100:0} м", Color.Orange);
        }
        if (visit != v) return false;
        v.Stay();
        if (homeward) { Homeward(v, us); return visit == v; }

        // She keeps afloat after all, and nobody of ours has gone yet: her own people manage.
        if (sceneAt <= 0 && flooding < 0.25f && Living(v).Count(c => !c.IsIncapacitated) > 2) { End("справились сами"); return false; }
        if (Living(v).Count == 0) { Turn(v, "живых там больше нет"); return true; }
        if (RkkfVisit.Flooding(us) > 0.45f) { Turn(v, "у самих вода по пояс"); return true; }
        if (sceneAt <= 0)
        {
            if (now - startedAt > WayLimit) { Turn(v, "за десять минут не подошли"); return true; }
            if (Between(us, v.Sub) > NearEnough) return true;
            sceneAt = now;
            Captain.Bot()?.Report($"Мы у «{v.Name}». Вся СБ — за борт, раненых к медикам. Кто там может плыть — плывите к нам!",
                channel: Channel.Command, identifier: "ntcslogistics.sunkenscene".ToIdentifier(), minDurationBetweenSimilar: 60);
            v.Print($"спасение: у борта «{v.Name}», {Between(us, v.Sub) / 100:0} м; выходят {string.Join(", ", Guard().Select(g => g.Name))}", Color.Orange);
        }
        if (!granted) { granted = true; Rkkf.GrantAccess(Guard(), v.Sub); }
        if (now - sceneAt > SceneLimit) { Turn(v, "двенадцать минут прошли"); return true; }
        if (now < nextOrders) return true;
        nextOrders = now + 2;
        if (Orders(v, us)) return true;
        Turn(v, "вывезли всех, до кого добрались");
        return true;
    }

    private static CasualtyObjective? Of(Character c) => (c.AIController as HumanAIController)?.ObjectiveManager.Objectives.OfType<CasualtyObjective>()
        .FirstOrDefault(o => !o.Abandon && !o.IsCompleted);

    /// <summary>A man to each officer; false when there is nobody left to go for.</summary>
    private static bool Orders(RkkfVisit v, Submarine us)
    {
        var guard = Guard();
        var taken = guard.Select(Of).OfType<CasualtyObjective>().Select(o => o.Target).ToHashSet();
        var left = Living(v).Where(c => fails.GetValueOrDefault(c) < 3).ToList();
        foreach (var c in left)
        {
            // On his feet and in a suit that holds the depth: he needs no carrying.
            if (c.IsIncapacitated || !Mechanic.SafeOutside(c) || c.AIController is not HumanAIController own
                || own.ObjectiveManager.Objectives.Any(o => o is EvacuateObjective)) continue;
            own.ObjectiveManager.AddObjective(new EvacuateObjective(c, own.ObjectiveManager, us));
        }
        foreach (var target in left.Where(c => !taken.Contains(c) && c.SelectedBy is null && (c.IsIncapacitated || !Mechanic.SafeOutside(c)))
                     .OrderBy(c => c.IsIncapacitated ? 0 : 1).ThenBy(c => fails.GetValueOrDefault(c)).ThenBy(c => Vector2.DistanceSquared(c.WorldPosition, us.WorldPosition)))
        {
            var officer = guard.Where(g => Of(g) is null && g.SelectedCharacter is null).OrderBy(g => Vector2.DistanceSquared(g.WorldPosition, target.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) break;
            ai.ObjectiveManager.AddObjective(new CasualtyObjective(officer, ai.ObjectiveManager, target, v.Sub, us, v.Print));
            v.Print($"спасение: {officer.Name} — за {target.Name}{(target.IsIncapacitated ? " (без сознания)" : "")}", Color.LightBlue);
        }
        return left.Count > 0;
    }

    internal static void Failed(Character target, string why)
    {
        fails[target] = fails.GetValueOrDefault(target) + 1;
        visit?.Print($"спасение: {target.Name} — {why} (попытка {fails[target]} из 3)", Color.Orange);
    }

    /// <summary>Our own people back aboard, then on our way.</summary>
    private static void Turn(RkkfVisit v, string why)
    {
        homeward = true;
        homeAt = Timing.TotalTime;
        v.Print($"спасение: сворачиваем — {why}", Color.LightBlue);
        foreach (var g in Guard()) if (Of(g) is { } job && g.SelectedCharacter != job.Target) job.CallOff();
    }

    private static void Homeward(RkkfVisit v, Submarine us)
    {
        var away = Away(us);
        if (away.Count > 0 && Timing.TotalTime - homeAt < 240)
        {
            foreach (var c in away)
                // Those in the water the airlock watch (Exits) brings home; from her rooms he has to be sent.
                if (c.Submarine == v.Sub && c.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.Any(o => o is CasualtyObjective or EvacuateObjective or PassExitObjective))
                    ai.ObjectiveManager.AddObjective(new EvacuateObjective(c, ai.ObjectiveManager, us));
            return;
        }
        if (away.Count > 0) v.Print($"спасение: не вернулись — {string.Join(", ", away.Select(c => c.Name))}", Color.OrangeRed);
        var behind = Living(v);
        End($"на борту у нас {saved.Count(c => !c.IsDead && !c.Removed && c.Submarine == us)} чел.{(behind.Count > 0 ? $", остались там — {string.Join(", ", behind.Select(c => c.Name))}" : "")}");
        if (behind.Count == 0) v.GiveUpShip();
    }

    private static void End(string how)
    {
        if (visit is not { } v) return;
        v.Print($"спасение «{v.Name}» окончено: {how}", Color.LightGreen);
        done.Add(v);
        visit = null;
        homeward = false;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        if (Submarine.MainSub is not { } us) return;
        // The last of them died, or she is out of play: nothing to stand by her for.
        if (visit is { } v && (v.Done || Rkkf.Active != v && Rkkf.Other(v) != v && !v.Crew.Any(c => !c.IsDead && !c.Removed)))
        {
            foreach (var g in Guard()) Of(g)?.CallOff();
            End("живых не осталось");
        }
        var from = visit ?? done.LastOrDefault();
        if (from is not null)
            foreach (var c in from.Crew.Where(c => !c.IsDead && !c.Removed && c.Submarine == us && c.CurrentHull is not null && !saved.Contains(c)))
            {
                saved.Add(c);
                print($"спасение: {RkkfVisit.Rank(c)} {c.Name} на борту{(c.IsIncapacitated ? ", без сознания — к медикам" : "")}; довезти живым, {Reward} € ({saved.Count})", Color.LightGreen);
                Captain.Bot()?.Report($"{RkkfVisit.Rank(c)} {c.Name} с «{from.Name}» на борту.{(c.IsIncapacitated ? " Медики, ваш." : "")}", channel: Channel.Medic,
                    identifier: $"ntcslogistics.savedrkkf.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            }
        foreach (var c in saved.Where(c => (c.IsDead || c.Removed) && lost.Add(c)).ToList()) print($"спасение: {c.Name} не дожил до станции — без награды", Color.Orange);
        if (saved.Count > 0 && Level.Loaded is { Type: LevelData.LevelType.LocationConnection } && Outpost.Docked()) Settle();
    }

    /// <summary>For each brought alive.</summary>
    private static void Settle()
    {
        var alive = saved.Where(c => !c.IsDead && !c.Removed && c.Submarine == Submarine.MainSub).ToList();
        saved.Clear();
        lost.Clear();
        if (alive.Count == 0) return;
        var sum = alive.Count * Reward;
        if (GameMain.GameSession?.Campaign is { } campaign) campaign.Bank.Give(sum);
        Rkkf.Log($"спасение: РККФ платит за доставленных живыми — {alive.Count} × {Reward} € = {sum} €: {string.Join(", ", alive.Select(c => c.Name))}", Color.LightGreen);
        Ustav.Banner($"РККФ благодарит экипаж: спасено {alive.Count}, в общий банк {sum} €.");
    }

    /// <summary>An empty location has no station to dock to: paid when the crossing ends there.</summary>
    internal static void OnRoundEnded()
    {
        if (saved.Count > 0 && Submarine.MainSub is { Removed: false } us && (us.AtEndExit || us.AtStartExit)) Settle();
        Reset();
    }
}

/// <summary>
/// One officer for one man of the sunken sub: into a suit himself, a spare one in his hands, out by an airlock, in by hers, the spare suit onto
/// the man, and back with him to our trauma room (or the medbay). Whoever is on his feet once he has the suit swims over by himself.
/// </summary>
internal sealed class CasualtyObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics casualty".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    public override bool KeepDivingGearOn => true;
    public override bool ForceRun => true;
    internal Character Target { get; }

    private const float Limit = 420;
    private readonly Submarine wreck, us;
    private readonly Action<string, Color?> log;
    private AIObjectiveFindDivingGear? getSuit;
    private AIObjectiveContainItem? getTank;
    private AIObjectiveGetItem? getSpare;
    private PassExitObjective? pass;
    private AIObjectiveGoTo? walk;
    private bool tankTried, spareTried, theirsTried, byHand;
    private Item? spare;
    private float elapsed, entering;
    private int grabFails;

    internal CasualtyObjective(Character character, AIObjectiveManager manager, Character target, Submarine wreck, Submarine us, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.wreck = wreck;
        this.us = us;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // As a man of ours lying outside.
        Priority = Abandon || IsCompleted ? 0 : 88;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    /// <summary>The clock runs while he walks and swims too.</summary>
    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        elapsed += deltaTime;
        // A minute and a half at her airlocks: after that the way the game itself finds, the holes in her side included.
        if (character.Submarine is null && character.SelectedCharacter != Target && pass is not null && (entering += deltaTime) > 90) RemoveSubObjective(ref pass);
        if (elapsed > Limit && !Abandon && !IsCompleted) Fail("за семь минут не вытащил");
        else if ((Target.IsDead || Target.Removed) && !IsCompleted) CallOff();
    }

    internal void CallOff()
    {
        LetGo();
        IsCompleted = true;
    }

    private void LetGo()
    {
        if (character.SelectedCharacter == Target) character.DeselectCharacter();
    }

    private void Fail(string why)
    {
        if (Abandon) return;
        SunkenRescue.Failed(Target, $"{character.Name}: {why}");
        LetGo();
        Abandon = true;
    }

    private static bool IsSuit(Item i) => i.HasTag(Tags.HeavyDivingGear) && i.Condition > 0 && (i.GetComponent<Wearable>()?.PressureProtection ?? 0) > 0;

    private static bool Holds(Item i, Submarine at) => (i.GetComponent<Wearable>()?.PressureProtection ?? 0) >= at.RealWorldDepth
        && i.OwnInventory?.AllItems.Any(t => t.HasTag("oxygensource".ToIdentifier()) && t.ConditionPercentage > 20) == true;

    private Item? FreeSuit(Submarine sub) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && i.GetRootInventoryOwner() is not Character && IsSuit(i) && Holds(i, wreck) && !i.IgnoreByAI(character)
            && !Character.CharacterList.Any(c => c != character && c.AIController is HumanAIController ai && ai.ObjectiveManager.Objectives.OfType<CasualtyObjective>().Any(o => o.spare == i)))
        .OrderBy(i => Vector2.DistanceSquared(i.WorldPosition, character.WorldPosition)).FirstOrDefault();

    /// <summary>He can be taken through the water: his own suit, or the pressure there does him nothing.</summary>
    private bool Ready => Target.IsProtectedFromPressure && Target.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear) is not null;

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Target.IsDead || Target.Removed) { CallOff(); return; }
        if (Target.Submarine == us && Target.CurrentHull is not null) { Aboard(); return; }
        if (Target.SelectedBy is { } other && other != character) { CallOff(); return; }

        if (character.SelectedCharacter == Target) { Carry(); return; }

        // Aboard our own sub still: a suit, air in it, and a spare one for him.
        if (character.Submarine == us)
        {
            if (!Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                    onCompleted: () => RemoveSubObjective(ref getSuit), onAbandon: () => { RemoveSubObjective(ref getSuit); Fail("нет скафандра на эту глубину"); }))) return;
            if (!tankTried && Exits.LowTank(character) is { } gear)
            {
                tankTried = true;
                TryAddSubObjective(ref getTank, constructor: () => Exits.FreshTank(character, gear, objectiveManager),
                    onCompleted: () => RemoveSubObjective(ref getTank),
                    onAbandon: () => { RemoveSubObjective(ref getTank); if (!Exits.HasAir(character, 40)) Fail("баллон пуст, полного нет"); });
                return;
            }
            if (!spareTried && !Ready && Target.CurrentHull is not null)
            {
                spareTried = true;
                spare = FreeSuit(us);
                if (spare is null) log($"спасение: {character.Name} — запасного скафандра на борту нет, поищу у них", Color.Orange);
                else { Fetch(spare); return; }
            }
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, us, home: false),
                onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () => { RemoveSubObjective(ref pass); Fail("ни один шлюз не выпустил"); });
            return;
        }

        // Within arm's reach, in the water or in her rooms.
        if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) <= 150 && character.CurrentHull == Target.CurrentHull)
        {
            if (!Ready && !Dress()) return;
            if (!Target.IsIncapacitated)
            {
                // On his own feet, in a suit now.
                if (Target.AIController is HumanAIController own && !own.ObjectiveManager.Objectives.Any(o => o is EvacuateObjective))
                    own.ObjectiveManager.AddObjective(new EvacuateObjective(Target, own.ObjectiveManager, us));
                log($"спасение: {character.Name} нашёл {Target.Name}, тот плывёт к нам сам", Color.LightBlue);
                IsCompleted = true;
                return;
            }
            character.SelectCharacter(Target);
            if (character.SelectedCharacter != Target && ++grabFails > 20) Fail("игра не даёт его тащить");
            return;
        }

        // Into her rooms by an airlock of hers first.
        if (character.Submarine is null && Target.Submarine == wreck && !byHand)
        {
            byHand = true;
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, wreck, home: true),
                onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () => RemoveSubObjective(ref pass));
            return;
        }
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 60 },
            onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Fail("не нашёл к нему пути"); });
    }

    private void Fetch(Item suit) => TryAddSubObjective(ref getSpare,
        constructor: () => new AIObjectiveGetItem(character, suit, objectiveManager, equip: true) { Wear = false, AllowStealing = true, SpeakIfFails = false },
        onCompleted: () => RemoveSubObjective(ref getSpare),
        onAbandon: () => { RemoveSubObjective(ref getSpare); spare = null; });

    /// <summary>The suit in his hands onto the man; without one, a suit from her own lockers first. True when the man can go.</summary>
    private bool Dress()
    {
        if (character.HeldItems.FirstOrDefault(IsSuit) is { } suit && Target.Inventory is { } theirs)
        {
            if (theirs.GetItemInLimbSlot(InvSlotType.OuterClothes) is { } coat && coat != suit) coat.Drop(character);
            if (theirs.TryPutItem(suit, character, [InvSlotType.OuterClothes]))
            {
                spare = null;
                log($"спасение: {character.Name} надел скафандр на {Target.Name}", Color.LightBlue);
                return false;   // the protection counts from the next moment on
            }
            Fail("скафандр на него не надевается");
            return false;
        }
        // The suit is on, and still no protection: it has not been counted yet, or it does not hold this depth.
        if (Target.Inventory?.FindEquippedItemByTag(Tags.HeavyDivingGear) is not null)
        {
            if (++grabFails > 40) Fail("скафандр на нём не держит глубину");
            return false;
        }
        if (!theirsTried && FreeSuit(wreck) is { } found)
        {
            theirsTried = true;
            spare = found;
            Fetch(found);
            return false;
        }
        Fail("скафандра для него нет, а без него он воду не перенесёт");
        return false;
    }

    private void Carry()
    {
        grabFails = 0;
        if (character.Submarine == wreck)
        {
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, wreck, home: false),
                onCompleted: () => RemoveSubObjective(ref pass),
                // By no airlock: the game's own way, straight to us.
                onAbandon: () => { RemoveSubObjective(ref pass); WalkHome(); });
            return;
        }
        if (character.Submarine is null)
        {
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, us, home: true),
                onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () => { RemoveSubObjective(ref pass); Fail("не внёс его к нам"); });
            return;
        }
        WalkHome();
    }

    private void WalkHome()
    {
        if (Logistics.FindMedbay(character) is not { } bay) { LetGo(); IsCompleted = true; return; }
        TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(bay, character, objectiveManager) { AllowGoingOutside = true },
            onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Fail("не донёс"); });
    }

    /// <summary>He is aboard us: on to the medics if he is carried.</summary>
    private void Aboard()
    {
        var bay = Logistics.FindMedbay(character);
        if (character.SelectedCharacter == Target && bay is not null && Target.CurrentHull != bay) { WalkHome(); return; }
        LetGo();
        IsCompleted = true;
        if (Target.CurrentHull == bay) log($"спасение: {character.Name} принёс {Target.Name} к медикам", Color.LightGreen);
    }

    public override void Reset()
    {
        base.Reset();
        getSuit = null;
        getTank = null;
        getSpare = null;
        pass = null;
        walk = null;
    }
}
