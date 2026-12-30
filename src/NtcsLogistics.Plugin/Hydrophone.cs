using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The hydrophone watch. On the Legat one security officer sits at the sonar monitor in the guns room (the room with the periscopes):
/// every two minutes he gives the nearest creatures of the whole level, with distance and bearing on the clock (12 — up, 3 — to
/// the right), and he calls out at once anything that comes within 200 m. On the other subs there is no post: a security officer
/// hears a creature and calls it out when it comes within 200 m. Not at an outpost.
/// </summary>
internal static class Hydrophone
{
    private const float Interval = 2;
    private const double SurveySeconds = 120;
    /// <summary>200 m (100 game units to the metre).</summary>
    private const float CloseRange = 20000;

    private static float timer;
    private static double lastSurvey = double.MinValue, lastClose = double.MinValue;
    private static readonly Dictionary<Character, double> called = new();
    private static ushort operatorId;

    internal static void Reset()
    {
        lastSurvey = lastClose = double.MinValue;
        called.Clear();
        operatorId = 0;
    }

    internal static bool IsLegat(Submarine sub) => sub.Info?.Name?.Contains("ЛЕГАТ", StringComparison.OrdinalIgnoreCase) == true
        || sub.Info?.Name?.Contains("legat", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The Legat's post: a sonar screen in a room with periscopes (the guns room of the security), and a chair there.</summary>
    internal static Item? Station(Submarine sub) => Item.ItemList
        .Where(i => !i.Removed && i.Submarine == sub && i.Condition > 0 && i.Components.Any(c => c.GetType().Name == "Sonar") && i.GetComponent<Steering>() is null
            && i.CurrentHull is { } h && Item.ItemList.Any(p => p.CurrentHull == h && p.Prefab.Identifier.Value == "periscope"))
        .OrderByDescending(i => i.CurrentHull!.RoomName?.Contains("СБ") == true ? 1 : 0).FirstOrDefault();

    /// <summary>The officer at the hydrophone (only he has the post).</summary>
    /// <summary>The officer at the hydrophone now, if any.</summary>
    internal static Character? Listener(Submarine sub) => Character.CharacterList.FirstOrDefault(c => !c.IsDead && c.Submarine == sub && IsOperator(c));

    internal static bool IsOperator(Character c) => c.ID == operatorId && c.AIController is HumanAIController ai
        && ai.ObjectiveManager.Objectives.Any(o => o is HydrophoneObjective);

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub || Level.Loaded is null || Level.IsLoadedOutpost || Outpost.Docked()) { operatorId = 0; return; }
        var station = IsLegat(sub) ? Station(sub) : null;
        var watcher = station is null ? null : Post(sub, station, print);
        var hostiles = Character.CharacterList.Where(c => c.IsHostile() && !c.IsDead && !c.Removed && c.Submarine != sub).ToList();
        foreach (var gone in called.Keys.Where(c => c.Removed || c.IsDead).ToList()) called.Remove(gone);

