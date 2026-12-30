using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Security officer bots: man the turrets when monsters come close (the game's own operator reloads them), a second officer
/// escorts whoever goes outside, and players who keep attacking the crew are warned twice and then lose their ID card: the
/// officer takes it and hands it to the medic, who takes them apart (<see cref="Logistics.SentenceByCard"/>). At an outpost:
/// ammunition for every loader and a revolver with 8 rounds for anyone aboard without a weapon, paid from the crew's bank.
/// </summary>
internal static class Security
{
    private const string Job = "securityofficer";
    private const float Interval = 2;
    /// <summary>Monsters within 50 m: man the guns.</summary>
    private const float BattleRange = 5000;
    /// <summary>Hits less than 10 s apart are one incident (a fight, not ten).</summary>
    private const double IncidentGap = 10;
    /// <summary>Hitting back someone who hit you within 30 s is self-defence.</summary>
    private const double SelfDefence = 30;
    /// <summary>Incidents in a round before the card is taken: the first two are warnings.</summary>
    internal const int Strikes = 3;
    internal const int RoundsPerTurret = 3;

    private static float timer;
    private static readonly Dictionary<Character, int> incidents = new();
    private static readonly Dictionary<(Character Attacker, Character Victim), double> lastHit = new();
    private static readonly Dictionary<Character, double> lastIncident = new();
    private static readonly HashSet<Character> sentenced = new();
    private static readonly Dictionary<Character, double> lastSwitch = new();
    private static Action<string, Color?> log = (_, _) => { };

    /// <summary>Sentenced, or attacked the crew in the last 2 minutes: nobody comes up to him to chat or trade.</summary>
    internal static bool Violent(Character c) => sentenced.Contains(c) || lastIncident.TryGetValue(c, out var t) && Timing.TotalTime - t < 120;

    /// <summary>Sentenced this round (the card was taken for violence or murder).</summary>
    internal static bool IsSentenced(Character c) => sentenced.Contains(c);

    /// <summary>An outsider arrested for an attack on our crew: sentenced like our own (organs; his share to the bank).</summary>
    internal static void Convict(Character c) => sentenced.Add(c);

    private static readonly Dictionary<Character, double> sentenceRetry = new();

    /// <summary>
    /// A sentenced outsider still alive and no medic at him (the medic gave up, was busy or down): the sentence goes to the medic
    /// again, at most every 30 s per person — an arrested outsider is always taken apart.
    /// </summary>
    internal static void RetrySentences()
    {
        if (sentenced.Count == 0) return;
        var now = Timing.TotalTime;
        foreach (var c in sentenced)
        {
            // The dead stay on the list: their death is recorded as the sentence, not as a murder.
            if (c.Removed || c.IsDead) continue;
            if (c.IsOurCrew()) continue;
            if (Logistics.Medics().Any(m => m.AIController is HumanAIController ai
                    && ai.ObjectiveManager.Objectives.OfType<HarvestObjective>().Any(h => h.Target == c))) { sentenceRetry[c] = now; continue; }
            if (now - sentenceRetry.GetValueOrDefault(c, double.MinValue) < 30) continue;
            sentenceRetry[c] = now;
            SentenceNow(c, "чужой под арестом — приговор передан медику снова");
        }
    }

    /// <summary>Officers fit for duty: not drunk (a drunk officer sent to arrest drunks started a knife fight), not under arrest themselves.</summary>
    internal static List<Character> Bots() => Character.CharacterList
        .Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c.HasJob(Job) && Psychosis.Strength(c) < Psychosis.Panic
            && !c.IsHandcuffed && !Brig.IsHeld(c) && !Sleep.IsAsleep(c) && Sobering.Drunk(c) < 20)
        .OrderBy(c => c.ID).ToList();

    internal static void Reset()
    {
        SecurityTeam.Reset();
        Ammo.Reset();
        CorpseStrip.Reset();
        forbidden.Clear();
        lastThreatAt = double.MinValue;
        incidents.Clear();
        lastHit.Clear();
        lastIncident.Clear();
        sentenced.Clear();
        sentenceRetry.Clear();
        toldSentenced.Clear();
        lastRestrain.Clear();
        ffLogged.Clear();
        accidents.Clear();
        boarded = double.MinValue;
        lastSwitch.Clear();
        fightStart.Clear();
    }

    /// <summary>A crew member hit by another (from <see cref="Ledger"/>'s attack hook; both human, both crew). Only players count.</summary>
    private static readonly HashSet<Character> toldSentenced = new();

    private static readonly Dictionary<(ushort, ushort), double> ffLogged = new();
    private static readonly HashSet<(ushort, ushort)> accidents = new();
    /// <summary>When something hostile was last aboard our sub.</summary>
    private static double boarded = double.MinValue;
    /// <summary>He hit him this round by accident, in a fight with something hostile.</summary>
    internal static bool Accident(Character attacker, Character victim) => accidents.Contains((attacker.ID, victim.ID));

    internal static void OnAttacked(Character victim, Character attacker)
    {
        // A body hit again (a laser bolt through the corpse being carried): nothing to judge — it logged "friendly fire" 7 times.
        if (victim.IsDead) return;
        // The one blow of an outraged barterer: answered by the barter, not by the guard.
        if (Barter.Smacked(attacker, victim)) return;
        // A welding torch's slip is an accident: no strike, no grudge — just a yelp.
        if (attacker.HeldItems.Any(i => i.Prefab.Identifier.Value.Contains("weld")))
        {
            if (victim.IsBot)
                victim.Speak(TalkMoods.Weld[Random.Shared.Next(TalkMoods.Weld.Length)], identifier: $"ntcslogistics.weldyelp.{victim.ID}".ToIdentifier(), minDurationBetweenSimilar: 15);
            return;
        }
        // A bot's stray shot or blast in a fight with something hostile next to the victim: friendly fire, an accident — no grudge.
        // (Or one that was there a moment ago: the husk fell half a second before the last round of the burst, and that was «an attack».)
        if (attacker.IsBot && (Timing.TotalTime - boarded < 8
            || Character.CharacterList.Any(m => m.IsHostile() && Vector2.Distance(m.WorldPosition, victim.WorldPosition) < 1500)))
        {
            if (victim.IsBot && !victim.IsIncapacitated)
                victim.Speak(TalkMoods.FriendlyFire[Random.Shared.Next(TalkMoods.FriendlyFire.Length)], identifier: $"ntcslogistics.ff.{victim.ID}".ToIdentifier(), minDurationBetweenSimilar: 15);
            if (!ffLogged.TryGetValue((attacker.ID, victim.ID), out var was) || Timing.TotalTime - was > 10)
                Rkkf.Log($"огонь по своим: {attacker.Name} → {victim.Name} в бою — несчастный случай", null);
            ffLogged[(attacker.ID, victim.ID)] = Timing.TotalTime;
            accidents.Add((attacker.ID, victim.ID));
            return;
        }
        // The victim (a bot) lets it out: shot at, or struck.
        if (victim.IsBot && !victim.IsIncapacitated)
        {
            var shot = attacker.HeldItems.Any(i => i.GetComponent<RangedWeapon>() is not null);
            var lines = shot ? TalkMoods.ShotAt : TalkMoods.Hit;
            victim.Speak(lines[Random.Shared.Next(lines.Length)], identifier: $"ntcslogistics.ouch.{victim.ID}".ToIdentifier(), minDurationBetweenSimilar: 10);
        }
        // What the crew thinks of it: a blow at a crewmate, unless it was security's duty.
        if (!LawfulForce(attacker, victim, Timing.TotalTime)) Esteem.Attacked(attacker, victim);
        if (attacker.IsBot) return;   // a bot in psychosis is disarmed, not tried
        // Already sentenced: said once, not at every blow (it filled the log with thousands of lines).
        if (sentenced.Contains(attacker))
        {
            if (toldSentenced.Add(attacker)) log($"СБ: {attacker.Name} уже осуждён в этом раунде — дальнейшие удары не судятся, его задерживают", null);
            Restrain(attacker);
            return;
        }
        var now = Timing.TotalTime;
        if (LawfulForce(attacker, victim, now)) { log($"СБ: {attacker.Name} применил силу к {victim.Name} по службе — не нарушение", null); return; }
        var selfDefence = StruckFirst(victim, attacker, now);
        Hit(attacker, victim, now);
        if (selfDefence) return;

        if (lastIncident.TryGetValue(attacker, out var last) && now - last < IncidentGap) return;
        lastIncident[attacker] = now;
        Strike(attacker, victim, killed: false);
    }

    private static readonly Dictionary<Character, double> lastRestrain = new();

    /// <summary>
    /// Sentenced and still attacking the crew: every free officer goes to arrest him (stun, handcuffs). Before, the sentence was the
    /// end of it — the card was taken and he went on shooting, fourteen dead with nobody lifting a hand.
    /// </summary>
    private static void Restrain(Character attacker)
    {
        var now = Timing.TotalTime;
        if (attacker.IsDead || attacker.IsHandcuffed || lastRestrain.TryGetValue(attacker, out var t) && now - t < 10) return;
        lastRestrain[attacker] = now;
        var sent = 0;
        foreach (var bot in Bots().Where(b => b.Submarine == attacker.Submarine))
        {
            if (bot.AIController is not HumanAIController { ObjectiveManager: var manager }) continue;
            if (manager.Objectives.OfType<DrunkArrestObjective>().Any(c => c.Target == attacker)) continue;
            manager.AddObjective(new DrunkArrestObjective(bot, manager, attacker, log, "осуждён и продолжает нападать", sedate: false));
            bot.Report($"{attacker.Name}, бросай оружие! Задержание по ст. 6 Устава!", identifier: $"ntcslogistics.restrain.{attacker.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            sent++;
        }
        if (sent > 0) log($"СБ: {attacker.Name} осуждён и продолжает нападать — задерживать идут {sent}", Color.Orange);
    }

    /// <summary>A crew member killed by a player (from the death record): the card is taken at once, no warnings.</summary>
    internal static void OnKilled(Character victim, Character killer)
    {
        if (killer.IsBot || sentenced.Contains(killer)) return;
        if (LawfulForce(killer, victim, Timing.TotalTime) || StruckFirst(victim, killer, Timing.TotalTime))
        {
            log($"СБ: смерть {victim.Name} от {killer.Name} — самооборона или задержание, не убийство", null);
            return;
        }
        Strike(killer, victim, killed: true);
    }

    /// <summary>
    /// A security officer (a player too) may use force on an offender: someone sentenced or held, handcuffed, drunk, or who attacked
    /// the crew in the last minute. Any other blow by an officer is judged like anyone's — the job is no licence.
    /// </summary>
    private static bool LawfulForce(Character attacker, Character victim, double now) => attacker.HasJob(Job)
        && (sentenced.Contains(victim) || victim.IsHandcuffed || Sobering.IsHeld(victim) || Blood.Strength(victim, "drunk") >= 40
            || lastIncident.TryGetValue(victim, out var t) && now - t < 60);

    /// <summary>
    /// A fight between two people starts with the first blow and lasts while blows keep coming (30 s of quiet ends it). Hitting
    /// back is self-defence only for the one who was struck first: a bot that hits back must not make the attacker's next blows
    /// look like self-defence.
    /// </summary>
    private static readonly Dictionary<(Character From, Character To), double> fightStart = new();

    private static void Hit(Character from, Character to, double now)
    {
        if (!lastHit.TryGetValue((from, to), out var last) || now - last > SelfDefence) fightStart[(from, to)] = now;
        lastHit[(from, to)] = now;
    }

    /// <summary>Did <paramref name="other"/> start hitting <paramref name="me"/> before I started hitting him (in the current fight)?</summary>
    private static bool StruckFirst(Character other, Character me, double now)
    {
        if (!lastHit.TryGetValue((other, me), out var theirLast) || now - theirLast > SelfDefence) return false;
        var theirStart = fightStart.GetValueOrDefault((other, me), theirLast);
        return !lastHit.TryGetValue((me, other), out var myLast) || now - myLast > SelfDefence
            || theirStart < fightStart.GetValueOrDefault((me, other), myLast);
    }

    private static void Strike(Character attacker, Character victim, bool killed)
    {
        var count = incidents[attacker] = incidents.GetValueOrDefault(attacker) + 1;

        // The officer is whoever is free and nearest; with none (all down, or none aboard) the sentence still stands.
        var officer = Bots().OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, attacker.WorldPosition)).FirstOrDefault();
        var from = officer is null ? "Гвардия" : $"СБ, {officer.Name}";
        log($"СБ: {attacker.Name} {(killed ? "убил" : "ранил")} {victim.Name} — нарушение {count}/{Strikes}{(officer is null ? " (СБшника-бота нет)" : "")}", Color.Orange);
        // NTCS Bot Logistics: an officer at hand arrests him at once — the guardhouse, and the third arrest the medical inventory
        // (Brig). Without an officer, the old warnings and the card.
        // An attack and a killing alike: arrest, up to three; the third ends in the medical inventory.
        if (officer?.AIController is HumanAIController { ObjectiveManager: var om })
        {
            if (attacker.IsHandcuffed || Brig.IsHeld(attacker) || Sobering.BeingArrested(attacker)) return;
            var why = killed ? $"убийство {victim.Name}" : $"нападение на {victim.Name}";
            om.AddObjective(new DrunkArrestObjective(officer, om, attacker, log, why, sedate: Sobering.Drunk(attacker) >= Sobering.DrunkFrom));
            var next = Brig.Count(attacker) + 1;
            var say = $"{attacker.Name}, стоять! Арест за {why} — {next} из {Brig.Limit}{(next >= Brig.Limit ? ", дальше врачебная инвентаризация" : ", на гауптвахту")}.";
            officer.Report(say, identifier: $"ntcslogistics.warn.{attacker.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
            Ustav.Notice(attacker, $"{from}: {say}");
            return;
        }
        if (count < Strikes)
        {
            var text = count == Strikes - 1 ? $"{attacker.Name}, последнее предупреждение! Ещё раз — и карточка уйдёт врачу."
                                            : $"{attacker.Name}, прекратить нападение на экипаж! Предупреждение {count}.";
            officer?.Report(text, identifier: $"ntcslogistics.warn.{attacker.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
            // Always on his own screen too: the radio goes by headset channel and he may be on another one.
            Ustav.Notice(attacker, $"{from}: {text}");
            return;
        }
        sentenced.Add(attacker);
        var arrest = $"{attacker.Name}, стоять! Задержание по ст. 6 Устава — {(killed ? $"убийство {victim.Name}" : "насилие против экипажа")}. Карточка изымается для разбора.";
        Ustav.Notice(attacker, $"{from}: {arrest}");
        if (officer?.AIController is HumanAIController { ObjectiveManager: var manager })
        {
            manager.AddObjective(new ConfiscateObjective(officer, manager, attacker, log));
            officer.Report(arrest, identifier: $"ntcslogistics.arrest.{attacker.ID}".ToIdentifier(), minDurationBetweenSimilar: 5);
            log($"СБ: {officer.Name} идёт изымать ID-карту у {attacker.Name}", Color.Orange);
        }
        else SentenceNow(attacker, "СБшника нет — приговор передан Медблоку напрямую");
    }

    /// <summary>The sentence carried out without the card (no officer to take it, or no card on him): the nearest medic takes him.</summary>
    internal static void SentenceNow(Character offender, string why)
    {
        var medic = Logistics.Medics().OrderBy(m => Vector2.DistanceSquared(m.WorldPosition, offender.WorldPosition)).FirstOrDefault();
        if (medic is null || Logistics.Instance is not { } logistics)
        {
            log($"СБ: {offender.Name} осуждён, но исполнить некому — нет бота-медика", Color.Orange);
            return;
        }
        log($"СБ: {offender.Name} — {why}", Color.Orange);
        logistics.Sentence(offender, medic);
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        log = print;
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub) return;
        if (SubCache.GetHostiles().Any(c => !c.IsDead && c.Submarine == sub)) boarded = Timing.TotalTime;
        var bots = Bots();
        if (bots.Count == 0) return;
        SecurityTeam.Refresh(bots, sub, print);

        NonLethal(bots);
        Disarm(bots, print);
        Rescue(bots, sub, print);
        Escort(bots, sub, print);
        Nest.Update(bots, sub, Busy, print);
        CorpseStrip.Update(bots, sub, Busy, print);
        ManTurrets(bots, sub);
        Ammo.Update(Interval, bots, sub, print);
    }

    private static string Surname(Character c) => Ranks.Bare(c).Split(' ').LastOrDefault() is { Length: > 0 } s ? s : c.Name;

    private static bool Busy(Character bot) => bot.AIController is HumanAIController ai
        && ai.ObjectiveManager.Objectives.Any(o => o is CasualtyObjective or ConfiscateObjective or EscortObjective or RescueObjective or DisarmObjective or NestObjective or StripObjective or HydrophoneObjective or SweepObjective or ReloadObjective);

    /// <summary>
    /// Against their own crew — a player on a rampage, a bot in psychosis — officers arrest (stun, handcuffs) instead of the game's
    /// lethal "offensive" mode: the punishment is the ID card and the medic, not a bullet.
    /// </summary>
    private static void NonLethal(List<Character> bots)
    {
        foreach (var bot in bots)
        {
            if (bot.AIController is not HumanAIController { ObjectiveManager: var manager }) continue;
            foreach (var combat in manager.Objectives.OfType<AIObjectiveCombat>()
                         .Where(c => c.Mode is AIObjectiveCombat.CombatMode.Offensive or AIObjectiveCombat.CombatMode.Defensive
                             && c.Enemy is { IsHuman: true, IsDead: false } enemy && enemy.IsOurCrew())
                         .ToList())
            {
                manager.Objectives.Remove(combat);
                if (combat.Enemy.IsHandcuffed || Sleep.IsAsleep(combat.Enemy) || Sobering.BeingArrested(combat.Enemy)) continue;
                // Not the game's arrest (it fights with whatever it holds — the diving knife): ours — up close, asleep, cuffed.
                manager.AddObjective(new DrunkArrestObjective(bot, manager, combat.Enemy, log, "нападение на экипаж", sedate: false));
                log($"СБ: {bot.Name} не стреляет в {combat.Enemy.Name} — задержание", Color.Orange);
            }
        }
    }

    /// <summary>A bot in deep psychosis with a gun: the nearest free officer takes his weapons away.</summary>
    private static void Disarm(List<Character> bots, Action<string, Color?> print)
    {
        var handled = bots.SelectMany(b => b.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<DisarmObjective>().Select(o => o.Target) : Enumerable.Empty<Character>()).ToHashSet();
        foreach (var mad in Character.CharacterList.Where(c => c.IsBot && !c.IsDead && c.IsOurCrew() && c.Submarine is not null
                     && Psychosis.Strength(c) >= Psychosis.Violent && Psychosis.Gun(c) is not null && !handled.Contains(c)))
        {
            // The guard goes; a gunner only when there is no guard or no alarm (SecurityTeam).
            var alarm = Readiness.Current >= Readiness.Grade.Боевая;
            var officer = bots.Where(b => b != mad && !Busy(b) && b.Submarine == mad.Submarine && SecurityTeam.Guards(b, alarm))
                .OrderBy(SecurityTeam.GuardRank).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, mad.WorldPosition)).FirstOrDefault()
                ?? bots.Where(b => b != mad && !Busy(b) && b.Submarine == mad.Submarine)
                .OrderBy(SecurityTeam.GuardRank).ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, mad.WorldPosition)).FirstOrDefault();
            if (officer?.AIController is not HumanAIController ai) return;
            ai.ObjectiveManager.AddObjective(new DisarmObjective(officer, ai.ObjectiveManager, mad, print));
            officer.Report($"{mad.Name} невменяем и вооружён — разоружение, ст. 6 Устава.", identifier: $"ntcslogistics.disarmgo.{mad.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            print($"СБ: {officer.Name} идёт разоружать {mad.Name} (психоз {(int)Psychosis.Strength(mad)})", Color.Orange);
        }
    }

    /// <summary>
    /// A crew member unconscious (or dead) outside the sub: the nearest free officer — the escort first — swims out and drags him
    /// to the medical bay. Out there it is too dangerous for the medic.
    /// </summary>
    private static readonly Dictionary<Character, double> rescueTried = new();
    /// <summary>Who could not get to whom, and when: another goes next time.</summary>
    private static readonly Dictionary<(ushort Rescuer, ushort Victim), double> rescueFailed = new();
    internal static void RescueFailed(Character rescuer, Character victim) => rescueFailed[(rescuer.ID, victim.ID)] = Timing.TotalTime;
    private static bool FailedLately(Character b, Character victim) => rescueFailed.TryGetValue((b.ID, victim.ID), out var at) && Timing.TotalTime - at is >= 0 and < 120;

    private static void Rescue(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        foreach (var gone in rescueTried.Keys.Where(c => c.Removed).ToList()) rescueTried.Remove(gone);
        var rescuing = Life.Bots().Concat(bots).Distinct().SelectMany(b => b.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<RescueObjective>().Select(o => o.Target) : Enumerable.Empty<Character>()).ToHashSet();
        var down = Character.CharacterList.Where(c => c.IsHuman && !c.Removed && c.IsOurCrew() && c.Submarine is null
            && (c.IsDead || c.IsIncapacitated) && c.SelectedBy is null && !rescuing.Contains(c)
            // A rescue that gave up (no path out, the walk dropped) is not handed to the next officer 2 s later: round 6 sent three
            // of them after Maurice Banks one after another, every 2 s for a minute, between them and the capacitors.
            && !(rescueTried.TryGetValue(c, out var at) && Timing.TotalTime - at < (c.IsDead ? 30 : 8))
            && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 30000)
            .OrderBy(c => c.IsDead ? 1 : 0);
        foreach (var victim in down)
        {
            var alarm = Readiness.Current >= Readiness.Grade.Боевая;
            var rescuer = bots.Where(b => b != victim && (victim.CurrentHull is not null || !Morale.AfraidOutside(b)) && !(b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is ConfiscateObjective or RescueObjective or CasualtyObjective))
                    && SecurityTeam.Guards(b, alarm))
                .OrderBy(b => FailedLately(b, victim) ? 1 : 0)
                .ThenBy(b => b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is EscortObjective e && e.Target == victim) ? 0 : 1)
                .ThenBy(SecurityTeam.GuardRank)
                .ThenBy(b => Vector2.DistanceSquared(b.WorldPosition, victim.WorldPosition))
                .FirstOrDefault();
            // No officer, or he has just failed to reach a living man: a mechanic or an assistant who can dive goes.
            if (!victim.IsDead && (rescuer is null || FailedLately(rescuer, victim)))
                rescuer = Life.Bots().Where(b => b != victim && (b.HasJob("mechanic") || b.HasJob("assistant")) && b != Navigator.Bot() && Life.Able(b) && b.Submarine == sub
                        && !b.LockHands && CanDive(b, sub) && !FailedLately(b, victim)
                        && !(b.AIController is HumanAIController a && a.ObjectiveManager.Objectives.Any(o => o is RescueObjective or MiningObjective or SteamWeldObjective)))
                    .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, victim.WorldPosition)).FirstOrDefault() ?? rescuer;
            if (rescuer?.AIController is not HumanAIController ai) return;
            ai.ObjectiveManager.Objectives.RemoveAll(o => o is EscortObjective e && e.Target == victim);
            rescueTried[victim] = Timing.TotalTime;
            ai.ObjectiveManager.AddObjective(new RescueObjective(rescuer, ai.ObjectiveManager, victim, Logistics.FindMedbay(rescuer), print));
            rescuer.Report(victim.IsDead ? $"Забираю тело {victim.Name} на борт." : $"{victim.Name} без сознания снаружи — иду за ним!",
                identifier: $"ntcslogistics.rescue.{victim.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            print($"СБ: {rescuer.Name} вытаскивает {victim.Name} ({(victim.IsDead ? "погиб" : "без сознания")}) с забортья в медотсек", Color.Orange);
        }
    }

    private static readonly Identifier DivingTag = "diving".ToIdentifier();

    /// <summary>A respected mechanic outside: a free assistant volunteers to go with him (when no officer of the guard already does).</summary>
    private static void MateEscort(Submarine sub, Action<string, Color?> print)
    {
        var escorted = Character.CharacterList.SelectMany(b => b.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<EscortObjective>().Select(o => o.Target) : Enumerable.Empty<Character>()).ToHashSet();
        foreach (var mech in Character.CharacterList.Where(c => c.HasJob("mechanic") && !c.IsDead && c.IsOurCrew() && c.Submarine is null
                     && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 30000 && !escorted.Contains(c) && Esteem.Respected(c)))
        {
            var mate = Character.CharacterList.FirstOrDefault(h => h.IsBot && h.HasJob("assistant") && h != Navigator.Bot() && !h.IsDead && !h.IsIncapacitated
                && h.IsOurCrew() && h.Submarine == sub && !Busy(h) && CanDive(h, sub));
            if (mate?.AIController is not HumanAIController ai) return;
            ai.ObjectiveManager.AddObjective(new EscortObjective(mate, ai.ObjectiveManager, mech));
            mate.Report($"{mech.Name}, я с тобой за борт — подстрахую.", identifier: $"ntcslogistics.mateescort.{mech.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"коллектив: {mate.Name} вызвался страховать {mech.Name} снаружи (механика уважают)", Color.LightGreen);
        }
    }

    /// <summary>Wears or carries a diving suit, or a free one hangs somewhere aboard (not on anyone).</summary>
    private static bool CanDive(Character guard, Submarine sub) =>
        !Morale.AfraidOutside(guard) && (guard.Inventory.FindItem(i => i.HasTag(DivingTag), recursive: true) is not null
        || Item.ItemList.Any(i => i.Submarine == sub && i.HasTag(DivingTag) && i.GetRootInventoryOwner() is not Character));

    /// <summary>The second officer (and any after him) follows a crew member who is outside.</summary>
    private static void Escort(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        // A monster near: the guard's battle drill takes the escort off again (Guard.Battle). Before, one order gave it and the other took it
        // away every two seconds, 134 times in ten minutes, the gun drawn and put away each time (26 Dec, 16:17–16:27).
        if (Guard.InBattle) return;
        MateEscort(sub, print);
        if (bots.Count < 2) return;
        var escorted = bots.SelectMany(b => b.AIController is HumanAIController ai
            ? ai.ObjectiveManager.Objectives.OfType<EscortObjective>().Select(o => o.Target) : Enumerable.Empty<Character>()).ToHashSet();
        var divers = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && !c.HasJob(Job)
            && c.Submarine is null && Vector2.Distance(c.WorldPosition, sub.WorldPosition) < 30000 && !escorted.Contains(c));
        foreach (var diver in divers)
        {
            // Only an officer who has a suit or can take a free one: without it he stands at the airlock calling for diving gear.
            // The guard first; a gunner only with no guard on the watch and no alarm (SecurityTeam). With no watch bill (one officer)
            // the second officer and after, as before.
            var alarm = Readiness.Current >= Readiness.Grade.Боевая;
            var guard = SecurityTeam.HasGuard()
                ? bots.Where(b => !Busy(b) && CanDive(b, sub) && SecurityTeam.Guards(b, alarm)).OrderBy(SecurityTeam.GuardRank).FirstOrDefault()
                : bots.Skip(1).FirstOrDefault(b => !Busy(b) && CanDive(b, sub) && SecurityTeam.Guards(b, alarm));
            if (guard?.AIController is not HumanAIController ai) return;
            ai.ObjectiveManager.AddObjective(new EscortObjective(guard, ai.ObjectiveManager, diver));
            guard.Report($"{diver.Name}, сопровождение за бортом обеспечиваю.", identifier: $"ntcslogistics.escort.{diver.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            print($"СБ: {guard.Name} сопровождает {diver.Name} снаружи", Color.LightBlue);
        }
    }

    /// <summary>
    /// Turret posts (<see cref="SecurityTeam"/>). At any alarm (from «Боевая готовность» up) or with monsters close, every gunner
    /// with no player's order takes HIS post — the periscope he was given, or, when there are fewer gunners than periscopes, the best
    /// one in his sector: the one whose gun can aim at the nearest monster, else the one he is at, else the nearest. Of a periscope
    /// that works two guns (the Legat's torpedo tube and chaingun) he is ordered to the gun that can fire now: not a closed torpedo
    /// tube, not one with a nuclear round next. A post whose owner is down is taken by a gunner whose own sector has nothing to fire.
    /// Guards and the hydrophone operator never take a gun (they did, and two officers crowded one chair while the arrests waited).
    /// At «Отбой» with no monster near for 30 s the posts the mod gave out are dropped.
    /// </summary>
    private static void ManTurrets(List<Character> bots, Submarine sub)
    {
        // At an outpost: no gunnery (nor reports about it); the posts the mod gave out are dropped.
        if (Level.IsLoadedOutpost || Outpost.Docked())
        {
            DropPosts(bots);
            return;
        }
        // Hostiles, our crew and turrets from the shared cache (tester's fix).
        var enemies = new List<Character>();
        // From 95 m: torpedoes and rockets are for the far ones, and every gunner is at his gun before they come.
        var range = Guard.FarReach + sub.Borders.Width / 2f;
        var rangeSq = range * range;
        var hostiles = SubCache.GetHostiles();
        for (int i = 0; i < hostiles.Count; i++)
            if (Vector2.DistanceSquared(hostiles[i].WorldPosition, sub.WorldPosition) < rangeSq) enemies.Add(hostiles[i]);
        if (enemies.Count > 1)
            enemies.Sort((a, b) => Vector2.DistanceSquared(a.WorldPosition, sub.WorldPosition).CompareTo(Vector2.DistanceSquared(b.WorldPosition, sub.WorldPosition)));
        var now = Timing.TotalTime;
        if (enemies.Count > 0) lastThreatAt = now;
        var alarm = Readiness.Current >= Readiness.Grade.Боевая;
        if (enemies.Count == 0 && !alarm)
        {
            if (now - lastThreatAt > 30) DropPosts(bots);
            return;
        }
        if (!OrderPrefab.Prefabs.TryGet("operateweapons".ToIdentifier(), out var prefab)) return;

        // Posts a player ordered someone to (or holds himself through an order) are not ours to give out.
        var takenPosts = new HashSet<SecurityTeam.Post>();
        foreach (var c in SubCache.GetOurCrew())
            foreach (var o in c.CurrentOrders ?? new List<Order>())
                if (o.Identifier == "operateweapons" && o.TargetItemComponent?.Item is { } t && o.OrderGiver is not null && SecurityTeam.PostOf(t) is { } tp)
                    takenPosts.Add(tp);
        var posts = SecurityTeam.Posts(sub);

        // A gun of the post that can fire now (for this officer), the one that can aim at the threat first, a plain gun before a tube.
        (Item Item, Turret Turret)? Gun(SecurityTeam.Post post, Character bot, Character? threat)
        {
            var ready = post.Guns.Where(g => !g.Item.Removed && g.Item.Condition > 0 && !g.Item.IgnoreByAI(bot)).ToList();
            if (ready.Count == 0) return null;
            // A creature far off: the tube or the launcher first; else the plain gun.
            var big = threat is not null && Mechanic.DistanceToHull(sub, threat.WorldPosition) >= Guard.FarFrom;
            return ready.OrderBy(g => threat is not null && g.Turret.IsWithinAimingRadius(threat.WorldPosition) ? 0 : 1)
                .ThenBy(g => Guard.Explosive(g.Item) == big ? 0 : 1).First();
        }
        bool Aims(SecurityTeam.Post p, Character bot, Character? threat) =>
            threat is not null && Gun(p, bot, threat) is { } g && g.Turret.IsWithinAimingRadius(threat.WorldPosition);

        var officers = bots.Where(b => SecurityTeam.Shoots(b) && !Busy(b) && !(b.CurrentOrders ?? new List<Order>())
            .Any(o => o.Identifier != "dismissed" && !(o.Identifier == "operateweapons" && o.OrderGiver is null))).ToList();
        // Guards and the hydrophone operator: off any post the mod gave them.
        foreach (var b in bots.Where(b => !SecurityTeam.Shoots(b)))
            if (b.CurrentOrders?.FirstOrDefault(o => o.Identifier == "operateweapons" && o.OrderGiver is null) is { } post)
                b.SetOrder(post.GetDismissal(), isNewOrder: true, speak: false, force: true);
        // Posts whose owner is at his post or about to be: not for the others.
        var owned = officers.SelectMany(b => SecurityTeam.SectorOf(b).Count == 1 ? SecurityTeam.SectorOf(b) : Array.Empty<SecurityTeam.Post>()).ToHashSet();

        for (var n = 0; n < officers.Count; n++)
        {
            var bot = officers[n];
            Character? threat = enemies.Count > 0 ? enemies[n % enemies.Count] : null;
            var currentItem = bot.CurrentOrders?.FirstOrDefault(o => o.Identifier == "operateweapons")?.TargetItemComponent?.Item;
            var current = currentItem is null ? null : SecurityTeam.PostOf(currentItem);
            var mine = SecurityTeam.SectorOf(bot).Where(p => !takenPosts.Contains(p) && Gun(p, bot, threat) is not null).ToList();
            // Nothing to fire in his own sector (a closed tube, a nuclear round, a wrecked gun): a free post nobody owns or whose owner is down.
            if (mine.Count == 0)
                mine = posts.Where(p => !takenPosts.Contains(p) && !owned.Contains(p) && Gun(p, bot, threat) is not null).ToList();
            var from = threat?.WorldPosition ?? bot.WorldPosition;
            var best = mine.Where(p => Aims(p, bot, threat)).OrderBy(p => Vector2.DistanceSquared(p.Controller.WorldPosition, from)).FirstOrDefault()
                       ?? (current is not null && mine.Contains(current) ? current : null)
                       ?? mine.OrderBy(p => Vector2.DistanceSquared(p.Controller.WorldPosition, bot.WorldPosition)).FirstOrDefault();
            // He stays where he is while his gun can still aim at any of them, and moves at most once in 20 s.
            var keep = current is not null && mine.Contains(current) && (current == best || threat is null
                || enemies.Any(e => Aims(current, bot, e)) || now - lastSwitch.GetValueOrDefault(bot, double.MinValue) < 20);
            var post = keep ? current : best;
            if (post is null)
            {
                if (bot.CurrentOrders?.FirstOrDefault(o => o.Identifier == "operateweapons" && o.OrderGiver is null) is { } bad)
                    bot.SetOrder(bad.GetDismissal(), isNewOrder: true, speak: false, force: true);
                continue;
            }
            takenPosts.Add(post);
            if (Gun(post, bot, threat) is not { } gun) continue;
            if (currentItem == gun.Item) continue;   // already ordered to this very gun
            if (post != current) lastSwitch[bot] = now;
            bot.SetOrder(new Order(prefab, gun.Item, gun.Turret).WithManualPriority(CharacterInfo.HighestManualOrderPriority),
                isNewOrder: true, speak: false, force: true);
            if (post == current) continue;   // the other gun of the same periscope: no report
            var head = Bots().Where(b => b.HasJob(Job)).OrderBy(b => b.ID).FirstOrDefault() ?? bot;
            if (threat is null)
            {
                Ustav.Collect("posts", head, Channel.Guard, "Тревога. К орудиям: ", Surname(bot));
                continue;
            }
            var diff = threat.WorldPosition - sub.WorldPosition;
            var side = (Math.Abs(diff.X) > Math.Abs(diff.Y)) ? (diff.X > 0 ? "справа" : "слева") : (diff.Y > 0 ? "сверху" : "снизу");
            // Short: «Цель справа. К орудиям: Ramos, Chiu.» — the long list of guns and names covered half the screen.
            Ustav.Collect("posts", head, Channel.Guard, $"Цель {side}. К орудиям: ", Surname(bot));
        }
    }

    private static double lastThreatAt = double.MinValue;

    private static readonly Dictionary<Item, bool> forbidden = new();

    /// <summary>
    /// A gun whose periscope stands in the surgery, the reanimation, the trauma room or at the helm: not a post for security — an
    /// officer at the periscope of the Legat's surgery stood in the surgeons' way, two more crowded the navigator's room.
    /// </summary>
    internal static bool ForbiddenPost(Item turret)
    {
        if (forbidden.TryGetValue(turret, out var known)) return known;
        var result = false;
        try
        {
            foreach (var controller in turret.GetConnectedComponents<Controller>(recursive: true))
            {
                var hull = controller.Item.CurrentHull;
                if (hull is null) continue;
                if (NtcsBotAi.MedicTeam.IsMedicalRoom(hull)
                    || (hull.RoomName ?? "").Contains("навиг", StringComparison.OrdinalIgnoreCase)
                    || (hull.RoomName ?? "").Contains("Command", StringComparison.OrdinalIgnoreCase)
                    || Item.ItemList.Any(i => i.CurrentHull == hull && i.GetComponent<Steering>() is not null))
                { result = true; break; }
            }
        }
        catch { /* wiring we cannot read: allowed */ }
        if (forbidden.Count > 500) forbidden.Clear();
        forbidden[turret] = result;
        return result;
    }

    /// <summary>Drops the turret posts the mod gave out (a player's orders stay).</summary>
    private static void DropPosts(List<Character> bots)
    {
        foreach (var b in bots)
            if (b.CurrentOrders?.FirstOrDefault(o => o.Identifier == "operateweapons" && o.OrderGiver is null) is { } post)
                b.SetOrder(post.GetDismissal(), isNewOrder: true, speak: false, force: true);
    }

    /// <summary>
    /// At an outpost: ammunition so that every kind of turret loader aboard has at least 3 units (2 per loader of that kind), the
    /// cheapest kind that fits, put down next to a loader of that kind. With or without a security officer. From the bank above
    /// its reserve — or from all of it when a kind has no ammunition left at all.
    /// </summary>
    internal static IEnumerable<string> BuyAmmo(CampaignMode campaign)
    {
        if (Submarine.MainSub is not { } sub) yield break;
        var turrets = Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<Turret>() is not null).ToList();
        // Loaders are linked to their turret in the editor; the link may have been made from either side.
        var loaders = turrets.SelectMany(t => t.linkedTo.OfType<Item>())
            .Concat(Item.ItemList.Where(i => i.Submarine == sub && i.linkedTo.OfType<Item>().Any(turrets.Contains)))
            .Distinct()
            .Where(i => i.GetComponent<Turret>() is null)
            .Select(i => i.GetComponent<ItemContainer>()).Where(c => c is not null).Select(c => c!)
            .GroupBy(c => c.Item.Prefab.Identifier).ToList();
        if (loaders.Count == 0) { yield return "стоянка, боеприпасы: заряжателей у пушек не нашёл"; yield break; }
        foreach (var kind in loaders)
        {
            var loader = kind.First();
            var want = Math.Max(RoundsPerTurret, 2 * kind.Count());
            var loaderItems = kind.Select(k => k.Item).ToHashSet();
            // Nuclear ones do not count: the bots may not load them. Five in the rack passed for a full stock, and the tubes stood empty.
            var have = Item.ItemList.Count(i => i.Condition > 1 && !loaderItems.Contains(i) && !Blasts.Nuclear(i.Prefab) && loader.CanBeContained(i.Prefab) && Shop.Aboard(i, sub));
            if (have >= want) { yield return $"стоянка, боеприпасы: «{loader.Item.Name}» — {have} из {want}, хватает"; continue; }
            var bought = Shop.Buy(campaign, p => loader.CanBeContained(p) && !Blasts.Nuclear(p), want - have, urgent: have == 0,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, loader.Item.WorldPosition, onSpawned: Census.MarkOwned), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
            if (bought is null) yield return $"стоянка, боеприпасы: для «{loader.Item.Name}» ({have} из {want}) на станции ничего нет";
            else if (bought.Value.Count == 0) yield return $"стоянка, боеприпасы: для «{loader.Item.Name}» нужно ещё {want - have}, но в Фонде обороны не хватает ({Defense.Fund} мк)";
            else
            {
                Bought.Add($"{bought.Value.Name} — {bought.Value.Count} — оборона — {(have == 0 ? "критично" : "важно")}");
                yield return $"стоянка, боеприпасы: куплено {bought.Value.Name} ×{bought.Value.Count} за {bought.Value.Paid} мк из Фонда обороны (для «{loader.Item.Name}», было {have} из {want}) — лежат у заряжателя";
            }
        }
    }

    /// <summary>Rounds each hand gun should have with its owner: two full loads (12 for a revolver).</summary>
    internal const int HandLoads = 2;

    /// <summary>
    /// At an outpost: everyone aboard without a weapon gets a revolver; everyone with a gun gets rounds up to two full loads of it
    /// (in the gun and loose in the pockets together), the cheapest round that fits. From the bank above its reserve — or from all
    /// of it for someone with no rounds at all.
    /// </summary>
    internal static IEnumerable<string> BuyArms(CampaignMode campaign)
    {
        if (Submarine.MainSub is not { } sub) yield break;
        var weapon = "weapon".ToIdentifier();
        var crew = Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Inventory is not null
            && c.Submarine is { } where && (where == sub || sub.IsConnectedTo(where))).ToList();
        // NTCS Bot Logistics: every security officer wants a submachine gun (ПП) — the service weapon he walks his rounds with.
        foreach (var officer in crew.Where(c => c.HasJob(Job) && c.Inventory.FindItem(i => i.Prefab.Identifier.Value is "smg" or "assaultrifle", recursive: true) is null))
        {
            var smg = Shop.Buy(campaign, p => p.Identifier == "smg", 1, urgent: false,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, officer.Inventory), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
            if (smg is not { Count: > 0 })
            {
                yield return smg is null ? "стоянка, оружие: ПП на станции не продают" : $"стоянка, оружие: на ПП для {officer.Name} в Фонде обороны не хватает ({Defense.Fund} мк)";
                break;
            }
            var mags = Shop.Buy(campaign, p => p.Identifier == "smgmagazine", 3, urgent: true,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, officer.Inventory), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
            Bought.Add($"ПП — 1 — служебное оружие СБ ({officer.Name}) — важно");
            yield return $"стоянка, оружие: {officer.Name} (СБ) — куплен ПП и магазинов: {mags?.Count ?? 0} ({smg.Value.Paid + (mags?.Paid ?? 0)} мк)";
        }

        foreach (var person in crew.Where(c => c.Inventory.FindItem(i => i.HasTag(weapon), recursive: true) is null))
        {
            var gun = Shop.Buy(campaign, p => p.Identifier == "revolver", 1, urgent: false,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, person.Inventory), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
            if (gun is not { Count: > 0 })
            {
                yield return gun is null ? "стоянка, оружие: револьверов на станции нет" : $"стоянка, оружие: на револьвер в Фонде обороны не хватает ({Defense.Fund} мк)";
                break;
            }
            var rounds = Shop.Buy(campaign, p => p.Identifier == "revolverround", 6 * HandLoads, urgent: true,
                p => Entity.Spawner?.AddItemToSpawnQueue(p, person.Inventory), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
            Bought.Add($"револьвер — 1 — личное оружие ({person.Name}) — важно");
            yield return $"стоянка, оружие: {person.Name} был без оружия — выдан револьвер и патронов: {rounds?.Count ?? 0} ({gun.Value.Paid + (rounds?.Paid ?? 0)} мк)";
        }

        // Rounds for the guns people already carry.
        foreach (var person in crew)
        {
            foreach (var gun in person.Inventory.FindAllItems(i => i.GetComponent<RangedWeapon>() is not null && i.OwnInventory is not null, recursive: true))
            {
                if (gun.GetComponent<ItemContainer>() is not { } magazine) continue;
                // A bot's blast gun is taken off him (Blasts); and only rounds count — the grenade launcher's flashlight slot bought
                // three flashlights as "ammunition" (round 5, 02:01:22).
                if (person.IsBot && Blasts.BlastGun(gun)) continue;
                bool Round(ItemPrefab p) => magazine.CanBeContained(p) && IsRound(p) && !(person.IsBot && Blasts.BlastAmmo(p));
                if (!ItemPrefab.Prefabs.Any(Round)) continue;
                var want = Math.Max(1, magazine.Capacity * magazine.MaxStackSize) * HandLoads;
                var have = person.Inventory.FindAllItems(i => i != gun && Round(i.Prefab), recursive: true).Count;
                if (have >= want) continue;
                var bought = Shop.Buy(campaign, Round, want - have, urgent: have == 0,
                    p => Entity.Spawner?.AddItemToSpawnQueue(p, person.Inventory), u => Defense.Spendable(campaign, u), m => Defense.Take(campaign, m));
                if (bought is { Count: > 0 } b)
                {
                    Bought.Add($"{b.Name} — {b.Count} — личное оружие ({person.Name}) — {(have == 0 ? "критично" : "важно")}");
                    yield return $"стоянка, оружие: {person.Name} — к «{gun.Name}» куплено {b.Name} ×{b.Count} за {b.Paid} мк (было {have} из {want})";
                }
                else if (bought is { Count: 0 })
                    yield return $"стоянка, оружие: {person.Name} — к «{gun.Name}» нужно ещё {want - have}, но в Фонде обороны не хватает ({Defense.Fund} мк)";
            }
        }
    }

    private static readonly Dictionary<ItemPrefab, bool> rounds = new();

    /// <summary>Something a gun fires (it has a projectile part): not a flashlight or a scope that also fits in the gun.</summary>
    private static bool IsRound(ItemPrefab p)
    {
        if (rounds.TryGetValue(p, out var r)) return r;
        r = p.ConfigElement?.Descendants().Any(e => e.Name.LocalName.Equals("Projectile", StringComparison.OrdinalIgnoreCase)) == true;
        rounds[p] = r;
        return r;
    }

    /// <summary>What was bought at this stop, for one short line in chat (in multiplayer the console is on the server).</summary>
    internal static readonly List<string> Bought = new();

    internal static IEnumerable<string> Describe()
    {
        var bots = Bots();
        yield return bots.Count == 0 ? "в экипаже нет бота-СБ" : "СБ: " + string.Join(", ", bots.Select(b => b.Name));
        if (incidents.Count == 0) yield return "нарушений нет";
        foreach (var (who, n) in incidents)
            yield return $"  {who.Name}: нападений {n} из {Strikes}{(sentenced.Contains(who) ? " — карточка изымается/изъята" : "")}";
    }
}

