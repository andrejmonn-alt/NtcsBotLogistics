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
    private static readonly Dictionary<string, float> heardAt = new();
    private static readonly HashSet<Character> watched = new();
    private static float timer;

    /// <summary>Clears the trip's records after the fines are counted at an outpost.</summary>
    internal static void NewTrip()
    {
        TreatmentCost.Clear();
        Drunk.Clear();
        AttackerOf.Clear();
    }

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 0.25f;

        // Medicines used up: in someone's inventory a moment ago, removed now.
        foreach (var (item, (holder, patientThen)) in held)
        {
            if (!item.Removed || !item.Prefab.Category.HasFlag(MapEntityCategory.Medical)) continue;
            // Whom the holder had selected a moment ago, while the item was still there (a bot may let go right after applying it).
            var patient = patientThen ?? (holder.SelectedCharacter is { IsHuman: true } selected ? selected : holder);
            var price = item.Prefab.DefaultPrice?.Price ?? 0;
            if (price > 0) TreatmentCost[patient.Name] = TreatmentCost.GetValueOrDefault(patient.Name) + price;
        }

        var now = new Dictionary<Item, (Character Holder, Character? Patient)>();
        foreach (var character in Character.CharacterList)
        {
            if (!character.IsHuman || !character.IsOnPlayerTeam || character.Removed) continue;

            if (watched.Add(character)) character.OnAttacked += (attacker, result) => OnAttacked(character, attacker, result);
            if (character.IsDead && countedDead.Add(character) && OnBoard(character))
            {
                var pressure = character.CauseOfDeath is { } cause
                    && (cause.Type == CauseOfDeathType.Pressure || cause.Affliction?.Identifier.Value == "barotrauma");
                Deaths.Add((character.Name, DeathFines.For(pressure), pressure ? "давление" : character.CauseOfDeath?.Affliction?.Name.Value ?? character.CauseOfDeath?.Type.ToString() ?? "?"));
            }
            if (!character.IsDead && Blood.Strength(character, "drunk") > 10) Drunk.Add(character.Name);

            if (character.IsBot && RecentLines?.GetValue(character) is Dictionary<Identifier, float> said)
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
                now[item] = (character, character.SelectedCharacter is { IsHuman: true } patient ? patient : null);
                // In a player's hands a moment ago, in a medic bot's inventory now: handed over.
                if (character.IsBot && held.TryGetValue(item, out var was) && was.Holder is var before && before != character && !before.IsBot && !before.IsDead
                    && character.HasJob("medicaldoctor"))
                    Handover?.Invoke(before, character, item);
            }
        }
        held = now;
        watched.RemoveWhere(c => c.Removed);
        countedDead.RemoveWhere(c => c.Removed);
    }

    private static bool OnBoard(Character character) =>
        Submarine.MainSub is { } sub && character.Submarine is { Info.IsPlayer: true } where && (where == sub || sub.IsConnectedTo(where));

    private static void OnAttacked(Character victim, Character? attacker, AttackResult result)
    {
        if (attacker is null || attacker == victim || result.Damage <= 0) return;
        if (!attacker.IsHuman || !attacker.IsOnPlayerTeam || !victim.IsOnPlayerTeam) return;
        AttackerOf[victim.Name] = attacker.Name;
    }

    /// <summary>At the end of a round: 5% of the completed missions' rewards go from the crew's bank to the medical fund.</summary>
    internal static string? OnRoundEnded()
    {
        if (GameMain.GameSession is not { Campaign: { } campaign } session || Submarine.MainSub is not { } sub) return null;
        var reward = session.Missions.Where(m => m.Completed).Sum(m => m.GetReward(sub));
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

    internal static void Save(XElement save)
    {
        var element = new XElement(SaveElement, new XAttribute("fund", Fund));
        Justice.Save(element);
        save.Add(element);
    }

    internal static void Load(XElement? loaded)
    {
        Fund = StartingFund;
        NewTrip();
        DonorsToPay.Clear();
        var element = loaded?.DescendantsAndSelf(SaveElement).FirstOrDefault();
        if (element is not null && int.TryParse(element.Attribute("fund")?.Value, out var fund)) Fund = fund;
        Justice.Load(element);
    }

    internal static IEnumerable<string> Describe()
    {
        yield return $"медфонд: {Fund} мк";
        foreach (var (patient, cost) in TreatmentCost.OrderBy(c => c.Key))
        {
            var notes = new List<string>();
            if (Drunk.Contains(patient)) notes.Add("был пьян");
            if (AttackerOf.TryGetValue(patient, out var attacker)) notes.Add($"ранен: {attacker}");
            yield return $"  лечение {patient}: {cost} мк{(notes.Count > 0 ? " (" + string.Join(", ", notes) + ")" : "")}";
        }
        foreach (var drunk in Drunk.Where(d => !TreatmentCost.ContainsKey(d))) yield return $"  {drunk}: был пьян (лечения не было)";
        foreach (var (donor, amount) in DonorsToPay) yield return $"  к выплате донору {donor.Name}: {amount} мк";
        foreach (var (name, fine, cause) in Deaths) yield return $"  погиб на борту {name} ({cause}): штраф медикам {fine} мк";
        if (Requested.Count > 0) yield return $"  медик просил (купить первым): {string.Join(", ", Requested.Select(Census.DisplayName))}";
    }
}
