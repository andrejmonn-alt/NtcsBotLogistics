using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Personal reputation, the wanted list and prison.
///
/// The faction's reputation (the game's) changes only for what the crew does as a crew: the sub's guns, missions, or an outrage in
/// which a quarter of the crew or more took part. A single player's attack on a faction's people (−5; on its soldiers −10), a theft
/// (−3) or a killing (−20) is his alone: the game's loss to the faction is cancelled and he loses personal standing instead.
/// Personal standing = the faction's reputation + his own offset; at every outpost stop the offset moves one point back towards 0
/// (so it follows the faction both ways). At −10 or lower he is wanted by that faction.
///
/// Wanted by the Coalition: its patrol shuttle comes for him (always, on the next crossing), docks, its guards stun and handcuff him,
/// paralyse him and carry him aboard; the shuttle undocks and he is gone — a spectator. At the next outpost of that faction he wakes
/// up in its brig, in prison clothes, handcuffed, with his own headset; brought aboard our sub, he is free (and no longer wanted).
/// The last player alive in the game is never taken (the campaign would end).
/// </summary>
internal static class Wanted
{
    internal const float Threshold = -10;
    internal const float Attack = 5, Military = 10, Theft = 3, Murder = 20;
    internal const double CollectiveShare = 0.25;

    /// <summary>(player, faction) → personal offset from the faction's reputation (negative: worse).</summary>
    private static readonly Dictionary<(string Player, string Faction), float> offsets = new();
    /// <summary>Prisoners: player → the faction that holds him.</summary>
    internal static readonly Dictionary<string, string> Prisoners = new();
    private static readonly Dictionary<(string, string), double> recent = new();       // (attacker, victim) → last counted blow
    private static readonly List<(double At, string Player, string Faction)> offences = new();
    private static readonly HashSet<ushort> murders = new();
    private static Harmony? harmony;
    internal static string Status { get; private set; } = "не подключено";
    internal static Action<string, Color?> Log = (_, _) => { };