/// <summary>Takes the offender's ID card and hands it to the medic bot.</summary>
internal sealed class ConfiscateObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics confiscate".ToIdentifier();
    internal Character Offender { get; }

    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? gotoObjective;
    private Item? card;
    private float elapsed;

    internal ConfiscateObjective(Character character, AIObjectiveManager manager, Character offender, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Offender = offender;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Above orders, below emergencies (fire, flooding, monsters inside).
        Priority = Abandon || IsCompleted ? 0 : 85;
        return Priority;
    }

    protected override bool CheckObjectiveState() => IsCompleted;

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        if (elapsed > 300)
        {
            character.Report($"Задержание {Offender.Name} не выполнено. Командарму — доклад для разбора.", identifier: "ntcslogistics.arrestfail".ToIdentifier(), minDurationBetweenSimilar: 30);
            Security.SentenceNow(Offender, "за 5 минут карту не изъяли — приговор исполняется без неё");
            log($"СБ: {character.Name} не смог изъять карту у {Offender.Name} за 5 минут", Color.Orange);
            Abandon = true;
            return;
        }

        if (card is null)
        {
            if (Offender.Removed || Offender.IsDead) { IsCompleted = true; return; }
            if (Vector2.Distance(character.WorldPosition, Offender.WorldPosition) > 150)
            {
                if (Offender.Submarine is null) return;  // outside: wait for him to come back
                Follow(Offender);
                return;
            }
            var name = Offender.Name.Trim();
            card = Offender.Inventory?.FindItem(i => i.GetComponent<IdCard>() is { } c && string.Equals(c.OwnerName?.Trim(), name, StringComparison.OrdinalIgnoreCase), recursive: true)
                ?? Offender.Inventory?.FindItem(i => i.GetComponent<IdCard>() is not null, recursive: true);
            if (card is null)
            {
                character.Report($"{Offender.Name}, ID-карты при себе нет. Приговор исполняется без неё.", identifier: "ntcslogistics.nocard".ToIdentifier(), minDurationBetweenSimilar: 30);
                Security.SentenceNow(Offender, "ID-карты при себе нет — приговор исполняется без неё");
                IsCompleted = true;
                return;
            }
            if (!character.Inventory.TryPutItem(card, character, CharacterInventory.AnySlot))
            {
                // No room in his pockets: the card is no reason to let the sentence go.
                card = null;
                Security.SentenceNow(Offender, $"{character.Name} не смог забрать карту — приговор исполняется без неё");
                IsCompleted = true;
                return;
            }
            character.Report($"ID-карта {Offender.Name} изъята. Передаю Медблоку по решению о взыскании.", identifier: "ntcslogistics.cardtaken".ToIdentifier(), minDurationBetweenSimilar: 10);
            log($"СБ: {character.Name} изъял ID-карту у {Offender.Name}", Color.Orange);
            return;
        }

        var medic = Logistics.Medics().OrderBy(m => Vector2.DistanceSquared(m.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (medic is null)
        {
            character.Report("Медблок не на связи. ID-карта на хранении у Гвардии до разбора.", identifier: "ntcslogistics.nomedic".ToIdentifier(), minDurationBetweenSimilar: 60);
            IsCompleted = true;
            return;
        }
        if (Vector2.Distance(character.WorldPosition, medic.WorldPosition) > 150)
        {
            Follow(medic);
            return;
        }
        if (card.ParentInventory != character.Inventory) { IsCompleted = true; return; } // lost on the way
        Logistics.Instance?.SentenceByCard(character, medic, card);
        IsCompleted = true;
    }

    private void Follow(Character who) => TryAddSubObjective(ref gotoObjective,
        constructor: () => new AIObjectiveGoTo(who, character, objectiveManager) { CloseEnough = 100 },
        onCompleted: () => RemoveSubObjective(ref gotoObjective),
        onAbandon: () => RemoveSubObjective(ref gotoObjective));

    public override void Reset()
    {
        base.Reset();
        gotoObjective = null;
    }
}

