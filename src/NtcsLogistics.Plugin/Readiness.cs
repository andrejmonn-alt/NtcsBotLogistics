using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Readiness levels and plans of the RKKF charter (art. 33–44), declared by a bot Командарм on channel 0: the level, the reason,
/// the first orders to the blocks — and each block confirms on its own channel. Levels go up at once and down only after 30 s
/// of calm. Plans: «Щит» (something inside the sub), «Шприц» (husk infection aboard), «Бездна» (an abyss creature).
/// </summary>
internal static class Readiness
{
    internal enum Grade { Отбой, Боевая, Повышенная, Полная }

    private static readonly string[] Names = ["«Отбой»", "«Боевая готовность»", "«Повышенная боевая готовность»", "«Полная боевая готовность»"];

    private static float timer;
    private static Grade level = Grade.Отбой;

    private static bool announced;
    private static double calmSince;
    private static readonly HashSet<string> plans = new();
    internal static bool PlanOn(string name) => plans.Contains(name);

    internal static Grade Current => level;

    internal static void Reset()
    {
        level = Grade.Отбой;
        announced = false;
        plans.Clear();
        abyssState = 0;
        watching.Clear();
    }

    /// <summary>Spectators (the dead, those who joined to watch) who know of the alert.</summary>
    private static readonly HashSet<byte> watching = new();

    /// <summary>
    /// The notices and their horn go to every player, spectators too; but whoever began to watch after an alert was declared never heard
    /// it. He gets the present level (with its horn) once, a few seconds after he starts to watch.
    /// </summary>
    private static void Spectators()
    {
#if SERVER
        if (GameMain.Server is not { } server) return;
        foreach (var client in server.ConnectedClients)
        {
            if (client.Character is { IsDead: false }) { watching.Remove(client.SessionId); continue; }
            if (!client.InGame || !watching.Add(client.SessionId)) continue;
            if (level < Grade.Повышенная) continue;
            Ustav.Notice(client, $"Объявляю {Names[(int)level]}.{(plans.Count > 0 ? $" Планы: {string.Join(", ", plans)}." : "")}");
        }
#endif
    }

    /// <summary>0 — far above the abyss; 1 — within 50 m above its line; 2 — below it.</summary>
    private static int abyssState;

    private static int Abyss(Submarine sub)
    {
        if (Level.Loaded is not { } level || Level.IsLoadedOutpost) return 0;
        var y = sub.WorldPosition.Y - sub.Borders.Height / 2f;
        return y < level.AbyssStart ? 2 : y < level.AbyssStart + 5000 ? 1 : 0;
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is not { } sub || Captain.Bot() is not { } cmd) return;
        var now = Timing.TotalTime;
        Spectators();

        var enemies = Character.CharacterList.Where(c => c.IsHostile()).ToList();
        var inside = enemies.FirstOrDefault(c => c.Submarine == sub);
        var near = enemies.Where(c => Mechanic.DistanceToHull(sub, c.WorldPosition) < 8000).OrderBy(c => Mechanic.DistanceToHull(sub, c.WorldPosition)).ToList();
        var leaks = Gap.GapList.Count(g => Leaks.Real(g, sub));

        // Mines stand still: a contact, never a "massive attack" (a demining job had the crew in suits all the time).
        var movers = near.Count(c => !c.SpeciesName.Value.Contains("mine", StringComparison.OrdinalIgnoreCase));
        Grade wanted; string reason;
        if (Outpost.Docked() || Level.IsLoadedOutpost) { wanted = Grade.Отбой; reason = "стоянка на аванпосте"; }
        else if (inside is not null) { wanted = Grade.Полная; reason = $"проникновение на борт — {Ustav.ContactName(inside)}"; }
        else if (movers >= 3 || leaks >= 3) { wanted = Grade.Полная; reason = movers >= 3 ? $"массированная атака — целей {movers}" : $"пробоин {leaks}"; }
        else if (near.Count > 0 || leaks > 0) { wanted = Grade.Повышенная; reason = near.Count > 0 ? $"контакт — {Ustav.ContactName(near[0])}, {(int)(Mechanic.DistanceToHull(sub, near[0].WorldPosition) / 100)} м" : "пробоина"; }
        else { wanted = Grade.Боевая; reason = "штатный заплыв"; }
        // The abyss itself is an alert, creature or not: below the abyss line «Полная» (suits on, everyone at his post), within
        // 50 m above it «Повышенная». Entering and leaving are announced on the radio and on every screen.
        var depth = Abyss(sub);
        if (depth == 2 && wanted < Grade.Полная) { wanted = Grade.Полная; reason = "мы в бездне"; }
        else if (depth == 1 && wanted < Grade.Повышенная) { wanted = Grade.Повышенная; reason = "подходим к бездне — до неё меньше 50 м"; }
        if (depth != abyssState)
        {
            var line = depth switch
            {
                2 => "Внимание всем! Вошли в бездну. Полная боевая готовность: скафандры, все по постам. Здесь давление и твари бездны.",
                1 when abyssState == 2 => "Вышли из бездны. До неё меньше 50 м — повышенная готовность.",
                1 => "До бездны меньше 50 м. Повышенная готовность, механикам и инженерам — скафандры.",
                _ => abyssState == 0 ? null : "Отошли от бездны.",
            };
            abyssState = depth;
            if (line is not null)
            {
                Ustav.Banner(line);
                cmd.Report(line, channel: Channel.Emergency, identifier: "ntcslogistics.abyss".ToIdentifier(), minDurationBetweenSimilar: 10);
                print($"готовность, бездна: {line}", Color.Orange);
            }
        }

