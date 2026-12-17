using System.Xml.Linq;
using Barotrauma;
using NtcsLogistics.Core;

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

    private static Dictionary<Item, Character> held = new();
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
        foreach (var (item, holder) in held)
        {
            if (!item.Removed) continue;
            var patient = holder.SelectedCharacter is { IsHuman: true } selected ? selected : holder;
            var price = item.Prefab.DefaultPrice?.Price ?? 0;
            if (price > 0) TreatmentCost[patient.Name] = TreatmentCost.GetValueOrDefault(patient.Name) + price;
        }

        var now = new Dictionary<Item, Character>();
        foreach (var character in Character.CharacterList)
        {
            if (!character.IsHuman || !character.IsOnPlayerTeam || character.Removed) continue;

            if (watched.Add(character)) character.OnAttacked += (attacker, result) => OnAttacked(character, attacker, result);
            if (!character.IsDead && Blood.Strength(character, "drunk") > 10) Drunk.Add(character.Name);

            if (character.Inventory is null) continue;
            foreach (var item in character.Inventory.AllItems)
            {
                if (item.Prefab.Category.HasFlag(MapEntityCategory.Medical)) now[item] = character;
            }
        }
        held = now;
        watched.RemoveWhere(c => c.Removed);
    }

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

    internal static void Save(XElement save) => save.Add(new XElement(SaveElement, new XAttribute("fund", Fund)));

    internal static void Load(XElement? loaded)
    {
        Fund = StartingFund;
        NewTrip();
        DonorsToPay.Clear();
        var element = loaded?.DescendantsAndSelf(SaveElement).FirstOrDefault();
        if (element is not null && int.TryParse(element.Attribute("fund")?.Value, out var fund)) Fund = fund;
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
    }
}