/// <summary>Follows a crew member while he is outside; done once he is back aboard (or dead).</summary>
internal sealed class EscortObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics escort".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    public override bool KeepDivingGearOn => true;
    internal Character Target { get; }

    private AIObjectiveContainItem? getTank;
    private PassExitObjective? pass;
    private AIObjectiveGoTo? follow;
    private AIObjectiveGetItem? getGun;
    private AIObjectiveFindDivingGear? getSuit;
    private bool armed;
    private float inside;

    internal EscortObjective(Character character, AIObjectiveManager manager, Character target)
        : base(character, manager, priorityModifier: 1) => Target = target;

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Outside, above the game's own "back to safety" (80) while his suit keeps him safe, or it pulls him back at the hatch.
        Priority = Abandon || IsCompleted ? 0 : character.CurrentHull is null && Mechanic.SafeOutside(character) ? Mechanic.OutsidePriority : 76;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsDead) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        inside = Target.Submarine is not null ? inside + deltaTime : 0;
        if (inside > 5)
        {
            IsCompleted = true;
            Esteem.Deed(character, 2, "escort", $"прикрывал {Target.Name} за бортом", everyone: true, cap: 6);
            return;
        }
        if (subObjectives.Any()) return;
        // Never out there unarmed: a gun from the sub first (once).
        if (!armed)
        {
            armed = true;
            if (Psychosis.Gun(character) is null && character.Submarine is not null)
            {
                TryAddSubObjective(ref getGun,
                    constructor: () => new AIObjectiveGetItem(character, new[] { "gun".ToIdentifier(), "weapon".ToIdentifier() }, objectiveManager, equip: true),
                    onCompleted: () => RemoveSubObjective(ref getGun),
                    onAbandon: () => RemoveSubObjective(ref getGun));
                return;
            }
        }
        // Never out without a suit that holds the depth; outside without protection: back in.
        if (character.CurrentHull is null && !character.IsProtectedFromPressure) { Abandon = true; return; }
        if (!Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                onCompleted: () => RemoveSubObjective(ref getSuit),
                onAbandon: () => { RemoveSubObjective(ref getSuit); Abandon = true; }))) return;
        // Nor with a tank half spent.
        if (character.Submarine is not null && Exits.LowTank(character) is { } gear)
        {
            TryAddSubObjective(ref getTank, constructor: () => Exits.FreshTank(character, gear, objectiveManager),
                onCompleted: () => RemoveSubObjective(ref getTank), onAbandon: () => { RemoveSubObjective(ref getTank); Abandon = true; });
            return;
        }
        if (character.CurrentHull is not null && Target.Submarine is null && Submarine.MainSub is { } ours && character.Submarine == ours)
        {
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, ours, home: false),
                onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () => { RemoveSubObjective(ref pass); Abandon = true; });
            return;
        }
        TryAddSubObjective(ref follow,
            constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager, repeat: true) { AllowGoingOutside = true, CloseEnough = 200 },
            onCompleted: () => RemoveSubObjective(ref follow),
            onAbandon: () => { RemoveSubObjective(ref follow); Abandon = true; });
    }

    public override void Reset()
    {
        base.Reset();
        follow = null;
        getTank = null;
        pass = null;
        getGun = null;
        getSuit = null;
    }
}

