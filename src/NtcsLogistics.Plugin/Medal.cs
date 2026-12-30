using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The medal of the stop. Every deed the crew notes (<see cref="Esteem.Deed"/>) scores for its doer, bot or player; at the crew's meeting the
/// one with the most points since the last medal is named, and the captain (a bot; if there is none, or it is he who is awarded —
/// any other bot) runs up and presses the game's own medal on him: 550 experience, as when one player hits another with it.
/// Fewer than 3 points — no medal at this stop. The mission mode has no stops, so no medals.
/// </summary>
internal static class Medal
{
    private const float MinPoints = 3;
    private const int Experience = 550;
    internal static readonly Identifier Item = "coalitionmedal".ToIdentifier();
    private static readonly Random random = new();
    /// <summary>Name → points since he was last awarded (kept in the save, with the crew's opinions).</summary>
    internal static readonly Dictionary<string, float> Points = new();

    internal static void Score(Character c, string kind, float delta)
    {
        // A finished mission is everyone's, though it is the captain it is put down to.
        if (kind is "missions" or "missionsfail") return;
        Points[c.Name] = Points.GetValueOrDefault(c.Name) + delta;
    }

    /// <summary>The best of those present on the sub or the station, alive and on their feet.</summary>
    internal static (Character Who, float Points)? Best()
    {
        var best = Life.Crew().Where(c => Life.Able(c) && c.Info is not null)
            .Select(c => (Who: c, Points: Points.GetValueOrDefault(c.Name))).OrderByDescending(x => x.Points).FirstOrDefault();
        return best.Who is not null && best.Points >= MinPoints ? best : null;
    }

    /// <summary>The words at the meeting.</summary>
    internal static void Announce(List<(Character, string)> script, Character chair, Character hero, float points)
    {
        script.Add((chair, Pastime.Line(Named, Ranks.Bare(hero), $"{points:0}", GoodDeed(hero))));
    }

    /// <summary>His latest notable deed, if it is one to be proud of.</summary>
    private static string GoodDeed(Character hero) =>
        Esteem.FullDeedOf(hero.Name) is { } d && !Esteem.IsBad(d.Kind) && !d.Kind.StartsWith("death") ? d.Why : "держал лодку на плаву";

    /// <summary>Someone takes a medal and runs to the hero. The points of all start anew.</summary>
    internal static bool Present(Character hero, Action<string, Color?> print)
    {
        if (hero.IsDead || hero.Removed || !ItemPrefab.Prefabs.TryGet(Item, out var prefab)) return false;
        var bots = Life.Bots().Where(b => b != hero && Life.Able(b) && b.Inventory is not null).ToList();
        var giver = Captain.Bot() is { } cap && bots.Contains(cap) ? cap : bots.OrderBy(b => Morale.Free(b) ? 0 : 1).ThenBy(_ => random.Next()).FirstOrDefault();
        if (giver?.AIController is not HumanAIController ai) return false;
        var points = Points.GetValueOrDefault(hero.Name);
        Points.Clear();
        Entity.Spawner?.AddItemToSpawnQueue(prefab, giver.Inventory, onSpawned: medal =>
        {
            Census.MarkOwned(medal);
            ai.ObjectiveManager.AddObjective(new MedalObjective(giver, ai.ObjectiveManager, hero, medal, print));
        });
        print($"награда: {hero.Name} ({points:0} очков), вручает {giver.Name}", Color.Gold);
        return true;
    }

    internal static void Given(Character giver, Character hero, bool byHand, Action<string, Color?> print)
    {
        if (!byHand) hero.Info?.GiveExperience(Experience);
        Pastime.Say(giver, Pastime.Line(Words, Ranks.Bare(hero)));
        if (hero.IsBot) Pastime.Say(hero, Talk.Pick(random, Thanks), 4);
        else Ustav.Notice(hero, "Экипаж наградил вас медалью: вы лучший за этот переход.");
        if (hero.IsBot) Moods.AddStress(hero, -25);
        var clap = 0;
        foreach (var b in Life.Bots().Where(b => b != giver && b != hero && Life.Able(b) && Life.SameRoom(b, hero)).Take(3)) Pastime.Say(b, Talk.Pick(random, Cheer), 5 + 2 * clap++);
        print($"награда: {hero.Name} получил медаль (+{Experience} опыта{(byHand ? "" : ", вручена без удара")})", Color.Gold);
    }

