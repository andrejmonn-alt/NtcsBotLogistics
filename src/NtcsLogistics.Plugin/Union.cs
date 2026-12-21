using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using NtcsLogistics.Core;

namespace NtcsLogistics;

/// <summary>
/// Trade-union people a docked RKKF shuttle (the Komarik) may bring: traders — two kits of supplies for the bank and the ore lying
/// in our sub bought, at the union price (−30% on excellent terms, −15% on normal); or agitators — two of them walk our rooms with
/// RKKF theses, our sailors may come over to the RKKF side, the crew pulls together, and one sailor of the RKKF's mind unhappy
/// aboard may leave with them as a volunteer. (Union workers are the shuttle's own repair crew.)
/// </summary>
internal sealed class UnionCrew
{
    internal enum Kind { Traders, Agitators }

    private static readonly Random random = new();
    private readonly RkkfVisit host;
    private readonly DockingPort ours;
    private readonly float discount;
    private readonly Func<bool> docked;
    private double start;
    private bool started;
    internal Kind What { get; }
    internal bool Done { get; private set; }
    internal string FinalLine { get; private set; } = "";

    internal UnionCrew(Kind what, RkkfVisit host, DockingPort ours, float discount, Func<bool> docked)
    {
        What = what;
        this.host = host;
        this.ours = ours;
        this.discount = discount;
        this.docked = docked;
    }

    internal string Title => What == Kind.Traders ? "торговцы профсоюза" : "агитаторы профсоюза";

    private double Elapsed => Timing.TotalTime - start;

