using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// People of the station with some business to the players: one on most stops, now and then two. A sick child, goods from under the coat, a
/// beggar, a man who knows who sails the next crossing, dice, a parcel for the next station, a cheap welder, an old hand with stories. The
/// talk is the game's own (<see cref="Dialogs"/>); the money is the crew's bank.
/// </summary>
internal static class Encounters
{
    private static readonly Random random = new();
    private static Action<string, Color?> log = (_, _) => { };
    private static float since;
    private static bool drawn;
    private static readonly HashSet<string> had = new();

    /// <summary>A parcel taken to be handed over at another station: the pay, contraband in it or not, where it is from (kept with the campaign).</summary>
    private static (int Pay, bool Dirty, int From)? parcel;
    private static int lastStop = -1;

    internal static void Reset()
    {
        since = 0;
        drawn = false;
        had.Clear();
        Dialogs.Reset();
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("encounters", new XAttribute("stop", lastStop));
        if (parcel is { } p) e.Add(new XAttribute("pay", p.Pay), new XAttribute("dirty", p.Dirty), new XAttribute("from", p.From));
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        var e = root?.Element("encounters");
        lastStop = (int?)e?.Attribute("stop") ?? -1;
        parcel = (int?)e?.Attribute("pay") is { } pay ? (pay, (bool?)e!.Attribute("dirty") ?? false, (int?)e.Attribute("from") ?? -1) : null;
    }

    private static CampaignMode? Campaign => GameMain.GameSession?.Campaign;

    internal static void Update(float step, Submarine sub, Action<string, Color?> print)
    {
        log = print;
        since += step;
        if (Campaign is not { Map: { } map } || !Level.IsLoadedOutpost || !Outpost.Docked() || since < 25) return;
        // The business is with the players: a crew of bots alone is left in peace.
        if (!Life.Crew().Any(c => !c.IsBot)) return;
        Deliver(map);
        if (drawn) return;
        drawn = true;
        var again = lastStop == map.CurrentLocationIndex;
        lastStop = map.CurrentLocationIndex;
        if (again) return;
        var roll = random.Next(100);
        var count = roll < 25 ? 0 : roll < 75 ? 1 : 2;
        var pool = new List<(string Id, Func<Character, bool> Start)>
        {
            ("sick", Sick), ("goods", Goods), ("beggar", Beggar), ("informer", Informer), ("dice", Dice), ("parcel", Parcel), ("welder", c => Welder(c, sub)), ("veteran", Veteran),
        }.OrderBy(_ => random.Next()).ToList();
        foreach (var (id, start) in pool)
        {
            if (count == 0) break;
            if (Resident() is not { } who) break;
            if (!had.Add(id) || !start(who)) continue;
            count--;
            who.Speak(Talk.Pick(random, Calls), identifier: $"ntcslogistics.encounter.{who.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
            log($"станция: {who.Name} ждёт разговора ({id})", Color.LightBlue);
        }
    }

    /// <summary>Somebody of the station with no trade or task of his own, the nearer to our sub the likelier.</summary>
    private static Character? Resident() => Guests.Station() is not { } station ? null : Character.CharacterList
        .Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.TeamID == CharacterTeamType.FriendlyNPC && c.Submarine == station
            && c.CampaignInteractionType == CampaignMode.InteractionType.None && c.ActiveConversation is null && !c.IsSecurity && !Dialogs.Has(c)
            && !Morale.Talking.Contains(c.ID) && c.Faction != "clowns" && c.Faction != "huskcult")
        .OrderBy(c => Vector2.Distance(c.WorldPosition, Submarine.MainSub!.WorldPosition) * (0.5 + random.NextDouble())).FirstOrDefault();

    // ---------------------------------------------------------------- the means

    private static void Say(Character c, string text) =>
        c.Speak(text, identifier: $"ntcslogistics.encountersay.{c.ID}.{random.Next(1000)}".ToIdentifier(), minDurationBetweenSimilar: 1);

    private static bool Pay(Character to, int sum)
    {
        if (Campaign?.Bank.TryDeduct(sum) == true) return true;
        Say(to, "Да у вас и денег таких нет. Ну, бывайте.");
        return false;
    }

    private static void Reputation(float by, string why)
    {
        if (Campaign?.Map?.CurrentLocation?.Faction is not { } f) return;
        f.Reputation.AddReputation(by);
        log($"станция: {f.Prefab.Name.Value} {by:+0;−0} — {why}", by > 0 ? Color.LightGreen : Color.Orange);
    }