        if (wanted >= level) calmSince = now;
        var change = !announced || wanted > level || (wanted < level && now - calmSince > 30);
        if (change && (wanted != level || !announced))
        {
            var raised = wanted > level || !announced;
            level = wanted;
            announced = true;
            Declare(cmd, level, reason, raised);
            print($"готовность: {Names[(int)level]} — {reason}", Color.Orange);
        }

        Plan(cmd, "Щит", inside is not null, $"проникновение — {(inside is null ? "" : Ustav.ContactName(inside))} в отсеке {inside?.CurrentHull?.DisplayName.Value ?? "?"}",
            "Гвардии — блокировать проходы, охрана шлюзов, задержание; инженерам и механикам — контроль люков и герметизации; медикам — готовность к изоляции.", print);
        var infected = Character.CharacterList.FirstOrDefault(c => c.IsHuman && !c.IsDead && c.IsOurCrew() && c.Submarine == sub
            && (c.CharacterHealth?.GetAfflictionStrengthByIdentifier("huskinfection".ToIdentifier()) ?? 0) > 20);
        Plan(cmd, "Шприц", infected is not null, $"заражение хаском — {infected?.Name}",
            "Медблоку — изоляция и санитарный контроль; экипажу — подчиняться командам медиков; гвардии — охрана изолятора.", print);
        var abyss = enemies.FirstOrDefault(c => AbyssWatch.Is(c)
            && Mechanic.DistanceToHull(sub, c.WorldPosition) < 20000);
        Plan(cmd, "Бездна", abyss is not null || abyssState == 2, abyss is not null ? $"существо бездны — {abyss.DisplayName}" : "лодка в бездне",
            "Навигатору — манёвр уклонения; гвардии — огонь по готовности; механикам — герметизация; медикам — эвакуация раненых.", print);
    }

    /// <summary>
    /// Art. 33: level, reason, first orders on channel 0, and the notice on every screen; a raised level sounds the alert horn (the
    /// players' games play it on seeing the notice). The blocks no longer confirm one by one.
    /// </summary>
    private static void Declare(Character cmd, Grade lvl, string reason, bool raised)
    {
        var orders = lvl switch
        {
            Grade.Отбой => "Дежурства — в минимальном объёме. Самовольные учения и перетасовка ресурсов запрещены.",
            Grade.Боевая => "Службу нести по плану, доклады — по расписанию и по событиям.",
            Grade.Повышенная => "Механикам и инженерам — надеть скафандры. Гвардии — занять боевые посты; медикам — развернуть приём раненых; инженерам — готовность энергетики; механикам — готовность к срочному ремонту.",
            _ => "Надеть скафандры — по наличию, сначала ремонтные службы. Переходы и работы — с приоритетом герметичности и сохранения жизни.",
        };
        var head = raised && lvl != Grade.Отбой ? $"Объявляю {Names[(int)lvl]}" : $"Готовность снижена: {Names[(int)lvl]}";
        if (cmd.Report($"{head}. Причина: {reason}. {orders}", channel: Channel.Emergency,
                identifier: $"ntcslogistics.level.{lvl}".ToIdentifier(), minDurationBetweenSimilar: 5))
            Ustav.Banner($"{head}. Причина: {reason}.");
    }

    /// <summary>Art. 39: «ПЛАН &lt;название&gt»» + reason + first orders, once per plan while its cause lasts.</summary>
    private static void Plan(Character cmd, string name, bool active, string reason, string orders, Action<string, Color?> print)
    {
        if (!active) { plans.Remove(name); return; }
        if (!plans.Add(name)) return;
        cmd.Report($"ПЛАН «{name}». Причина: {reason}. {orders}", channel: Channel.Emergency,
            identifier: $"ntcslogistics.plan.{name}".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"план «{name}»: {reason}", Color.Orange);
        Ustav.Banner($"ПЛАН «{name}». Причина: {reason}.");
    }

    internal static string Describe() => $"готовность: {Names[(int)level]}{(plans.Count > 0 ? "; планы: " + string.Join(", ", plans) : "")}";
}