    // ---------------------------------------------------------------- the game's reputation losses

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.wanted");
            var attacked = AccessTools.Method(typeof(CampaignMode), nameof(CampaignMode.OutpostNPCAttacked));
            var stolen = AccessTools.Method(typeof(HumanAIController), nameof(HumanAIController.ApplyStealingReputationLoss));
            if (attacked is null || stolen is null) { Status = "методы игры не найдены — репутация как в игре"; return; }
            harmony.Patch(attacked, prefix: new HarmonyMethod(typeof(Wanted), nameof(OnNpcAttacked)));
            harmony.Patch(stolen, prefix: new HarmonyMethod(typeof(Wanted), nameof(OnStolen)));
            Status = "личная репутация включена";
        }
        catch (Exception ex) { Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}"; }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
    }

    /// <summary>The game's loss for hurting a faction's NPC: a personal matter unless a quarter of the crew is in it.</summary>
    private static bool OnNpcAttacked(Character npc, Character attacker, AttackResult attackResult)
    {
        try
        {
            if (!Logistics.RunsAi || npc is null || attacker is null || attacker.IsBot || !attacker.IsOurCrew() || attackResult.Damage <= 0) return true;
            var faction = FactionOf(npc);
            if (faction is null) return true;
            if (recent.TryGetValue((attacker.Name, npc.Name), out var at) && Timing.TotalTime - at < 10) return !Personal(attacker, faction);
            recent[(attacker.Name, npc.Name)] = Timing.TotalTime;
            var military = npc.HasJob("securityofficer") || npc.HasJob("captain");
            offences.Add((Timing.TotalTime, attacker.Name, faction));
            if (!Personal(attacker, faction)) return true;   // a crew's outrage: the faction's reputation drops, as in the game
            Offence(attacker, faction, military ? Military : Attack, military ? $"нападение на военного ({npc.Name})" : $"нападение на {npc.Name}");
            return false;
        }
        catch { return true; }
    }

    /// <summary>The game's loss for a stolen item: always the thief's own.</summary>
    private static bool OnStolen(Item item, ref float __result)
    {
        try
        {
            if (!Logistics.RunsAi || item.GetRootInventoryOwner() is not Character { IsBot: false } thief || !thief.IsOurCrew()) return true;
            var faction = GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value;
            if (string.IsNullOrEmpty(faction)) return true;
            Offence(thief, faction, Theft, $"кража «{item.Name}»");
            __result = 0;
            return false;
        }
        catch { return true; }
    }

    /// <summary>Within the last two minutes fewer than a quarter of our crew offended this faction: a personal matter.</summary>
    private static bool Personal(Character attacker, string faction)
    {
        offences.RemoveAll(o => Timing.TotalTime - o.At > 120);
        var crew = Character.CharacterList.Count(c => !c.IsDead && c.IsHuman && c.IsOurCrew());
        var involved = offences.Where(o => o.Faction == faction).Select(o => o.Player).Distinct().Count();
        return crew == 0 || involved < Math.Ceiling(crew * CollectiveShare);
    }

    /// <summary>The faction a person belongs to: a visiting crew's (RKKF, the Coalition patrol), his own, or the outpost's.</summary>
    internal static string? FactionOf(Character npc)
    {
        if (Rkkf.Active is { } visit && visit.Crew.Contains(npc)) return visit is PatrolVisit ? "coalition" : "rkkf";
        if (!npc.Faction.IsEmpty) return npc.Faction.Value;
        return GameMain.GameSession?.Campaign?.Map?.CurrentLocation?.Faction?.Prefab.Identifier.Value;
    }

    // ---------------------------------------------------------------- personal standing

    private static float FactionRep(string faction) => GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Reputation.Value ?? 0;

    internal static float Standing(string player, string faction) => FactionRep(faction) + offsets.GetValueOrDefault((player, faction));

    internal static bool IsWanted(string player, string faction) => Standing(player, faction) <= Threshold;

    internal static IEnumerable<Character> WantedAboard(string faction) => Character.CharacterList
        .Where(c => !c.IsBot && !c.IsDead && c.IsHuman && c.IsOurCrew() && IsWanted(c.Name, faction) && !Prisoners.ContainsKey(c.Name));

    internal static bool AnyWanted(string faction) => WantedAboard(faction).Any();

    internal static void Offence(Character who, string faction, float points, string why)
    {
        var wasWanted = IsWanted(who.Name, faction);
        offsets[(who.Name, faction)] = offsets.GetValueOrDefault((who.Name, faction)) - points;
        var now = Standing(who.Name, faction);
        var name = FactionName(faction);
        Log($"репутация: {who.Name} — {why}: −{points} у «{name}», личная {now:0} (розыск с {Threshold:0})", Color.Orange);
        Ustav.Notice(who, $"Личная репутация у «{name}»: −{points:0} ({why}), теперь {now:0}. Розыск — при {Threshold:0}.");
        if (!wasWanted && now <= Threshold)
        {
            Ustav.Banner($"«{name}» объявляет в розыск: {who.Name}.");
            Log($"розыск: {who.Name} — в розыске у «{name}»", Color.OrangeRed);
        }
    }

    /// <summary>An outpost's people killed by one of ours: −20 to the killer (counted once per body).</summary>
    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        Log = print;
        if (!Logistics.RunsAi) return;
        foreach (var dead in Character.CharacterList.Where(c => c.IsDead && c.IsHuman && !c.IsOurCrew() && murders.Add(c.ID)).ToList())
        {
            if (dead.CauseOfDeath?.Killer is not { IsBot: false } killer || !killer.IsOurCrew() || FactionOf(dead) is not { } faction) continue;
            if (!Personal(killer, faction)) continue;
            Offence(killer, faction, Murder, $"убийство {dead.Name}");
        }
        Prison.Update(print);
    }

    /// <summary>At an outpost stop every offset moves one point back towards 0 (towards the faction's own standing).</summary>
    internal static IEnumerable<string> Recover()
    {
        foreach (var key in offsets.Keys.ToList())
        {
            var v = offsets[key];
            var next = v < 0 ? Math.Min(0, v + 1) : Math.Max(0, v - 1);
            if (next == 0) offsets.Remove(key); else offsets[key] = next;
            yield return $"репутация: {key.Player} у «{FactionName(key.Faction)}» — личная {Standing(key.Player, key.Faction):0}{(IsWanted(key.Player, key.Faction) ? " (в розыске)" : "")}";
        }
    }

    /// <summary>Out of prison (rescued): no longer wanted — his standing is put just above the line.</summary>
    internal static void Pardon(string player, string faction) => offsets[(player, faction)] = Threshold + 1 - FactionRep(faction);

    internal static string FactionName(string faction) =>
        GameMain.GameSession?.Campaign?.GetFaction(faction.ToIdentifier())?.Prefab.Name.Value is { Length: > 0 } n ? n : faction;

    internal static IEnumerable<string> Describe()
    {
        yield return $"личная репутация ({Status}; розыск при {Threshold:0}):";
        foreach (var ((p, f), v) in offsets) yield return $"  {p} у «{FactionName(f)}»: {Standing(p, f):0} (фракция {FactionRep(f):0}, личное {v:+0;-0}){(IsWanted(p, f) ? " — В РОЗЫСКЕ" : "")}";
        foreach (var (p, f) in Prisoners) yield return $"  {p} — в тюрьме у «{FactionName(f)}»";
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("wanted");
        foreach (var ((p, f), v) in offsets) e.Add(new XElement("standing", new XAttribute("player", p), new XAttribute("faction", f), new XAttribute("offset", v)));
        foreach (var (p, f) in Prisoners) e.Add(new XElement("prisoner", new XAttribute("player", p), new XAttribute("faction", f)));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        offsets.Clear();
        Prisoners.Clear();
        if (root?.Element("wanted") is not { } e) return;
        foreach (var x in e.Elements("standing"))
            if (float.TryParse(x.Attribute("offset")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                offsets[(x.Attribute("player")?.Value ?? "", x.Attribute("faction")?.Value ?? "")] = v;
        foreach (var x in e.Elements("prisoner")) Prisoners[x.Attribute("player")?.Value ?? ""] = x.Attribute("faction")?.Value ?? "";
    }

    internal static void OnRoundStarted()
    {
        murders.Clear();
        recent.Clear();
        offences.Clear();
        Prison.OnRoundStarted();
    }
}

/// <summary>
/// Prison. A player taken away by a raid becomes a spectator (his character is removed; the campaign keeps his saved character).
/// Every round the game spawns him again: away from an outpost of the faction that holds him, he is made a spectator once more; at
/// such an outpost he is put in its brig (a room named security, brig or prison; else the room farthest from the docks), in prison
/// clothes and handcuffs, with his headset. Brought aboard our sub, he is free.
/// </summary>
internal static class Prison
{
    private static readonly HashSet<string> placed = new();

    internal static void OnRoundStarted() => placed.Clear();

    /// <summary>Taken away (the raid's shuttle undocked with him).</summary>
    internal static void Take(Character prisoner, string faction, Action<string, Color?> print)
    {
        Wanted.Prisoners[prisoner.Name] = faction;
        Ustav.Banner($"{prisoner.Name} арестован «{Wanted.FactionName(faction)}» и увезён. Ждёт суда в тюрьме их аванпоста.");
        print($"тюрьма: {prisoner.Name} увезён — до аванпоста «{Wanted.FactionName(faction)}»", Color.OrangeRed);
        Remove(prisoner);
    }

    private static void Remove(Character c)
    {
#if SERVER
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(cl => cl.Character == c) is { } client)
            GameMain.Server.SetClientCharacter(client, null);
#endif
        Entity.Spawner?.AddEntityToRemoveQueue(c);
    }

    internal static void Update(Action<string, Color?> print)
    {
        if (Wanted.Prisoners.Count == 0) return;
        foreach (var c in Character.CharacterList.Where(c => !c.IsBot && !c.IsDead && !c.Removed && Wanted.Prisoners.ContainsKey(c.Name)).ToList())
        {
            var faction = Wanted.Prisoners[c.Name];
            // Freed: aboard our sub.
            if (placed.Contains(c.Name) && Submarine.MainSub is { } sub && c.Submarine == sub)
            {
                Wanted.Prisoners.Remove(c.Name);
                Wanted.Pardon(c.Name, faction);
                Ustav.Banner($"{c.Name} освобождён из тюрьмы «{Wanted.FactionName(faction)}» и на борту!");
                print($"тюрьма: {c.Name} освобождён", Color.LightGreen);
                continue;
            }
            if (placed.Contains(c.Name)) continue;
            var here = GameMain.GameSession?.Campaign?.Map?.CurrentLocation;
            var outpost = Level.Loaded is { Type: LevelData.LevelType.Outpost } ? Submarine.Loaded.FirstOrDefault(s => s.Info.IsOutpost) : null;
            if (outpost is null || here?.Faction?.Prefab.Identifier.Value != faction)
            {
                // Not their outpost: still behind bars somewhere else.
                print($"тюрьма: {c.Name} — в заключении у «{Wanted.FactionName(faction)}», здесь не их аванпост", null);
                Remove(c);
                continue;
            }
            placed.Add(c.Name);
            Jail(c, outpost, print, faction);
        }
    }

    private static void Jail(Character c, Submarine outpost, Action<string, Color?> print, string faction)
    {
        var rooms = Hull.HullList.Where(h => h.Submarine == outpost).ToList();
        var brig = rooms.FirstOrDefault(h => new[] { "brig", "prison", "jail", "security", "тюрьм", "охран" }
                       .Any(w => h.RoomName.Contains(w, StringComparison.OrdinalIgnoreCase) || h.DisplayName.Value.Contains(w, StringComparison.OrdinalIgnoreCase)))
                   ?? rooms.OrderByDescending(h => DockingPort.List.Where(p => p.Item.Submarine == outpost)
                       .Select(p => Vector2.Distance(p.Item.WorldPosition, h.WorldPosition)).DefaultIfEmpty(0).Min()).FirstOrDefault();
        if (brig is null) return;
        c.TeleportTo(brig.WorldPosition);
        if (c.Inventory is { } inv)
        {
            void Wear(string id, InvSlotType slot)
            {
                if (!ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab)) return;
                if (inv.GetItemInLimbSlot(slot) is { } worn && worn.Prefab.Identifier != id) Entity.Spawner?.AddEntityToRemoveQueue(worn);
                Entity.Spawner?.AddItemToSpawnQueue(prefab, inv, onSpawned: item => inv.TryPutItem(item, c, new List<InvSlotType> { slot }));
            }
            Wear("prisonerclothes", InvSlotType.InnerClothes);
            if (ItemPrefab.Prefabs.TryGet("handcuffs".ToIdentifier(), out var cuffs))
                Entity.Spawner?.AddItemToSpawnQueue(cuffs, inv, onSpawned: item => inv.TryPutItem(item, c, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }));
        }
        Ustav.Banner($"{c.Name} — в тюрьме «{Wanted.FactionName(faction)}» на этом аванпосте ({brig.DisplayName.Value}). Вызволите его на борт!");
        print($"тюрьма: {c.Name} в камере — {brig.DisplayName.Value}", Color.Orange);
    }
}

