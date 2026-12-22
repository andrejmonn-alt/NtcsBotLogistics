using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Convictions aboard.
/// <list type="bullet">
/// <item>Who believes in what: the campaign's first crew — 50% RKKF, 40% separatists, 10% Coalition; anyone hired later takes after
/// the outpost: at the separatists' half RKKF, half separatists; at the Coalition's 80% Coalition, 10% Husk Church, 10% clowns;
/// at the Descendants' a Descendant; elsewhere as the first crew.</item>
/// <item>We hit, shoot at or kill the people (or the sub) of a faction: a supporter of it aboard comes to whoever did it and gives
/// him a piece of his mind.</item>
/// <item>We kill many of them (three and more): now and then (rarely) a supporter comes with a gun, aims for three seconds — "and what
/// stops me shooting you now?" — and lowers it. The crew answers: the others demand he go for organs, his own camp defends him;
/// if the demanding side is larger, the Security sentence goes through (the ID card, then the medic).</item>
/// </list>
/// </summary>
internal static class Ideology
{
    private static readonly Random random = new();
    /// <summary>The campaign's first crew is being formed (until the first departure).</summary>
    internal static bool FreshCrew;
    private static readonly Dictionary<string, double> scolded = new();
    private static readonly Dictionary<(string Who, string Faction), int> kills = new();
    private static bool threatened;
    private static Action<string, Color?> log = (_, _) => { };

    internal static void Reset() => threatened = false;

    /// <summary>The conviction of a man joining us now.</summary>
    internal static string SideFor(Random r)
    {
        var roll = r.NextDouble();
        string First() => roll < 0.5 ? "rkkf" : roll < 0.9 ? "separatists" : "coalition";
        if (FreshCrew || !(Outpost.Docked() || Level.Loaded?.Type == LevelData.LevelType.Outpost)) return First();
        return Barter.OutpostFaction() switch
        {
            "separatists" => roll < 0.5 ? "rkkf" : "separatists",
            "coalition" => roll < 0.8 ? "coalition" : roll < 0.9 ? "huskcult" : "clowns",
            "descendants" => "descendants",
            _ => First(),
        };
    }

    private static IEnumerable<Character> Supporters(string faction, Character not) => Character.CharacterList.Where(c => c.IsBot && c != not
        && !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed && c.IsOurCrew() && Morale.Of(c).Side == faction && c.Submarine is not null);