    internal void Tell(string text, string key)
    {
        if (host.Commander is not { } cmd) return;
        if (Ustav.Radio(cmd, $"[К1] «{host.Name}», {RkkfVisit.Rank(cmd)} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.union.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"«{host.Name}»: {text}");
    }

    internal void Update(Submarine us)
    {
        if (Done) return;
        if (!started) { started = true; start = Timing.TotalTime; }
        if (What == Kind.Traders) Trade(us); else Agitate(us);
    }

    // ---------------------------------------------------------------- traders

    private static readonly (string Name, (string Id, int Count)[] Items)[] Kits =
    [
        ("медицинский набор", [("antibleeding1", 6), ("antidama1", 4), ("suture", 6), ("tourniquet", 4), ("antibloodloss2", 3)]),
        ("ремонтный набор", [("weldingfueltank", 3), ("fixfoamgrenade", 2), ("fpgacircuit", 1), ("wire", 4)]),
        ("кислородный набор", [("oxygentank", 6), ("oxygeniteshard", 2)]),
        ("топливный набор", [("fuelrod", 1)]),
    ];

    private bool traded;

    private void Trade(Submarine us)
    {
        if (traded) { if (Elapsed > 45) Finish("Торговля окончена. Спасибо, товарищи, до встречи!"); return; }
        traded = true;
        if (GameMain.GameSession?.Campaign is not { } campaign) { Finish("Торговли не вышло."); return; }
        var lines = new List<string>();
        foreach (var (name, items) in Kits.OrderBy(_ => random.Next()).Take(2))
        {
            var list = items.Where(i => ItemPrefab.Prefabs.ContainsKey(i.Id.ToIdentifier())).ToList();
            var cost = (int)Math.Round(list.Sum(i => (ItemPrefab.Prefabs[i.Id.ToIdentifier()].DefaultPrice?.Price ?? 0) * i.Count) * (1 - discount));
            if (list.Count == 0 || cost <= 0 || !campaign.Bank.TryDeduct(cost)) continue;
            Crate(list);
            lines.Add($"{name} за {cost} мк");
        }
        var ore = Item.ItemList.Where(i => !i.Removed && SalvageRules.Minerals.Contains(i.Prefab.Identifier.Value) && Shop.Aboard(i, us)
            && i.GetRootInventoryOwner() is not Character).Take(15).ToList();
        var paid = (int)Math.Round(ore.Sum(i => (i.Prefab.DefaultPrice?.Price ?? 0) * (0.7f + discount)));
        if (ore.Count > 0 && paid > 0)
        {
            foreach (var i in ore) Entity.Spawner?.AddItemToRemoveQueue(i);
            campaign.Bank.Give(paid);
            lines.Add($"скупили руду ({ore.Count} шт.) за {paid} мк");
        }
        var summary = lines.Count == 0 ? "сделок не было (не хватило денег или нечего продать)" : string.Join("; ", lines);
        Tell(lines.Count == 0 ? "Торговли не вышло — в другой раз." : $"Готово: {summary}. Ящик под люком.", "trade");
        host.Print($"РККФ: торговцы профсоюза на «{host.Name}» — {summary}", Color.LightGreen);
    }

    private void Crate(List<(string Id, int Count)> contents)
    {
        if (!ItemPrefab.Prefabs.TryGet("metalcrate".ToIdentifier(), out var cratePrefab)) return;
        Entity.Spawner?.AddItemToSpawnQueue(cratePrefab, ours.Item.WorldPosition - new Vector2(0, 150), onSpawned: crate =>
        {
            foreach (var (id, count) in contents)
                if (ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p))
                    for (var n = 0; n < count; n++) Entity.Spawner?.AddItemToSpawnQueue(p, crate.OwnInventory, onSpawned: Census.MarkOwned);
        });
    }

    // ---------------------------------------------------------------- agitators

    private readonly List<Character> agitators = new();
    private readonly HashSet<ushort> talkedTo = new();
    private double lastSpeech;
    private bool sent, volunteerAsked;

    private static readonly string[] Won =
    [
        "А ведь верно говоришь, товарищ. Я с вами.", "Знаешь... Я давно так думал, только сказать боялся. Записывай меня.",
        "Убедил. С этого дня я за РККФ.",
    ];
    private static readonly string[] Kept =
    [
        "Красиво говоришь. Но я останусь при своём.", "Спасибо, не надо. У меня своя голова на плечах.", "Агитируй кого другого, товарищ.",
    ];

    private void Agitate(Submarine us)
    {
        if (!sent)
        {
            sent = true;
            agitators.AddRange(host.Crew.Where(c => !c.IsDead && !c.IsIncapacitated && c != host.Commander && !c.HasJob("securityofficer")
                && !c.HasJob("mechanic")).Take(2));
            if (agitators.Count == 0) { Finish("Агитаторов на борту нет — в другой раз."); return; }
            Rkkf.GrantAccess(agitators);
            var rooms = Inspection.Rooms(us);
            var home = Hull.HullList.FirstOrDefault(h => h.Submarine == host.Sub);
            for (var i = 0; i < agitators.Count; i++)
                if (agitators[i].AIController is HumanAIController ai)
                    ai.ObjectiveManager.AddObjective(new InspectObjective(agitators[i], ai.ObjectiveManager, rooms.Where((_, k) => k % agitators.Count == i),
                        host.Print, () => docked() && !Done, "Политинформация", seize: false, home: home));
            Tell($"Агитаторы профсоюза поднимаются к вам: {string.Join(", ", agitators.Select(a => a.Name))}. Послушайте их, товарищи.", "agit");
            host.Print($"РККФ: агитаторы профсоюза с «{host.Name}» на борту — {string.Join(", ", agitators.Select(a => a.Name))}", Color.LightBlue);
        }
        var alive = agitators.Where(a => !a.IsDead && !a.IsIncapacitated && a.Submarine == us).ToList();
        if (alive.Count > 0 && Timing.TotalTime - lastSpeech > 18)
        {
            lastSpeech = Timing.TotalTime;
            var a = alive[random.Next(alive.Count)];
            a.Speak(TalkDebate.Thesis(random, "rkkf"), identifier: $"ntcslogistics.agitspeech.{a.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
        }
        foreach (var a in alive)
            foreach (var bot in Character.CharacterList.Where(b => b.IsBot && !b.IsDead && b.IsOurCrew() && !talkedTo.Contains(b.ID)
                         && Vector2.Distance(b.WorldPosition, a.WorldPosition) < 400).ToList())
            {
                talkedTo.Add(bot.ID);
                var side = Morale.Of(bot).Side;
                var id = $"ntcslogistics.agitreply.{bot.ID}".ToIdentifier();
                if (side == "rkkf") { bot.Speak("Я и так ваш, товарищ!", delay: 2, identifier: id, minDurationBetweenSimilar: 30); continue; }
                var chance = side == "none" ? 0.6 : side is "coalition" or "huskcult" ? 0.25 : 0.4;
                if (random.NextDouble() < chance)
                {
                    Morale.Of(bot).Side = "rkkf";
                    bot.Speak(Talk.Pick(random, Won), delay: 2, identifier: id, minDurationBetweenSimilar: 30);
                    host.Print($"РККФ: {bot.Name} перешёл на сторону РККФ (был: {Talk.SideName(side)})", Color.LightGreen);
                }
                else bot.Speak(Talk.Pick(random, Kept), delay: 2, identifier: id, minDurationBetweenSimilar: 30);
            }
        if (Elapsed < 150) return;
        if (!volunteerAsked)
        {
            volunteerAsked = true;
            var volunteer = Character.CharacterList.Where(b => b.IsBot && !b.IsDead && !b.IsIncapacitated && b.IsOurCrew() && Morale.Of(b).Side == "rkkf"
                    && !b.HasJob("captain")
                    && Character.CharacterList.Where(o => o != b && !o.IsDead && o.IsHuman && o.IsOurCrew()).Select(o => Esteem.Of(b.Name, o.Name)).DefaultIfEmpty(0).Average() < -10)
                .FirstOrDefault();
            if (volunteer is not null && random.NextDouble() < 0.5)
            {
                volunteer.Speak("Ухожу к ним, ребята. Здесь мне не жизнь. Не поминайте лихом.", identifier: "ntcslogistics.volunteer".ToIdentifier(), minDurationBetweenSimilar: 60);
                volunteer.SetOriginalTeamAndChangeTeam(CharacterTeamType.FriendlyNPC);
                host.Crew.Add(volunteer);
                agitators.Add(volunteer);
                Ustav.Banner($"{volunteer.Name} уходит добровольцем на «{host.Name}».");
                host.Print($"РККФ: {volunteer.Name} ушёл добровольцем на «{host.Name}» — недоволен экипажем", Color.Orange);
            }
        }
        if (!BackAboard(agitators.Where(a => !a.IsDead && !a.IsIncapacitated).ToList(), 240)) return;
        Esteem.Solidarity(3, "после политинформации");
        Finish("Спасибо, что выслушали, товарищи. Пролетарии Европы, соединяйтесь!");
    }

    private bool BackAboard(List<Character> people, double limit)
    {
        var home = Hull.HullList.FirstOrDefault(h => h.Submarine == host.Sub);
        var outside = people.Where(c => c.Submarine != host.Sub).ToList();
        if (outside.Count == 0 || home is null || Elapsed > limit) return true;
        foreach (var c in outside)
            if (c.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.OfType<AIObjectiveGoTo>().Any(o => o.Target == home))
            {
                ai.ObjectiveManager.Objectives.RemoveAll(o => o is InspectObjective);
                ai.ObjectiveManager.AddObjective(new AIObjectiveGoTo(home, c, ai.ObjectiveManager) { CloseEnough = 100 });
            }
        return false;
    }

    private void Finish(string line)
    {
        FinalLine = line;
        Done = true;
    }
}