    internal static string FromConsole(string name, Action<string, Color?> print)
    {
        if (name.Length == 0)
            return Points.Count == 0 ? "очков пока ни у кого" : "очки: " + string.Join(", ", Points.OrderByDescending(p => p.Value).Take(12).Select(p => $"{p.Key} {p.Value:0}"));
        if (Life.Crew().FirstOrDefault(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is not { } hero) return $"нет такого: {name}";
        return Present(hero, print) ? $"медаль — {hero.Name}" : "некому вручить (нужен ещё один бот) или в игре нет медали";
    }

    private static readonly string[] Named =
    [
        "И последнее, приятное. Лучший за переход — {0}, очков: {1}. За что помним: {2}. Медаль!",
        "Считали по-честному, по делам. Больше всех у {0}: {1}. Последнее дело — {2}. К награде!",
        "Товарищи, медаль этой стоянки получает {0}. Очков {1}. {2} — это все видели.",
    ];
    private static readonly string[] Words =
    [
        "{0}, от всего экипажа. Носи!", "{0}, держи. Заслужил.", "Именем экипажа — {0}! Стой ровно, прикалываю!", "{0}, лучший из нас на этом переходе. Поздравляю!",
    ];
    private static readonly string[] Thanks =
    [
        "Служу экипажу!", "Я... спасибо, товарищи. Не ожидал.", "Ай! Кто ж так вручает! Спасибо!", "Это на всех. Один бы я не справился.",
    ];
    private static readonly string[] Cheer = ["Ура!", "Молодец!", "Заслужил!", "Так держать!", "С тебя выпивка!", "Вот это я понимаю!"];
}

/// <summary>Runs up to the hero with the medal in hand and strikes him with it: that is how the game's medal is given.</summary>
internal sealed class MedalObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics medal".ToIdentifier();
    protected override bool AllowInAnySub => true;
    public override bool ForceRun => true;

    private readonly Character hero;
    private readonly Item medal;
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? walk;
    private float elapsed, swinging;
    private bool over;

    internal MedalObjective(Character character, AIObjectiveManager manager, Character hero, Item medal, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        this.hero = hero;
        this.medal = medal;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed) { HandleDisallowed(); return Priority; }
        Priority = Abandon || IsCompleted ? 0 : 74;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (!over && (hero.IsDead || hero.Removed || character.Inventory is null)) { over = true; IsCompleted = true; }
        // Struck: the medal is spent.
        if (!over && (medal.Removed || medal.Condition <= 0)) { over = true; IsCompleted = true; Medal.Given(character, hero, byHand: true, log); }
        return IsCompleted;
    }

    private void Hand()
    {
        if (over) return;
        over = true;
        IsCompleted = true;
        if (!medal.Removed) Entity.Spawner?.AddItemToRemoveQueue(medal);
        Medal.Given(character, hero, byHand: false, log);
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (over) return;
        // He is somewhere nobody can get to, or three quarters of a minute have passed: the experience is his all the same.
        if (elapsed > 45) { Hand(); return; }
        if (subObjectives.Any()) return;
        if (Vector2.Distance(character.WorldPosition, hero.WorldPosition) > 110 || character.CurrentHull != hero.CurrentHull)
        {
            TryAddSubObjective(ref walk,
                constructor: () => new AIObjectiveGoTo(hero, character, objectiveManager) { CloseEnough = 70 },
                onCompleted: () => RemoveSubObjective(ref walk),
                onAbandon: () => { RemoveSubObjective(ref walk); Hand(); });
            return;
        }
        SteeringManager.Reset();
        if (!character.HeldItems.Contains(medal))
        {
            foreach (var held in character.HeldItems.ToList()) character.Inventory.TryPutItem(held, character, CharacterInventory.AnySlot);
            if (!character.Inventory.TryPutItem(medal, character, new List<InvSlotType> { InvSlotType.RightHand })
                && !character.Inventory.TryPutItem(medal, character, new List<InvSlotType> { InvSlotType.LeftHand })) Hand();
            return;
        }
        character.SelectedItem = null;
        character.CursorPosition = hero.WorldPosition;
        if (character.Submarine is not null) character.CursorPosition -= character.Submarine.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
        if ((swinging += deltaTime) > 8) Hand();
    }
}
