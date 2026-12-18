using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Bots with psychosis (the game's "psychosis", 0–100) lose it. From 10: they mutter and shout nonsense now and then. From 40:
/// panic — running from room to room, grabbing a fire extinguisher and spraying it about. From 70, if armed: shooting at random,
/// and now and then at a player they take for a monster. Security disarms an armed one. Below 35 they calm down.
/// </summary>
internal static class Psychosis
{
    internal static readonly Identifier Id = "psychosis".ToIdentifier();
    internal const float Mutter = 10, Panic = 40, Violent = 70, Calm = 35;

    private static float timer;
    private static readonly Dictionary<Character, double> nextShout = new();
    private static readonly Random random = new();

    internal static readonly string[] Lines =
    [
        "Оно в вентиляции! Я слышу, как оно ползёт!",
        "Стены… стены дышат!",
        "Кто выключил свет?! Кто здесь?!",
        "Они уже на борту, я видел!",
        "Не смотри в иллюминатор. НЕ СМОТРИ!",
        "Вода поднимается… почему никто не видит?!",
        "Это не наш капитан. Это не он!",
        "Я слышу голоса из реактора…",
        "Мы все уже утонули, вы что, не поняли?!",
        "Оно притворяется одним из нас!",
        "Шшш… оно слушает.",
        "Пустите меня наружу! Мне надо наружу!",
        "Почему у тебя столько глаз?!",
        "Отойди! Отойди от меня, тварь!",
        "Корпус трещит, вы слышите? Слышите?!",
    ];

    internal static float Strength(Character c) => c.CharacterHealth?.GetAfflictionStrengthByIdentifier(Id) ?? 0;

    internal static void Shout(Character c) =>
        c.Speak(Lines[random.Next(Lines.Length)], identifier: $"ntcslogistics.psycho.{c.ID}".ToIdentifier(), minDurationBetweenSimilar: 8);

    internal static Item? Gun(Character c) => c.Inventory?.FindItem(i => i.GetComponent<RangedWeapon>() is not null, recursive: true);

    internal static void Reset() => nextShout.Clear();

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 1;
        var now = Timing.TotalTime;
        foreach (var bot in Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.IsIncapacitated && c.IsOnPlayerTeam))
        {
            var strength = Strength(bot);
            if (strength < Mutter) { nextShout.Remove(bot); continue; }

            if (!nextShout.TryGetValue(bot, out var at)) at = nextShout[bot] = now + random.Next(5, 20);
            if (now >= at)
            {
                Shout(bot);
                // The worse it gets, the more often: about a minute at 10, ~10 s at 100.
                nextShout[bot] = now + Math.Max(8, 70 - strength * 0.6) + random.Next(0, 10);
            }

            if (strength >= Panic && bot.AIController is HumanAIController ai && !ai.ObjectiveManager.Objectives.Any(o => o is PsychosisObjective))
            {
                ai.ObjectiveManager.AddObjective(new PsychosisObjective(bot, ai.ObjectiveManager));
                print($"психоз: {bot.Name} ({(int)strength}) теряет рассудок — паника{(strength >= Violent && Gun(bot) is not null ? ", вооружён!" : "")}", Color.Orange);
            }
        }
        foreach (var gone in nextShout.Keys.Where(c => c.Removed || c.IsDead).ToList()) nextShout.Remove(gone);
    }
}

