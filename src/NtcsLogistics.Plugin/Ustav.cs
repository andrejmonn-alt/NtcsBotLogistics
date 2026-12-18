using Barotrauma;

namespace NtcsLogistics;

/// <summary>Radio channels of the RKKF charter (art. 31).</summary>
internal enum Channel { Emergency = 0, Command = 1, Guard = 2, Medic = 3, Engineer = 4, Mechanic = 5 }

/// <summary>
/// Communication by the RKKF charter (Устав РККФ, sections III, VI, VII): every report goes out on its block's channel with the
/// speaker's position — Командарм, КомКор/Гвардеец, Главный медик/Медик, Инженер, Механик, Навигатор — briefly and to the point
/// (art. 32). Emergencies, readiness levels and plans go on channel 0 (art. 31, 33, 39).
/// </summary>
internal static class Ustav
{
    /// <summary>The speaker's position under the charter. The first officer of a block heads it (КомКор, Главный медик).</summary>
    internal static string Title(Character c)
    {
        var job = c.Info?.Job?.Prefab.Identifier.Value ?? "";
        bool Head() => Character.CharacterList.Where(o => !o.IsDead && o.IsOurCrew() && o.HasJob(job)).OrderBy(o => o.ID).FirstOrDefault() == c;
        return job switch
        {
            "captain" => "Командарм",
            "securityofficer" => Head() ? "КомКор" : "Гвардеец",
            "medicaldoctor" => Head() ? "Главный медик" : "Медик",
            "engineer" => "Инженер",
            "mechanic" => "Механик",
            "assistant" => "Навигатор",
            _ => "Краснофлотец",
        };
    }

    internal static Channel ChannelOf(Character c) => (c.Info?.Job?.Prefab.Identifier.Value ?? "") switch
    {
        "captain" or "assistant" => Channel.Command,
        "securityofficer" => Channel.Guard,
        "medicaldoctor" => Channel.Medic,
        "engineer" => Channel.Engineer,
        "mechanic" => Channel.Mechanic,
        _ => Channel.Command,
    };

    /// <summary>
    /// Our crew: the players' team (Team1). The game's own "player team" also includes Team2, which events use for pirates and
    /// other hostile NPCs — so pirates counted as crew: killing them was punished, and officers tried to arrest them instead of
    /// shooting. Outpost people (FriendlyNPC) are not crew either.
    /// </summary>
    internal static bool IsOurCrew(this Character c) => c.TeamID == CharacterTeamType.Team1;

    /// <summary>
    /// An enemy: a monster (not a pet, not one on our side), or a hostile human — pirates and other event NPCs (Team2 or no team),
    /// or outpost people who turned hostile. Used for contact reports, turrets, readiness, and "danger near" for divers.
    /// </summary>
    internal static bool IsHostile(this Character c)
    {
        if (c.IsDead || c.Removed || c.IsOurCrew()) return false;
        if (c.AIController is EnemyAIController enemy) return enemy.PetBehavior is null;
        return c.IsHuman && (c.TeamID is CharacterTeamType.Team2 or CharacterTeamType.None || c.IsFriendlyNPCTurnedHostile);
    }

    /// <summary>How an enemy is named in a report: monsters by species, people as "враждебный экипаж (имя)".</summary>
    internal static string ContactName(Character c) => c.IsHuman ? $"враждебный экипаж ({c.Name})" : c.DisplayName;

    /// <summary>A report on the radio by the charter: «[К2] КомКор Иванов: …».</summary>
    internal static void Report(this Character c, string text, Channel? channel = null, float delay = 0, Identifier identifier = default,
        float minDurationBetweenSimilar = 0)
    {
        var ch = channel ?? ChannelOf(c);
        // Someone not of our crew (an RKKF sub's mechanic on a mining trip): marked as such, so nobody takes him for one of ours.
        var who = c.IsOurCrew() ? $"{Title(c)} {c.Name}" : $"РККФ, {Title(c).ToLowerInvariant()} {c.Name}";
        c.Speak($"[К{(int)ch}] {who}: {text}", delay: delay, identifier: identifier, minDurationBetweenSimilar: minDurationBetweenSimilar);
    }

    /// <summary>The sub's identification code for the radio exchange before docking (art. 26): stable for a sub's name.</summary>
    internal static string Code(Submarine sub)
    {
        var name = sub.Info?.Name ?? "подлодка";
        var hash = name.Aggregate(17, (h, ch) => unchecked(h * 31 + ch));
        return $"РККФ-{Math.Abs(hash % 9000) + 1000}";
    }

    internal static string CallSign(Submarine sub) => sub.Info?.DisplayName.Value is { Length: > 0 } n ? n : sub.Info?.Name ?? "подлодка";
}
