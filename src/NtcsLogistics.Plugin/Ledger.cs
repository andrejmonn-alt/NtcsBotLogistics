using System.Xml.Linq;
using Barotrauma;
using NtcsLogistics.Core;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NtcsLogistics;

/// <summary>
/// The medic's money and the trip's records:
/// <list type="bullet">
/// <item>the medical fund: 5% of every mission reward, plus fines; spent first on purchases; saved with the campaign;</item>
/// <item>medicines spent on each patient since the last outpost (an item used up in someone's hands counts for the patient they had
/// selected in the health window, else for themselves), who was drunk, who was hurt by which crewmate;</item>
/// <item>blood donors to pay at the outpost.</item>
/// </list>
/// Runs where the game is decided: single player or the server.
/// </summary>
internal static class Ledger
{
    internal const double MissionShare = 0.05;

    /// <summary>A new campaign (or one saved before this mod) starts the fund with this much.</summary>
    internal const int StartingFund = 300;
    private const string SaveElement = "NtcsLogistics";

    internal static int Fund { get; set; } = StartingFund;

    internal static readonly Dictionary<string, int> TreatmentCost = new();
    internal static readonly HashSet<string> Drunk = new();
    internal static readonly Dictionary<string, string> AttackerOf = new();
    internal static readonly List<(Character Donor, int Amount)> DonorsToPay = new();

    /// <summary>Crewmates who died on board since the last outpost, with the medics' fine for each (100, or 50 for pressure).</summary>
    internal static readonly List<(string Name, int Fine, string Cause)> Deaths = new();
    private static readonly HashSet<Character> countedDead = new();

    /// <summary>Saves since the last outpost: the patient and the players who treated him while he was in arrest.</summary>
    internal static readonly List<(string Patient, IReadOnlyList<string> Savers)> Saves = new();

    /// <summary>Patients in arrest now (or just out of it): when it began, who treated them, since when they are stable.</summary>
    private static readonly Dictionary<Character, (HashSet<string> Savers, double StableSince)> collapse = new();
    private static double clock;

    private static bool InArrest(Character c) => Blood.Strength(c, "cardiacarrest") > 0 || Blood.Strength(c, "respiratoryarrest") > 0;