/// <summary>Swims to a crew member lying outside, drags him aboard to the medical bay (or the nearest room of the sub) and lets go.</summary>
internal sealed class RescueObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics rescue".ToIdentifier();
    protected override bool AllowOutsideSubmarine => true;
    protected override bool AllowInAnySub => true;
    public override bool KeepDivingGearOn => true;
    internal Character Target { get; }

    private AIObjectiveContainItem? getTank;
    private PassExitObjective? pass;
    private bool tankTried;
    private readonly Hull? medbay;
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? gotoObjective;
    private float elapsed;
    private int grabFails;
    private AIObjectiveFindDivingGear? getSuit;
    private const float GrabReach = 150;

    internal RescueObjective(Character character, AIObjectiveManager manager, Character target, Hull? medbay, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.medbay = medbay;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // A living man outside comes right after emergencies aboard; a body can wait for the fight to end.
        Priority = Abandon || IsCompleted ? 0 : Target.IsDead ? 60 : 88;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (subObjectives.Any()) return;
        if (elapsed > 300)
        {
            log($"СБ: {character.Name} не смог вытащить {Target.Name} за 5 минут", Color.Orange);
            Release();
            Abandon = true;
            return;
        }
        // Woke up and swims on his own, or someone else has him.
        if (!Target.IsDead && !Target.IsIncapacitated && Target.SelectedBy != character) { IsCompleted = true; return; }
        if (Target.SelectedBy is { } other && other != character) { IsCompleted = true; return; }

        var home = Submarine.MainSub;
        var destination = medbay ?? Hull.HullList.Where(h => h.Submarine == home)
            .OrderBy(h => Vector2.DistanceSquared(h.WorldPosition, character.WorldPosition)).FirstOrDefault();
        if (destination is null) { Abandon = true; return; }

        if (Target.CurrentHull == destination || (medbay is null && Target.Submarine == home))
        {
            Release();
            character.Report($"{Target.Name} эвакуирован на борт. Медблоку — принять.", identifier: $"ntcslogistics.rescued.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 30);
            log($"СБ: {character.Name} доставил {Target.Name} {(medbay is null ? "на борт" : "в медотсек")}", Color.LightGreen);
            IsCompleted = true;
            return;
        }

        if (character.SelectedCharacter != Target)
        {
            // Within arm's reach (1.5 m): take hold. The game's own "can interact" test also wants a clear line of sight, which in
            // open water against the hull or rock is often missing: before, the walk ended 80 cm from him, the test said no, a new
            // walk ended at once, and the officer just floated next to the man.
            if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) <= GrabReach)
            {
                character.SelectCharacter(Target);
                if (character.SelectedCharacter != Target && ++grabFails > 20)
                {
                    log($"СБ: {character.Name} не может взять {Target.Name} (игра не даёт его тащить)", Color.Orange);
                    Abandon = true;
                }
                return;
            }
            // The man lies outside: a suit that holds the depth first.
            if (Target.Submarine is null && !Mechanic.Suited(character, s => TryAddSubObjective(ref getSuit, () => (AIObjectiveFindDivingGear)s,
                    onCompleted: () => RemoveSubObjective(ref getSuit),
                    onAbandon: () => { RemoveSubObjective(ref getSuit); log($"СБ: {character.Name} — нет скафандра на эту глубину, наружу за {Target.Name} не пойдёт", Color.Orange); Abandon = true; }))) return;
            // And air for the way there and back: Владимир Баранов swam out on a nearly empty tank and choked a minute later (16:26–16:31).
            if (!tankTried && Target.Submarine is null && character.Submarine is not null && Exits.LowTank(character) is { } gear)
            {
                tankTried = true;
                TryAddSubObjective(ref getTank, constructor: () => Exits.FreshTank(character, gear, objectiveManager),
                    onCompleted: () => RemoveSubObjective(ref getTank), onAbandon: () =>
                    {
                        RemoveSubObjective(ref getTank);
                        if (!Exits.HasAir(character, 20))
                        {
                            log($"СБ: {character.Name} — баллон пуст, полного нет: наружу за {Target.Name} не пойдёт", Color.Orange);
                            Abandon = true;
                        }
                    });
                return;
            }
            // Out through whichever airlock opens: every one is tried before he gives up.
            if (Target.Submarine is null && character.CurrentHull is not null && home is not null && character.Submarine == home)
            {
                TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, home, home: false),
                    onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () =>
                    {
                        RemoveSubObjective(ref pass);
                        log($"СБ: {character.Name} не вышел к {Target.Name} — ни один шлюз не пустил", Color.Orange);
                        Security.RescueFailed(character, Target);
                        Abandon = true;
                    });
                return;
            }
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { AllowGoingOutside = true, CloseEnough = 60 },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () => { RemoveSubObjective(ref gotoObjective); log($"СБ: {character.Name} не нашёл пути к {Target.Name} — пойдёт другой", Color.Orange); Security.RescueFailed(character, Target); Abandon = true; });
            return;
        }
        grabFails = 0;
        // In with him first, by any airlock that opens; then to the medical bay.
        if (character.Submarine is null && home is not null)
        {
            TryAddSubObjective(ref pass, constructor: () => new PassExitObjective(character, objectiveManager, home, home: true),
                onCompleted: () => RemoveSubObjective(ref pass), onAbandon: () => { RemoveSubObjective(ref pass); Release(); Abandon = true; });
            return;
        }
        TryAddSubObjective(ref gotoObjective,
            constructor: () => new AIObjectiveGoTo(destination, character, objectiveManager) { AllowGoingOutside = true },
            onCompleted: () => RemoveSubObjective(ref gotoObjective),
            onAbandon: () => { RemoveSubObjective(ref gotoObjective); Release(); Abandon = true; });
    }

    private void Release()
    {
        if (character.SelectedCharacter == Target) character.DeselectCharacter();
    }

    public override void Reset()
    {
        base.Reset();
        gotoObjective = null;
        getTank = null;
        pass = null;
        getSuit = null;
    }
}