/// <summary>
/// A raid guard's arrest of a wanted player: the game's arrest (stun gun, then handcuffs), a paralysing shot, then dragged to the
/// guard's own shuttle. Done when the prisoner is aboard it.
/// </summary>
internal sealed class AbductObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics abduct".ToIdentifier();
    internal Character Target { get; }
    internal bool Aboard => !Target.Removed && Target.Submarine == shuttle;
    private readonly Submarine shuttle;
    private readonly Hull? home;
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? approach, carry;
    private bool paralysed, warned;
    private float elapsed;

    internal AbductObjective(Character character, AIObjectiveManager manager, Character target, Submarine shuttle, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.shuttle = shuttle;
        home = character.CurrentHull?.Submarine == shuttle ? character.CurrentHull : Hull.HullList.FirstOrDefault(h => h.Submarine == shuttle);
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 85;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsDead) Abandon = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 360) { Abandon = true; log($"рейд: {character.Name} не смог забрать {Target.Name} за 6 минут", Color.Orange); return; }
        if (subObjectives.Any()) return;

        if (!Target.IsHandcuffed && !Target.IsIncapacitated)
        {
            if (!warned)
            {
                warned = true;
                character.Speak($"{Target.Name}! Вы арестованы по ордеру. Не сопротивляться!", identifier: $"ntcslogistics.raid.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            }
            if (!objectiveManager.Objectives.OfType<AIObjectiveCombat>().Any(c => c.Enemy == Target && !c.Abandon && !c.IsCompleted))
                objectiveManager.AddObjective(new AIObjectiveCombat(character, Target, AIObjectiveCombat.CombatMode.Arrest, objectiveManager));
            return;
        }
        if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 120 || !character.CanInteractWith(Target))
        {
            if (character.SelectedCharacter == Target) character.DeselectCharacter();
            TryAddSubObjective(ref approach, constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref approach), onAbandon: () => RemoveSubObjective(ref approach));
            return;
        }
        if (!paralysed)
        {
            paralysed = true;
            Blood.AddAffliction(Target, "paralysis", 100, character);
            character.Speak($"Парализатор введён. {Target.Name} — на борт патруля.", identifier: $"ntcslogistics.raidpara.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"рейд: {character.Name} парализовал {Target.Name}, несёт на челнок", Color.Orange);
        }
        if (Aboard && Target.CurrentHull == home || Aboard && home is null)
        {
            if (character.SelectedCharacter == Target) character.DeselectCharacter();
            IsCompleted = true;
            return;
        }
        if (character.SelectedCharacter != Target) { character.SelectCharacter(Target); return; }
        if (home is null) return;
        TryAddSubObjective(ref carry, constructor: () => new AIObjectiveGoTo(home, character, objectiveManager),
            onCompleted: () => RemoveSubObjective(ref carry), onAbandon: () => { RemoveSubObjective(ref carry); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        approach = null;
        carry = null;
    }
}