    private static void Hand(Character? to, string id, int count, float condition = 1)
    {
        if (to?.Inventory is null || !ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab)) return;
        for (var n = 0; n < count; n++) Entity.Spawner?.AddItemToSpawnQueue(prefab, to.Inventory, condition: prefab.Health * condition);
    }

    // ---------------------------------------------------------------- the people

    private static readonly string[] Calls = ["Эй, с подлодки! На пару слов.", "Вы ведь с той лодки у причала? Есть разговор.", "Постойте! Дело к вам."];

    private static bool Sick(Character who)
    {
        Dialogs.Ask(who, "У меня ребёнок третий день горит, а в медпункте только руками разводят. Не поможете? Бинты с лекарством или хоть денег на врача, 120 €.",
            ["Держите, вот бинты и болеутоляющее.", "Возьмите 120 € на врача.", "Простите, помочь не можем."], (n, by) =>
        {
            if (n == 0)
            {
                // Out of our own stores aboard, or out of the giver's pockets.
                var ours = new[] { "antibleeding1", "antidama1" }.Select(id => Item.ItemList.FirstOrDefault(i => !i.Removed && i.Condition > 0 && i.Prefab.Identifier == id
                    && (i.GetRootInventoryOwner() is Character h ? h == by : i.Submarine == Submarine.MainSub))).ToList();
                if (ours.Any(i => i is null)) { Say(who, "Так у вас и самих пусто... Спасибо, что хотели."); return; }
                foreach (var i in ours) Entity.Spawner?.AddEntityToRemoveQueue(i!);
                Say(who, "Спасибо вам! Всей станции расскажу, что вы за люди.");
                Reputation(3, "помогли больному ребёнку лекарством");
            }
            else if (n == 1) { if (Pay(who, 120)) { Say(who, "Храни вас глубина. Бегу к врачу!"); Reputation(2, "дали денег на врача"); } }
            else Say(who, "Понятно... Пойду дальше просить.");
        });
        return true;
    }

    private static readonly (string Id, int Count, string Name)[] Wares =
    [
        ("smgmagazine", 3, "три магазина к пистолету-пулемёту"), ("antidama2", 2, "две ампулы морфина"), ("oxygenitetank", 2, "два баллона оксигенита"),
        ("shotgunshell", 12, "дюжина патронов к дробовику"), ("weldingfueltank", 3, "три баллона сварочного топлива"), ("fuelrod", 1, "урановый стержень"),
        ("steroids", 2, "две ампулы стероидов"), ("antirad", 2, "два антирадина"),
    ];

    private static bool Goods(Character who)
    {
        var ware = Wares.OrderBy(_ => random.Next()).FirstOrDefault(w => ItemPrefab.Prefabs.TryGet(w.Id.ToIdentifier(), out var p) && p.DefaultPrice is { Price: > 0 });
        if (ware.Id is null) return false;
        var full = ItemPrefab.Prefabs[ware.Id.ToIdentifier()].DefaultPrice!.Price * ware.Count;
        var price = Math.Max(20, (int)(full * 0.6 / 5) * 5);
        var bad = random.Next(100) < 15;
        void Sell(Character? by, int sum)
        {
            if (!Pay(who, sum)) return;
            Hand(by, ware.Id, ware.Count, bad ? 0.25f : 1);
            Say(who, "По рукам. Вы меня не видели.");
            log($"станция: куплено с рук — {ware.Name} за {sum} €{(bad ? ", товар порченый" : "")}", null);
        }
        Dialogs.Ask(who, $"Тихо, без охраны. Есть {ware.Name}, отдам за {price} €. В магазине такое дороже выйдет. Берёте?",
            [$"Беру за {price} €.", $"Дам {price * 3 / 4} €, не больше.", "Не надо."], (n, by) =>
        {
            if (n == 0) Sell(by, price);
            else if (n == 1) { if (random.Next(2) == 0) Sell(by, price * 3 / 4); else Say(who, "За столько сам съем. Прощайте."); }
            else Say(who, "Как знаете. Другие возьмут.");
        });
        return true;
    }

    private static bool Beggar(Character who)
    {
        Dialogs.Ask(who, "Шахту закрыли, жалованье за полгода так и не отдали. Дайте 60 €, хоть на пайку.",
            ["Держи 60 €.", "Самим не хватает."], (n, _) =>
        {
            if (n == 0) { if (Pay(who, 60)) { Say(who, "Спасибо, товарищ. Не забуду."); Reputation(1, "помогли безработному"); } }
            else Say(who, "Всем не хватает. Кроме начальства.");
        });
        return true;
    }

    private static bool Informer(Character who)
    {
        Dialogs.Ask(who, "Я в диспетчерской служу. Знаю, кто ещё пойдёт вашим маршрутом. 100 €, и скажу.",
            ["Вот 100 €, говори.", "Сами увидим."], (n, _) =>
        {
            if (n == 0)
            {
                // Before the course is laid nobody can tell who will be met: the money stays, he waits.
                if (Rkkf.Forecast() is not { } word) { Say(who, "Вы же ещё курс не выбрали. Проложите на карте и подходите, я подожду."); Informer(who); return; }
                if (Pay(who, 100)) { Say(who, word); Ustav.Banner($"{who.Name}: {word}"); }
            }
            else Say(who, "Увидите, увидите...");
        });
        return true;
    }

    private static bool Dice(Character who)
    {
        Dialogs.Ask(who, "Кости! Больше выбросишь — заберёшь вдвое. Ставка 100 или 300 €. Рискнёшь?",
            ["Ставлю 100 €.", "Ставлю 300 €.", "Не играю."], (n, by) =>
        {
            if (n == 2) { Say(who, "Скучные вы люди, подводники."); return; }
            var stake = n == 0 ? 100 : 300;
            if (!Pay(who, stake)) return;
            // Real dice; an even throw is the house's.
            int mine = random.Next(1, 7) + random.Next(1, 7), his = random.Next(1, 7) + random.Next(1, 7);
            var won = mine > his;
            if (won) Campaign?.Bank.Give(stake * 2);
            Say(who, won ? $"У тебя {mine}, у меня {his}. Твоя взяла, держи {stake * 2} €." : mine == his ? $"По {mine}. Ничья за мной, такие правила." : $"У тебя {mine}, у меня {his}. Деньги мои!");
            log($"станция: кости — {by?.Name} {(won ? "выиграл" : "проиграл")} {stake} €", null);
        });
        return true;
    }

    private static bool Parcel(Character who)
    {
        if (parcel is not null) return false;
        var pay = 150 + random.Next(6) * 25;
        Dialogs.Ask(who, $"Передадите посылку на следующую станцию? Там встретят и заплатят {pay} €. Что внутри, не спрашивайте.",
            ["Передадим.", "Втёмную не возим."], (n, _) =>
        {
            if (n != 0) { Say(who, "Осторожные. Ну, правильно, наверное."); return; }
            parcel = (pay, random.Next(100) < 25, Campaign?.Map?.CurrentLocationIndex ?? -1);
            Say(who, "Вот и славно. Свёрток уже у вас на борту, в трюме. Вас узнают.");
            log($"станция: взята посылка, оплата {pay} €", Color.LightBlue);
        });
        return true;
    }

    private static void Deliver(Map map)
    {
        if (parcel is not { } p || p.From == map.CurrentLocationIndex) return;
        parcel = null;
        if (p.Dirty)
        {
            Campaign?.Bank.Give(p.Pay * 2);
            Ustav.Banner($"Посылку забрали и молча заплатили вдвое: {p.Pay * 2} €. Внутри была контрабанда, и охрана об этом узнала.");
            Reputation(-3, "провезли контрабанду");
        }
        else
        {
            Campaign?.Bank.Give(p.Pay);
            Ustav.Banner($"Посылка доставлена, получено {p.Pay} €.");
        }
        log($"станция: посылка сдана{(p.Dirty ? " (контрабанда)" : "")}", Color.LightGreen);
    }

    private static bool Welder(Character who, Submarine sub)
    {
        var full = CampaignMode.GetHullRepairCost();
        if (full < 100) return false;
        var price = full / 2;
        Dialogs.Ask(who, $"Видел вашу обшивку, живого места нет. На верфи сдерут {full} €. Я с ребятами заварю за {price}.",
            [$"Заваривайте, вот {price} €.", "Обойдёмся."], (n, _) =>
        {
            if (n != 0) { Say(who, "Ну, плавайте, пока плавается."); return; }
            if (!Pay(who, price)) return;
            foreach (var wall in Structure.WallList.Where(w => w.Submarine == sub))
                for (var i = 0; i < wall.SectionCount; i++) wall.SetDamage(i, 0, createNetworkEvent: true, createExplosionEffect: false);
            Say(who, "Готово. Швы ровные, хоть смотрись в них.");
            log($"станция: корпус заварен с рук за {price} €", Color.LightGreen);
        });
        return true;
    }

    private static bool Veteran(Character who)
    {
        Dialogs.Ask(who, "Я тридцать лет на лодках отходил. Поставьте старику за 40 €, расскажу такое, чего в уставе нет.",
            ["Садись, рассказывай. Вот 40 €.", "В другой раз, дед."], (n, by) =>
        {
            if (n != 0) { Say(who, "Другого раза может и не быть, сынок."); return; }
            if (!Pay(who, 40)) return;
            Say(who, Talk.Pick(random, Stories));
            by?.Info?.GiveExperience(120);
            log($"станция: {by?.Name} выслушал ветерана, +120 опыта", null);
        });
        return true;
    }

    private static readonly string[] Stories =
    [
        "Молох на свет идёт. Погасите фонари снаружи и стойте тихо: уйдёт сам. Мы так три раза спаслись.",
        "Реактор не гоняй на полную, когда лодка стоит. Нагрузка упадёт, и поминай как звали. Я видел, как целую смену сварило.",
        "Ядерную торпеду вблизи не пускай никогда. Волна не разбирает, где чужие, а где свои.",
        "Затопило отсек — закрой дверь, а потом кричи. Кто сперва кричит, тот тонет вместе с соседями.",
    ];
}