    /// <summary>
    /// Items the NTCS medic asked for while treating ("We need …!"), bought first at the next stop. Read from the game's record of what
    /// each bot said recently (identifier "ntcsbotai.need.&lt;item&gt;"), since NTCS has no interface of its own.
    /// </summary>
    internal static readonly HashSet<string> Requested = new(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Reflection.FieldInfo? RecentLines =
        typeof(Character).GetField("prevAiChatMessages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private const string NeedPrefix = "ntcsbotai.need.";

    /// <summary>Raised when a player puts an item into a medic bot's inventory: (giver, medic, item).</summary>
    internal static Action<Character, Character, Item>? Handover;

    /// <summary>Items bought from crewmates, waiting to be put into a medicine cabinet by the medic.</summary>
    internal static readonly HashSet<Item> ToStash = new();

    /// <summary>Raised once per item the NTCS medic asked for (for a console line).</summary>
    internal static Action<string>? RequestHeard;

    private static Dictionary<Item, (Character Holder, Character? Patient)> held = new();
    // Tester's fix: a second dictionary swapped with «held» each pass instead of a new one every time.
    private static Dictionary<Item, (Character Holder, Character? Patient)> nextHeld = new();
    private static readonly Dictionary<string, float> heardAt = new();
    // Tester's fix: the handler is kept so it can be taken off again (it stayed on every character: a leak on unload).
    private static readonly Dictionary<Character, Character.OnAttackedHandler> watched = new();
    private static float timer = 0.35f;
    private static double nextLinePoll;

    /// <summary>Takes the attack handlers off every character and forgets the round's tracking (round end and unload; tester's fix).</summary>
    internal static void Shutdown()
    {
        foreach (var (character, handler) in watched)
        {
            try
            {
                if (character != null && !character.Removed) character.OnAttacked -= handler;
            }
            catch { /* closing */ }
        }
        watched.Clear();
        countedDead.Clear();
        collapse.Clear();
        held.Clear();
        nextHeld.Clear();
        heardAt.Clear();
        attackTrace.Clear();
        idleTrace.Clear();
        damageSeen.Clear();
        worstBlow.Clear();
        ToStash.Clear();
        nextLinePoll = 0.0;
    }

    /// <summary>Clears the trip's records after the fines are counted at an outpost.</summary>
    internal static void NewTrip()
    {
        TreatmentCost.Clear();
        Drunk.Clear();
        AttackerOf.Clear();
    }

    /// <summary>The voyage's tasks, kept for the reckoning at its end.</summary>
    private static List<Mission> tasks = [];

    /// <summary>The tasks of the voyage that is ending: the game's own list, or, when it has cleared that already, the one kept here.</summary>
    internal static List<Mission> Voyage(GameSession session) => session.Missions.Any() ? session.Missions.ToList() : tasks;

    internal static void Update(float deltaTime)
    {
        clock += deltaTime;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 0.5f;
        if (GameMain.GameSession?.Missions is { } now && now.Any()) tasks = now.ToList();
        // The bots' recent lines (read by reflection) are polled every 2 s only (tester's fix).
        var pollLines = clock >= nextLinePoll;
        if (pollLines) nextLinePoll = clock + 2.0;

        // Medicines used up: in someone's inventory a moment ago, removed now.
        foreach (var (item, (holder, patientThen)) in held)
        {
            if (!item.Removed || !item.Prefab.Category.HasFlag(MapEntityCategory.Medical)) continue;
            // Whom the holder had selected a moment ago, while the item was still there (a bot may let go right after applying it).
            var patient = patientThen ?? (holder.SelectedCharacter is { IsHuman: true } selected ? selected : holder);
            if (!holder.IsBot && collapse.TryGetValue(patient, out var episode) && patient != holder) { episode.Savers.Add(holder.Name); Awards.Treated(holder, patient); }
            var price = item.Prefab.DefaultPrice?.Price ?? 0;
            if (price > 0) TreatmentCost[patient.Name] = TreatmentCost.GetValueOrDefault(patient.Name) + price;
        }

        nextHeld.Clear();
        var list = Character.CharacterList;
        for (int i = 0; i < list.Count; i++)
        {
            var character = list[i];
            if (character == null || !character.IsHuman || !character.IsOurCrew() || character.Removed) continue;

            if (!watched.ContainsKey(character))
            {
                var captured = character;
                Character.OnAttackedHandler handler = (attacker, result) => OnAttacked(captured, attacker, result);
                watched[character] = handler;
                character.OnAttacked += handler;
            }
            TrackCollapse(character);
            PollAttackers(character);
            if (character.IsDead && countedDead.Add(character) && OnBoard(character))
            {
                var cause = character.CauseOfDeath;
                var category = DeathFines.Classify(cause?.Type.ToString() ?? "Unknown", cause?.Affliction?.Identifier.Value);
                var what = cause?.Affliction?.Name.Value is { Length: > 0 } name ? $"{category.Name}: {name}" : category.Name;
                Deaths.Add((character.Name, category.Fine, what));
                var killerOf = KillerOf(character) ?? Wounder(character);
                Rkkf.Log($"смерть: {character.Name} — {what}; убийца: {killerOf?.Name ?? "нет"}{(killerOf is not null && killerOf != cause?.Killer ? " (последний, кто ранил)" : "")}; {Gear(character)}", null);
                if (killerOf is { IsHuman: true } killer && killer.IsOurCrew() && !Security.IsSentenced(character)) Security.OnKilled(character, killer);
            }
            if (!character.IsDead && Blood.Strength(character, "drunk") > 10) Drunk.Add(character.Name);

            if (pollLines && character.IsBot && RecentLines?.GetValue(character) is Dictionary<Identifier, float> said)
            {
                // The game keeps each line with the time it was said: a request counts once per time it is said.
                foreach (var (line, at) in said)
                {
                    var key = line.Value;
                    if (!key.StartsWith(NeedPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var seenKey = $"{character.ID}:{key}";
                    if (heardAt.TryGetValue(seenKey, out var seen) && seen == at) continue;
                    heardAt[seenKey] = at;
                    var itemId = key[NeedPrefix.Length..];
                    if (Requested.Add(itemId)) RequestHeard?.Invoke(itemId);
                }
            }

            if (character.Inventory is null) continue;
            foreach (var item in character.Inventory.AllItems)
            {
                nextHeld[item] = (character, character.SelectedCharacter is { IsHuman: true } patient ? patient : null);
                // In a player's hands a moment ago, in a medic bot's inventory now: handed over.
                // Only a real handover counts: the player had the medic selected (his inventory open). A bot taking an item from a
                // patient during treatment is not a sale.
                if (character.IsBot && held.TryGetValue(item, out var was) && was.Holder is var before && before != character && !before.IsBot && !before.IsDead
                    && before.SelectedCharacter == character)
                {
                    if (character.HasJob("medicaldoctor")) Handover?.Invoke(before, character, item);
                    // A revolver round handed to the captain bot at an outpost: the storm (Storm).
                    else if (character.HasJob("captain") && item.Prefab.Identifier == Storm.Signal) Storm.OnHandover(before, character, item);
                    // Anything else to any other bot: a barter (Barter).
                    else Barter.Hand(before, character, item);
                }
            }
        }
        (held, nextHeld) = (nextHeld, held);
        nextHeld.Clear();
        if (watched.Count > 0)
        {
            List<Character>? gone = null;
            foreach (var c in watched.Keys)
                if (c.Removed) (gone ??= new List<Character>()).Add(c);
            if (gone != null)
                for (int k = 0; k < gone.Count; k++) watched.Remove(gone[k]);
        }
        countedDead.RemoveWhere(c => c.Removed);
    }

    /// <summary>Arrest begins an episode; out of arrest and alive for 30 s ends it as a save; death ends it as nothing.</summary>
    private static void TrackCollapse(Character c)
    {
        if (c.IsDead)
        {
            collapse.Remove(c);
            return;
        }
        if (InArrest(c))
        {
            if (!collapse.TryGetValue(c, out var ep)) collapse[c] = (new HashSet<string>(), -1);
            else if (ep.StableSince >= 0) collapse[c] = (ep.Savers, -1);
            return;
        }
        if (!collapse.TryGetValue(c, out var episode)) return;
        if (episode.StableSince < 0) collapse[c] = (episode.Savers, clock);
        else if (clock - episode.StableSince >= Premiums.StableSeconds)
        {
            collapse.Remove(c);
            Saves.Add((c.Name, episode.Savers.ToList()));
        }
    }

    private static bool OnBoard(Character character) =>
        Submarine.MainSub is { } sub && character.Submarine is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where));

    private static readonly Dictionary<(ushort, ushort), double> attackTrace = new(), idleTrace = new();
    private static readonly Dictionary<(Character, Character), float> damageSeen = new();

    /// <summary>
    /// A second source besides the attack hook: the game's own list of who damaged a character and how much in total. Growth means a
    /// new wound, so the blow is counted even if the hook missed it (the security office dedups blows within 10 s).
    /// </summary>
    private static void PollAttackers(Character victim)
    {
        if (victim.IsDead) return;
        foreach (var a in victim.LastAttackers.ToList())
        {
            if (a.Character is not { } attacker || attacker == victim || attacker.Removed) continue;
            var key = (attacker, victim);
            var before = damageSeen.GetValueOrDefault(key);
            damageSeen[key] = a.Damage;
            var blow = (attacker.ID, victim.ID);
            if (a.Damage > worstBlow.GetValueOrDefault(blow)) worstBlow[blow] = a.Damage;
            if (a.Damage <= before + 0.01f || attacker.IsBot || !attacker.IsHuman || !attacker.IsOurCrew()) continue;
            if (attackTrace.TryGetValue((attacker.ID, victim.ID), out var at) && Timing.TotalTime - at < 1) continue; // the hook saw it
            attackTrace[(attacker.ID, victim.ID)] = Timing.TotalTime;
            Rkkf.Log($"удар (по списку игры): {attacker.Name} → {victim.Name}, урон +{a.Damage - before:0.#}", null);
            AttackerOf[victim.Name] = attacker.Name;
            Security.OnAttacked(victim, attacker);
        }
    }

    /// <summary>
    /// Who killed him. The game's killer, or the last attacker within a minute — but a crewmate only when that was a counted blow: the
    /// game also records a welder's sparks or a bump as "the last attacker" (a medic lying paralysed was "killed" by the welder who had
    /// brushed her two minutes before, while the Charybdis crushed the hull; another, already dead, got −35 for a burn death).
    /// </summary>
    internal static Character? KillerOf(Character dead)
    {
        bool Counted(Character c) => !(c.IsHuman && c.IsOurCrew()) || AttackerOf.TryGetValue(dead.Name, out var n) && n == c.Name && !Scratch(dead, c);
        if (dead.CauseOfDeath?.Killer is { } k && k != dead && Counted(k)) return k;
        if (Timing.TotalTime - dead.LastDamageTime < 60 && dead.LastAttacker is { } last && last != dead && Counted(last)) return last;
        return null;
    }

    /// <summary>Whoever wounded him with a counted blow this round (a bleed-out may come minutes after the shots).</summary>
    internal static Character? Wounder(Character dead) =>
        AttackerOf.TryGetValue(dead.Name, out var name)
            ? Character.CharacterList.FirstOrDefault(c => c.Name == name && c.IsHuman && c.IsOurCrew() && !Scratch(dead, c))
            : null;

    /// <summary>
    /// An accident in a fight that did him no real harm (under 20 points in all): nobody dies of that. A guard's knife slipped for 5 points,
    /// the man died of a creature's poison six minutes later, and she was his killer (25 Dec, 17:47).
    /// </summary>
    private static bool Scratch(Character dead, Character by) => Security.Accident(by, dead)
        // The most there ever was: the game forgets a point of it every second (a cut for 30 points was «a scratch» six minutes later).
        && Math.Max(worstBlow.GetValueOrDefault((by.ID, dead.ID)), dead.LastAttackers.FirstOrDefault(a => a.Character == by)?.Damage ?? 0) < 20;

    private static readonly Dictionary<(ushort, ushort), float> worstBlow = new();

    private static void OnAttacked(Character victim, Character? attacker, AttackResult result)
    {
        if (attacker is null || attacker == victim || victim.IsDead) return;
        if (!attacker.IsHuman || !attacker.IsOurCrew() || !victim.IsOurCrew()) return;
        var hurt = Ustav.Hurt(attacker, result);
        // Not a blow: the victim's own torn aorta (or carotid) bleeds inside every 1–3 s (Neurotrauma: internal bleeding 8 and blood
        // loss 4), and the game hands that on with some other character as its source — the last fight's log showed the wounded lying
        // in the medbay "hitting" each other dozens of times.
        if (!hurt && result.Damage <= 0 && result.Afflictions is { Count: > 0 } own
            && own.All(a => a.Prefab.Identifier == "internalbleeding" || a.Prefab.Identifier == "bloodloss")) return;
        // A blow that does not count leaves no trace: otherwise the real wound a moment later was counted but not logged.
        var trace = hurt ? attackTrace : idleTrace;
        var fresh = !trace.TryGetValue((attacker.ID, victim.ID), out var at) || Timing.TotalTime - at > 5;
        trace[(attacker.ID, victim.ID)] = Timing.TotalTime;
        if (fresh)
        {
            Rkkf.Log($"удар: {attacker.Name} → {victim.Name} (урон {result.Damage:0.#}, ран: {string.Join(", ", result.Afflictions?.Select(a => $"{a.Prefab.Identifier} {a.Strength:0.#}") ?? [])}){(hurt ? "" : " — не засчитан")}", null);
        }
        if (!hurt) return;
        AttackerOf[victim.Name] = attacker.Name;
        Security.OnAttacked(victim, attacker);
        if (fresh) Reactions.Blow(victim, attacker);
    }

    /// <summary>At the end of a round: 5% of the completed missions' rewards go from the crew's bank to the medical fund.</summary>
    internal static string? OnRoundEnded()
    {
        if (GameMain.GameSession is not { Campaign: { } campaign } session || Submarine.MainSub is not { } sub) return null;
        // At the end of a voyage the game has cleared its own list by now: nothing was ever put in the fund (28 Dec, 3650 mk of rewards).
        var done = Voyage(session);
        var reward = done.Where(m => m.Completed).Sum(m => m.GetReward(sub));
        tasks = [];
        var share = (int)Math.Round(reward * MissionShare);
        if (share <= 0) return null;
        var taken = Fines.Collectable(share, campaign.Bank.Balance);
        if (taken <= 0 || !campaign.Bank.TryDeduct(taken)) return null;
        Fund += taken;
        return $"медфонд: +{taken} мк (5% от награды за задания {reward} мк), всего {Fund} мк";
    }

    /// <summary>
    /// Pays a crewmate from the medical fund into their own wallet. Null when they have no wallet (single player, bots);
    /// false when the fund is short.
    /// </summary>
    internal static bool? PayFromFund(Character to, int amount)
    {
#if SERVER
        if (GameMain.GameSession?.Campaign is not { } campaign) return null;
        if (GameMain.Server?.ConnectedClients.FirstOrDefault(c => c.Character == to) is not { } client) return null;
        if (amount > Fund) return false;
        Fund -= amount;
        campaign.GetWallet(client).Give(amount);
        return true;
#else
        return null;
#endif
    }

    /// <summary>
    /// For the death record: what he wore against the sea and how deep it was — «скафандр Водолазный скафандр (защита 4000 м), глубина
    /// 2310 м, отсек Комната Августа, вода 100%». A pressure death in a suit means the depth was past its rating, or he had none on.
    /// </summary>
    private static string Gear(Character c)
    {
        var outer = c.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
        var head = c.Inventory?.GetItemInLimbSlot(InvSlotType.Head);
        var depth = Level.Loaded?.GetRealWorldDepth(c.WorldPosition.Y) ?? 0;
        var suit = outer is null ? "без скафандра" : $"{outer.Name}";
        var hull = c.CurrentHull is { } h ? $"отсек {h.DisplayName}, вода {h.WaterPercentage:0}%" : "за бортом";
        return $"надето: {suit}{(head is not null && head != outer ? $", на голове {head.Name}" : "")}; защита {c.PressureProtection:0} м, глубина {depth:0} м; {hull}";
    }

    internal static void Save(XElement save)
    {
        var element = new XElement(SaveElement, new XAttribute("fund", Fund));
        Justice.Save(element);
        Brig.Save(element);
        Defense.Save(element);
        Payroll.Save(element);
        Morale.Save(element);
        Esteem.Save(element);
        Moods.Save(element);
        Collective.Save(element);
        Barter.Save(element);
        Wanted.Save(element);
        Rkkf.Save(element);
        Shore.Save(element);
        Life.Save(element);
        save.Add(element);
    }

    /// <summary>The campaign the mod's memory belongs to (set when a campaign is created or loaded).</summary>
    internal static CampaignMode? Campaign;

    /// <summary>
    /// At a round start: a campaign the mod never loaded (a new one the game created without telling plugins, or another save) —
    /// the memory of the old one is wiped: opinions, fears, the dead, rumours, quarrels, the funds.
    /// </summary>
    internal static bool CheckCampaign()
    {
        // Not a campaign (the mission mode): every round is a new crew — no memory carried over.
        if (GameMain.GameSession is { Campaign: null }) { Load(null); Campaign = null; return true; }
        if (GameMain.GameSession?.Campaign is not { } c || ReferenceEquals(c, Campaign)) return false;
        Load(null);
        Campaign = c;
        return true;
    }

    internal static void Load(XElement? loaded)
    {
        Rkkf.UnionCalled = false;
        Collective.Victory = false;
        Collective.ImpactThisCrossing = Collective.BreachThisCrossing = false;
        Fund = StartingFund;
        NewTrip();
        DonorsToPay.Clear();
        var element = loaded?.DescendantsAndSelf(SaveElement).FirstOrDefault();
        if (element is not null && int.TryParse(element.Attribute("fund")?.Value, out var fund)) Fund = fund;
        Justice.Load(element);
        Brig.Load(element);
        Defense.Load(element);
        Payroll.Load(element);
        Morale.Load(element);
        Esteem.Load(element);
        Tales.Reset();   // a loaded save (a rolled-back round too): the tales of the round that did not happen go
        Moods.Load(element);
        Collective.Load(element);
        Barter.Load(element);
        Wanted.Load(element);
        Rkkf.Load(element);
        Shore.Load(element);
        Life.Load(element);
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"медфонд: {Fund} мк";
        yield return $"Фонд обороны: {Defense.Fund} мк" + (Defense.Earned.Count > 0 ? "; к выплате за уничтоженных: " + string.Join(", ", Defense.Earned.Select(e => $"{e.Key} {e.Value}")) : "");
        foreach (var (patient, cost) in TreatmentCost.OrderBy(c => c.Key))
        {
            var notes = new List<string>();
            if (Drunk.Contains(patient)) notes.Add("был пьян");
            if (AttackerOf.TryGetValue(patient, out var attacker)) notes.Add($"ранен: {attacker}");
            yield return $"  лечение {patient}: {cost} мк{(notes.Count > 0 ? " (" + string.Join(", ", notes) + ")" : "")}";
        }
        foreach (var drunk in Drunk.Where(d => !TreatmentCost.ContainsKey(d))) yield return $"  {drunk}: был пьян (лечения не было)";
        foreach (var (donor, amount) in DonorsToPay) yield return $"  к выплате донору {donor.Name}: {amount} мк";
        foreach (var (patient, savers) in Saves)
            yield return $"  спасён из коллапса {patient}: премия {Premiums.PerSave} мк — {(savers.Count > 0 ? string.Join(", ", savers) : "спас бот, премии нет")}";
        foreach (var (name, fine, cause) in Deaths) yield return $"  погиб на борту {name} ({cause}): штраф медикам {fine} мк";
        if (Requested.Count > 0) yield return $"  медик просил (купить первым): {string.Join(", ", Requested.Select(Census.DisplayName))}";
    }
}