/// <summary>Panic: running about, spraying an extinguisher; armed and in deep psychosis, shooting about and at players.</summary>
internal sealed class PsychosisObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics psychosis".ToIdentifier();
    private static readonly Identifier Extinguisher = "extinguisher".ToIdentifier();
    private static readonly Random random = new();

    private AIObjectiveGoTo? run;
    private AIObjectiveGetItem? getExtinguisher;
    private bool triedExtinguisher;
    private float burst;           // seconds of spraying/shooting left
    private float pause;           // seconds until the next burst
    private Vector2 aim;
    private Character? victim;

    internal PsychosisObjective(Character character, AIObjectiveManager manager) : base(character, manager, priorityModifier: 1) { }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        // Above orders and every job; below the game's emergencies (a drowning or burning bot still runs for his life).
        Priority = Abandon || IsCompleted ? 0 : 80;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Psychosis.Strength(character) < Psychosis.Calm || character.IsIncapacitated)
        {
            if (!character.IsIncapacitated) character.Speak("Что… что это было? Простите…", identifier: $"ntcslogistics.calm.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 60);
            IsCompleted = true;
        }
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        var strength = Psychosis.Strength(character);
        var gun = strength >= Psychosis.Violent ? Psychosis.Gun(character) : null;

        if (burst > 0)
        {
            burst -= deltaTime;
            Fire(gun ?? character.Inventory.FindItem(i => i.Prefab.Identifier == Extinguisher, recursive: true));
            return;
        }
        pause -= deltaTime;

        if (pause <= 0 && !subObjectives.Any())
        {
            if (gun is not null) { StartShooting(); return; }
            if (character.HeldItems.Any(i => i.Prefab.Identifier == Extinguisher)) { StartSpraying(); return; }
        }

        if (subObjectives.Any()) return;

        // Panicking: once grab an extinguisher, then run from room to room.
        if (!triedExtinguisher && gun is null && random.NextDouble() < 0.5)
        {
            triedExtinguisher = true;
            TryAddSubObjective(ref getExtinguisher,
                constructor: () => new AIObjectiveGetItem(character, Extinguisher, objectiveManager, equip: true),
                onCompleted: () => RemoveSubObjective(ref getExtinguisher),
                onAbandon: () => RemoveSubObjective(ref getExtinguisher));
            return;
        }
        triedExtinguisher = true;
        var hulls = Hull.HullList.Where(h => h.Submarine is not null && h.Submarine == character.Submarine && h != character.CurrentHull).ToList();
        if (hulls.Count == 0) return;
        var room = hulls[random.Next(hulls.Count)];
        TryAddSubObjective(ref run,
            constructor: () => new AIObjectiveGoTo(room, character, objectiveManager) { CloseEnough = 100 },
            onCompleted: () => RemoveSubObjective(ref run),
            onAbandon: () => RemoveSubObjective(ref run));
    }

    private void StartSpraying()
    {
        burst = 2 + (float)random.NextDouble() * 3;
        pause = 6 + (float)random.NextDouble() * 8;
        victim = null;
        aim = character.WorldPosition + new Vector2(random.Next(-400, 400), random.Next(-200, 200));
        Psychosis.Shout(character);
    }

    /// <summary>A burst: 40% at a player in sight (a "monster"), otherwise anywhere.</summary>
    private void StartShooting()
    {
        burst = 1 + (float)random.NextDouble() * 1.5f;
        pause = 3 + (float)random.NextDouble() * 5;
        victim = random.NextDouble() < 0.4
            ? Character.CharacterList.Where(c => !c.IsBot && !c.IsDead && c != character && c.Submarine == character.Submarine
                    && Vector2.Distance(c.WorldPosition, character.WorldPosition) < 800 && character.CanSeeTarget(c))
                .OrderBy(_ => random.Next()).FirstOrDefault()
            : null;
        aim = character.WorldPosition + new Vector2(random.Next(-600, 600), random.Next(-300, 300));
        character.Speak(victim is not null ? $"{victim.Name}?! Нет, это не ты… ТВАРЬ!" : "Вон они! ВОН ОНИ!",
            identifier: $"ntcslogistics.psychoshoot.{character.ID}".ToIdentifier(), minDurationBetweenSimilar: 6);
    }

    private void Fire(Item? tool)
    {
        if (tool is null) { burst = 0; return; }
        if (!character.HeldItems.Contains(tool)
            && !character.Inventory.TryPutItem(tool, character, new List<InvSlotType> { InvSlotType.RightHand | InvSlotType.LeftHand }))
            character.Inventory.TryPutItem(tool, character, new List<InvSlotType> { InvSlotType.RightHand });
        var target = victim is { IsDead: false } v ? v.WorldPosition : aim;
        character.CursorPosition = target;
        if (character.Submarine is not null) character.CursorPosition -= character.Submarine.Position;
        character.SetInput(InputType.Aim, false, true);
        character.SetInput(InputType.Shoot, false, true);
    }

    public override void Reset()
    {
        base.Reset();
        run = null;
        getExtinguisher = null;
    }
}

/// <summary>Security takes every weapon off a bot in psychosis.</summary>
internal sealed class DisarmObjective : AIObjective
{
    public override Identifier Identifier { get; set; } = "ntcs logistics disarm".ToIdentifier();
    internal Character Target { get; }
    private readonly Action<string, Color?> log;
    private AIObjectiveGoTo? approach;
    private float elapsed;

    internal DisarmObjective(Character character, AIObjectiveManager manager, Character target, Action<string, Color?> log)
        : base(character, manager, priorityModifier: 1)
    {
        Target = target;
        this.log = log;
    }

    protected override float GetPriority()
    {
        if (!IsAllowed)
        {
            HandleDisallowed();
            return Priority;
        }
        Priority = Abandon || IsCompleted ? 0 : 86;
        return Priority;
    }

    protected override bool CheckObjectiveState()
    {
        if (Target.Removed || Target.IsDead || Psychosis.Gun(Target) is null) IsCompleted = true;
        return IsCompleted;
    }

    protected override void Act(float deltaTime)
    {
        elapsed += deltaTime;
        if (elapsed > 180) { Abandon = true; return; }
        if (subObjectives.Any()) return;
        if (Vector2.Distance(character.WorldPosition, Target.WorldPosition) > 120 || !character.CanInteractWith(Target))
        {
            TryAddSubObjective(ref approach,
                constructor: () => new AIObjectiveGoTo(Target, character, objectiveManager) { CloseEnough = 80 },
                onCompleted: () => RemoveSubObjective(ref approach),
                onAbandon: () => RemoveSubObjective(ref approach));
            return;
        }
        var taken = new List<string>();
        foreach (var weapon in Target.Inventory.FindAllItems(i => i.GetComponent<RangedWeapon>() is not null || i.HasTag("weapon".ToIdentifier()), recursive: true).ToList())
        {
            if (!character.Inventory.TryPutItem(weapon, character, CharacterInventory.AnySlot)) weapon.Drop(character);
            taken.Add(weapon.Name);
        }
        character.Report($"{Target.Name}, спокойно. Оружие изъято до разбора (ст. 6 Устава).", identifier: $"ntcslogistics.disarm.{Target.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
        log($"СБ: {character.Name} обезоружил {Target.Name} (психоз): {string.Join(", ", taken)}", Color.Orange);
        IsCompleted = true;
    }

    public override void Reset()
    {
        base.Reset();
        approach = null;
    }
}