    /// <summary>One of ours hurt (or shot at the sub of) a faction's people: a supporter comes to tell him what he thinks.</summary>
    internal static void Offended(Character culprit, string faction, string what, bool killed = false)
    {
        try
        {
            log = Rkkf.Log;
            if (!culprit.IsOurCrew() || culprit.IsDead) return;
            if (killed) kills[(culprit.Name, faction)] = kills.GetValueOrDefault((culprit.Name, faction)) + 1;
            var supporter = Supporters(faction, culprit)
                .Where(s => !(scolded.TryGetValue(s.Name, out var at) && Timing.TotalTime - at < (killed ? 40 : 120)))
                .OrderBy(s => Vector2.DistanceSquared(s.WorldPosition, culprit.WorldPosition)).FirstOrDefault();
            if (supporter is null) return;
            scolded[supporter.Name] = Timing.TotalTime;
            Esteem.Adjust(supporter.Name, culprit.Name, killed ? -8 : -4);
            // Many of his people killed: now and then, a gun pointed.
            if (killed && !threatened && kills[(culprit.Name, faction)] >= 3 && random.NextDouble() < 0.25 && Gun(supporter) is { } gun
                && supporter.AIController is HumanAIController tai)
            {
                threatened = true;
                tai.ObjectiveManager.AddObjective(new ThreatObjective(supporter, tai.ObjectiveManager, culprit, gun, faction));
                log($"идеология: {supporter.Name} ({Talk.SideName(faction)}) идёт с оружием к {culprit.Name} — убито своих: {kills[(culprit.Name, faction)]}", Color.OrangeRed);
                return;
            }
            if (supporter.AIController is not HumanAIController ai) return;
            var line = string.Format(Talk.Pick(random, killed ? Killed : faction == "rkkf" ? HitRed : Hit), culprit.Name, Talk.SideName(faction), what);
            var go = new GatherObjective(supporter, ai.ObjectiveManager, null, culprit, priority: 20, maxTime: 60);
            go.OnArrive = () =>
            {
                supporter.Speak(line, identifier: $"ntcslogistics.ideo.{supporter.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
                if (culprit.IsBot) culprit.Speak(Talk.Pick(random, Answer), delay: 4, identifier: $"ntcslogistics.ideoans.{culprit.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
                go.ReleaseAt(Timing.TotalTime + 8);
            };
            ai.ObjectiveManager.AddObjective(go);
            log($"идеология: {supporter.Name} ({Talk.SideName(faction)}) идёт ругаться к {culprit.Name} — {what}", Color.Orange);
        }
        catch { }
    }

    private static Item? Gun(Character c) => c.Inventory?.FindItem(i => i.GetComponent<Barotrauma.Items.Components.RangedWeapon>() is not null, recursive: true);

    /// <summary>After the gun was pointed: the crew's answer.</summary>
    internal static void Aftermath(Character gunman, Character target, string faction)
    {
        var near = Character.CharacterList.Where(c => c.IsBot && c != gunman && c != target && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew()
            && Vector2.Distance(c.WorldPosition, gunman.WorldPosition) < 1500).ToList();
        var defend = near.Where(c => Morale.Of(c).Side == faction).ToList();
        var demand = near.Except(defend).ToList();
        var script = new List<(Character, string)>();
        foreach (var d in demand.Take(3)) script.Add((d, string.Format(Talk.Pick(random, Demand), gunman.Name)));
        foreach (var d in defend.Take(2)) script.Add((d, string.Format(Talk.Pick(random, Defend), gunman.Name)));
        foreach (var d in demand) Esteem.Adjust(d.Name, gunman.Name, -10);
        foreach (var d in defend) Esteem.Adjust(d.Name, gunman.Name, 5);
        if (script.Count > 0) Morale.Play(script, $"угроза оружием: {gunman.Name} → {target.Name} (за органы {demand.Count}, защищают {defend.Count})", log);
        if (demand.Count > defend.Count)
        {
            Security.SentenceNow(gunman, $"угрожал оружием {target.Name} — экипаж потребовал приговора ({demand.Count} против {defend.Count})");
            Ustav.Banner($"Экипаж требует приговора: {gunman.Name} угрожал оружием {target.Name}.");
        }
        else log($"идеология: {gunman.Name} отстояли свои ({defend.Count} против {demand.Count})", null);
    }

    private static readonly string[] Hit =
    [
        "{0}, ты зачем по людям ({1}) палишь? Они нам ничего не сделали!", "{0}! Это же {1}! Ты что творишь?!",
        "Ещё раз тронешь людей ({1}), {0}, — будешь иметь дело со мной.", "{0}, {2} — ты в своём уме?",
    ];
    private static readonly string[] HitRed =
    [
        "{0}, ты стреляешь по товарищам из РККФ?! По своим?!", "{0}! Это флот трудящихся, а ты по нему огонь открыл!",
        "Классовую войну с нашими же устроил, {0}? Позор.",
    ];
    private static readonly string[] Killed =
    [
        "{0}... Ты убил человека ({1}). Там были мои люди. Я этого не забуду.", "{0}, ты убийца. У них тоже семьи, у {1}.",
        "Сколько ещё ты их положишь, {0}? Я за {1} — и я всё вижу.", "{0}, однажды за это придётся ответить. Передо мной.",
    ];
    private static readonly string[] Answer = ["Война есть война.", "Они первые начали.", "Отстань. Не до тебя.", "А ты чей вообще?"];
    private static readonly string[] Demand =
    [
        "Он наставил ствол на своего! На органы его!", "Сдать {0} медику, по частям!", "Под трибунал {0}! На органы!",
        "Кто поднял оружие на своих — тому не место среди живых. На разбор!",
    ];
    private static readonly string[] Defend =
    [
        "Не трогайте {0}! Он за своих заступался!", "{0} прав! Вы его довели!", "Только попробуйте — я за {0}.",
        "Он не выстрелил! Значит, человек!",
    ];
}

/// <summary>Walks up with a gun, aims it at the man for three seconds — words, no shot — then lowers it; the crew answers.</summary>
internal sealed class ThreatObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics threat".ToIdentifier();
    protected override bool AllowInAnySub => true;
    private readonly Character target;
    private readonly Item gun;
    private readonly string faction;
    private AIObjectiveGoTo? walk;
    private float elapsed, aiming = -1;

    internal ThreatObjective(Character character, AIObjectiveManager manager, Character target, Item gun, string faction)
        : base(character, manager, priorityModifier: 1)
    {
        this.target = target;
        this.gun = gun;
        this.faction = faction;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 60;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (target.IsDead || target.Removed || gun.Removed) Abandon = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 90) { Abandon = true; return; }
        if (aiming < 0)
        {
            if (Vector2.Distance(character.WorldPosition, target.WorldPosition) > 300 || character.CurrentHull != target.CurrentHull)
            {
                if (!subObjectives.Any())
                    TryAddSubObjective(ref walk, () => new AIObjectiveGoTo(target, character, objectiveManager) { CloseEnough = 220 },
                        onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
                return;
            }
            if (walk is not null) RemoveSubObjective(ref walk);
            if (!character.HeldItems.Contains(gun))
                character.Inventory.TryPutItem(gun, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand });
            aiming = 0;
            character.Speak($"{target.Name}. Ты убил наших. И что мне мешает теперь тебя пристрелить?",
                identifier: $"ntcslogistics.threat.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            Rkkf.Log($"идеология: {character.Name} навёл оружие на {target.Name}", Color.OrangeRed);
        }
        // Aiming, three seconds; the trigger is never pulled.
        aiming += deltaTime;
        character.CursorPosition = target.Position;
        character.SetInput(InputType.Aim, false, true);
        if (aiming < 3) return;
        character.Speak("...Живи. Пока.", identifier: $"ntcslogistics.threatend.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
        IsCompleted = true;
        Ideology.Aftermath(character, target, faction);
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