        // Anything within 200 m: called out once (again after 2 minutes away).
        var speaker = watcher ?? Security.Bots().Where(b => b.Submarine == sub && Life.Able(b)).OrderBy(b => b.ID).FirstOrDefault();
        if (speaker is null) return;
        var now = Timing.TotalTime;
        var close = hostiles.Where(c => Vector2.Distance(c.WorldPosition, sub.WorldPosition) < CloseRange + sub.Borders.Width / 2f
                && (!called.TryGetValue(c, out var at) || now - at > SurveySeconds))
            .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition)).ToList();
        if (close.Count > 0 && now - lastClose < 20) close.Clear();
        foreach (var c in close) called[c] = now;
        if (close.Count > 0) lastClose = now;
        if (close.Count > 0)
        {
            var line = string.Join("; ", Group(close, sub).Take(3));
            Ustav.Report(speaker, $"Гидроакустик: слышу — {line}.", Channel.Command, identifier: "ntcslogistics.hydro.close".ToIdentifier(), minDurationBetweenSimilar: 5);
            print($"гидроакустик {speaker.Name}: слышу — {line}", Color.Orange);
        }

        // The Legat: the survey of the whole level every two minutes, from the post only.
        if (watcher is null || station is null || !watcher.IsAnySelectedItem(station) && Vector2.Distance(watcher.WorldPosition, station.WorldPosition) > 150) return;
        if (now - lastSurvey < SurveySeconds) return;
        lastSurvey = now;
        if (station.GetComponent<Powered>() is { } power && power.Voltage < 0.5f)
        {
            Ustav.Report(watcher, "Гидроакустик: сонар без питания — горизонт не слышу.", Channel.Command, identifier: "ntcslogistics.hydro.survey".ToIdentifier(), minDurationBetweenSimilar: 60);
            return;
        }
        var survey = hostiles.OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition)).Take(12).ToList();
        var text = survey.Count == 0 ? "на всей карте тихо, тварей не слышу" : $"ближайшие — {string.Join("; ", Group(survey, sub).Take(4))}";
        Ustav.Report(watcher, $"Гидроакустик, доклад: {text}.", Channel.Command, identifier: "ntcslogistics.hydro.survey".ToIdentifier(), minDurationBetweenSimilar: 60);
        print($"гидроакустик {watcher.Name}: {text}", Color.LightBlue);
    }

    /// <summary>«Молох, 340 м, на 4 часа»; the same kind close together as one line: «Ползун ×3, ~520 м, на 8 часов».</summary>
    private static IEnumerable<string> Group(List<Character> list, Submarine sub) => list
        .GroupBy(c => (c.SpeciesName.Value, Hour(c.WorldPosition - sub.WorldPosition), (int)(Vector2.Distance(c.WorldPosition, sub.WorldPosition) / 5000)))
        .Select(g =>
        {
            var first = g.OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, sub.WorldPosition)).First();
            var metres = (int)(Vector2.Distance(first.WorldPosition, sub.WorldPosition) / 100);
            return g.Count() > 1 ? $"{Ustav.ContactName(first)} ×{g.Count()}, ~{metres} м, на {HourText(g.Key.Item2)}"
                : $"{Ustav.ContactName(first)}, {metres} м, на {HourText(g.Key.Item2)}";
        });

    /// <summary>The bearing on the clock: 12 straight up, 3 to the right, 6 down, 9 to the left.</summary>
    internal static int Hour(Vector2 diff)
    {
        var angle = MathHelper.ToDegrees(MathF.Atan2(diff.X, diff.Y));
        if (angle < 0) angle += 360;
        var hour = (int)Math.Round(angle / 30) % 12;
        return hour == 0 ? 12 : hour;
    }

    private static string HourText(int hour) => hour switch { 1 => "1 час", 2 or 3 or 4 => $"{hour} часа", _ => $"{hour} часов" };

    /// <summary>One officer at the post (the same one while he can): the others keep the guns.</summary>
    private static Character? Post(Submarine sub, Item station, Action<string, Color?> print)
    {
        var bots = Security.Bots().Where(b => b.Submarine == sub && Life.Able(b)).ToList();
        var current = bots.FirstOrDefault(b => b.ID == operatorId);
        // The watch bill names the operator (SecurityTeam): a gunner or a guard sitting at the sonar gives it up to him.
        var named = SecurityTeam.HydroOperator() is { } h && bots.Contains(h) ? h : null;
        if (named is not null && current is not null && current != named && current.AIController is HumanAIController was)
        {
            was.ObjectiveManager.Objectives.RemoveAll(o => o is HydrophoneObjective);
            current = null;
        }
        // Duties dealt and nobody named for the sonar (two officers: both at the guns): no post.
        if (named is null && SecurityTeam.Dealt)
        {
            if (current?.AIController is HumanAIController off) off.ObjectiveManager.Objectives.RemoveAll(o => o is HydrophoneObjective);
            operatorId = 0;
            return null;
        }
        if (current?.AIController is HumanAIController cai && cai.ObjectiveManager.Objectives.OfType<HydrophoneObjective>().Any(o => !o.Abandon && !o.IsCompleted))
            return current;
        var pick = current ?? named ?? bots.Where(b => b.AIController is HumanAIController a
                && !a.ObjectiveManager.Objectives.Any(o => o is DrunkArrestObjective or CasualtyObjective or RescueObjective or AIObjectiveCombat))
            .OrderBy(b => Vector2.DistanceSquared(b.WorldPosition, station.WorldPosition)).FirstOrDefault();
        if (pick?.AIController is not HumanAIController ai) return null;
        operatorId = pick.ID;
        ai.ObjectiveManager.AddObjective(new HydrophoneObjective(pick, ai.ObjectiveManager, station));
        print($"гидроакустик: на пост у сонара ({station.CurrentHull?.DisplayName.Value}) — {pick.Name}", Color.LightBlue);
        return pick;
    }
}

/// <summary>Sits at the sonar of the guns room and listens (<see cref="Hydrophone"/>).</summary>
internal sealed class HydrophoneObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics hydrophone".ToIdentifier();
    private readonly Item station;
    private AIObjectiveGoTo? walk;
    private float retry;

    internal HydrophoneObjective(Character character, AIObjectiveManager manager, Item station) : base(character, manager, priorityModifier: 1)
        => this.station = station;

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        // Above the guns (an order, about 70) and the routine; below a fire next to him, flight and an arrest.
        Priority = Abandon || IsCompleted ? 0 : 72;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (station.Removed || station.Condition <= 0 || Outpost.Docked() || Level.IsLoadedOutpost) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        if (subObjectives.Any()) return;
        if (Vector2.Distance(character.WorldPosition, station.WorldPosition) > 120)
        {
            TryAddSubObjective(ref walk, constructor: () => new AIObjectiveGoTo(station, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref walk), onAbandon: () => { RemoveSubObjective(ref walk); Abandon = true; });
            return;
        }
        character.AIController.SteeringManager.Reset();
        retry -= deltaTime;
        if (retry > 0) return;
        retry = 3;
        // The chair at the screen first, then the screen.
        if (!Seats.Sitting(character) && Seats.Free(station.CurrentHull!, character) is { } chair && Vector2.Distance(chair.WorldPosition, station.WorldPosition) < 200)
            chair.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
        if (character.SelectedItem != station) station.TryInteract(character, ignoreRequiredItems: true, forceSelectKey: true);
    }

    public override void OnDeselected()
    {
        if (character.SelectedItem == station) character.SelectedItem = null;
        Seats.Release(character);
        base.OnDeselected();
    }

    public override void Reset()
    {
        base.Reset();
        walk = null;
    }
}
