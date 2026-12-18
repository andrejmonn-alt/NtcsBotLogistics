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
    private static readonly string[] AbyssSpecies = ["charybdis", "endworm", "latcher"];

    private static float timer;
    private static Grade level = Grade.Отбой;
    private static bool announced;
    private static double calmSince;
    private static readonly HashSet<string> plans = new();

    internal static Grade Current => level;

    internal static void Reset()
    {
        level = Grade.Отбой;
        announced = false;
        plans.Clear();
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        if (Submarine.MainSub is not { } sub || Captain.Bot() is not { } cmd) return;
        var now = Timing.TotalTime;

        var enemies = Character.CharacterList.Where(c => !c.IsDead && !c.Removed && c.AIController is EnemyAIController).ToList();
        var inside = enemies.FirstOrDefault(c => c.Submarine == sub);
        var near = enemies.Where(c => Mechanic.DistanceToHull(sub, c.WorldPosition) < 8000).OrderBy(c => Mechanic.DistanceToHull(sub, c.WorldPosition)).ToList();
        var leaks = Gap.GapList.Count(g => !g.IsRoomToRoom && g.Open > 0 && g.Submarine == sub && g.ConnectedDoor is null);

        Grade wanted; string reason;
        if (Outpost.Docked() || Level.IsLoadedOutpost) { wanted = Grade.Отбой; reason = "стоянка на аванпосте"; }
        else if (inside is not null) { wanted = Grade.Полная; reason = $"проникновение на борт — {inside.DisplayName}"; }
        else if (near.Count >= 3 || leaks >= 3) { wanted = Grade.Полная; reason = near.Count >= 3 ? $"массированная атака — целей {near.Count}" : $"пробоин {leaks}"; }
        else if (near.Count > 0 || leaks > 0) { wanted = Grade.Повышенная; reason = near.Count > 0 ? $"контакт — {near[0].DisplayName}, {(int)(Mechanic.DistanceToHull(sub, near[0].WorldPosition) / 100)} м" : "пробоина"; }
        else { wanted = Grade.Боевая; reason = "штатный заплыв"; }

        if (wanted >= level) calmSince = now;
        var change = !announced || wanted > level || (wanted < level && now - calmSince > 30);
        if (change && (wanted != level || !announced))
        {
            level = wanted;
            announced = true;
            Declare(cmd, level, reason);
            print($"готовность: {Names[(int)level]} — {reason}", Color.Orange);
        }

        Plan(cmd, "Щит", inside is not null, $"проникновение — {inside?.DisplayName} в отсеке {inside?.CurrentHull?.DisplayName.Value ?? "?"}",
            "Гвардии — блокировать проходы, охрана шлюзов, задержание; инженерам и механикам — контроль люков и герметизации; медикам — готовность к изоляции.", print);
        var infected = Character.CharacterList.FirstOrDefault(c => c.IsHuman && !c.IsDead && c.IsOnPlayerTeam && c.Submarine == sub
            && (c.CharacterHealth?.GetAfflictionStrengthByIdentifier("huskinfection".ToIdentifier()) ?? 0) > 20);
        Plan(cmd, "Шприц", infected is not null, $"заражение хаском — {infected?.Name}",
            "Медблоку — изоляция и санитарный контроль; экипажу — подчиняться командам медиков; гвардии — охрана изолятора.", print);
        var abyss = enemies.FirstOrDefault(c => AbyssSpecies.Any(s => c.SpeciesName.Value.Contains(s, StringComparison.OrdinalIgnoreCase))
            && Mechanic.DistanceToHull(sub, c.WorldPosition) < 20000);
        Plan(cmd, "Бездна", abyss is not null, $"существо бездны — {abyss?.DisplayName}",
            "Навигатору — манёвр уклонения; гвардии — огонь по готовности; механикам — герметизация; медикам — эвакуация раненых.", print);
    }

    /// <summary>Art. 33: level, reason, first orders on channel 0; the blocks confirm on theirs.</summary>
    private static void Declare(Character cmd, Grade lvl, string reason)
    {
        var orders = lvl switch
        {
            Grade.Отбой => "Дежурства — в минимальном объёме. Самовольные учения и перетасовка ресурсов запрещены.",
            Grade.Боевая => "Службу нести по плану, доклады — по расписанию и по событиям.",
            Grade.Повышенная => "Гвардии — занять боевые посты; медикам — развернуть приём раненых; инженерам — готовность энергетики; механикам — готовность к срочному ремонту.",
            _ => "Всему экипажу — надеть скафандры. Переходы и работы — с приоритетом герметичности и сохранения жизни.",
        };
        cmd.Report($"Объявляю {Names[(int)lvl]}. Причина: {reason}. {orders}", channel: Channel.Emergency,
            identifier: $"ntcslogistics.level.{lvl}".ToIdentifier(), minDurationBetweenSimilar: 5);
        if (lvl == Grade.Отбой) return;
        Confirm($"уровень {Names[(int)lvl]} принят", cmd);
    }

    /// <summary>Art. 39: «ПЛАН &lt;название&gt»» + reason + first orders, once per plan while its cause lasts.</summary>
    private static void Plan(Character cmd, string name, bool active, string reason, string orders, Action<string, Color?> print)
    {
        if (!active) { plans.Remove(name); return; }
        if (!plans.Add(name)) return;
        cmd.Report($"ПЛАН «{name}». Причина: {reason}. {orders}", channel: Channel.Emergency,
            identifier: $"ntcslogistics.plan.{name}".ToIdentifier(), minDurationBetweenSimilar: 10);
        print($"план «{name}»: {reason}", Color.Orange);
        Confirm($"план «{name}» принят", cmd);
    }

    /// <summary>One bot of each block confirms on its channel, a few seconds apart.</summary>
    private static void Confirm(string what, Character cmd)
    {
        var delay = 2f;
        foreach (var job in new[] { "securityofficer", "medicaldoctor", "engineer", "mechanic", "assistant" })
        {
            var bot = Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOnPlayerTeam && c.HasJob(job) && c != cmd)
                .OrderBy(c => c.ID).FirstOrDefault();
            if (bot is null) continue;
            bot.Report($"{what}, к выполнению.", delay: delay, identifier: $"ntcslogistics.confirm.{job}".ToIdentifier(), minDurationBetweenSimilar: 3);
            delay += 1.5f;
        }
    }

    internal static string Describe() => $"готовность: {Names[(int)level]}{(plans.Count > 0 ? "; планы: " + string.Join(", ", plans) : "")}";
}
