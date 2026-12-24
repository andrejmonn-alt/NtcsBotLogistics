using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A creature of the abyss — the game's (charybdis, endworm, latcher…) or Barotraumatic's (the rock worm, the rift worm, the void
/// leviathan, the fault…):
/// <list type="bullet">
/// <item>the hydrophone operator (or any officer of security) hears it within 400 m of the hull and calls on channel 0
/// «ЗВУК. БЕЗДНА.», and 10 s later «ПОВТОРЯЮ: ЗВУК. БЕЗДНА.»; the hatches of the brig (the Legat's «Концлагерь»: the one from the
/// arsenal and the one into the sea) are shut, and kept shut while it is near — one standing in the doorway is let through first;</item>
/// <item>within 200 m of the hull, and only with a captain aboard (bot or player), the abyss alarm sounds on every player's game
/// (content/Sounds/abyss.ogg, a local file; without it the horn), with a notice on the screen.</item>
/// </list>
/// Again for the same creature only after it has been farther than 500 m for two minutes.
/// </summary>
internal static class AbyssWatch
{
    private const float HearRange = 40000;
    private const float AlarmRange = 20000;
    private const float ForgetRange = 50000;
    private const double ForgetSeconds = 120;
    private const float Interval = 1;

    /// <summary>The notice the players' games watch for to play the abyss alarm.</summary>
    internal const string Marker = "ТВАРЬ БЕЗДНЫ";

    private static readonly string[] Species =
        ["charybdis", "endworm", "latcher", "abyss", "rockworm", "riftworm", "cthulhu", "voidleviathan", "endwhale", "fault"];

    private static float timer;
    private static readonly Dictionary<Character, double> heard = new();
    private static readonly Dictionary<Character, double> alarmed = new();
    private static readonly Dictionary<Character, double> farSince = new();

    internal static void Reset()
    {
        heard.Clear();
        alarmed.Clear();
        farSince.Clear();
        timer = 0;
        toldShut = false;
    }

    /// <summary>A living creature of the abyss: by the game's group «abyss», or by its kind. Not Barotraumatic's hallucinations.</summary>
    internal static bool Is(Character c)
    {
        if (c.IsDead || c.Removed || c.IsHuman) return false;
        var s = c.SpeciesName.Value.ToLowerInvariant();
        if (s.Contains("hallucination")) return false;
        try { if (c.Params?.Group.Value.Equals("abyss", StringComparison.OrdinalIgnoreCase) == true) return true; }
        catch { /* params unreadable: by the name */ }
        return Species.Any(s.Contains);
    }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = Interval;
        if (Submarine.MainSub is not { } sub || Level.Loaded is null || Level.IsLoadedOutpost || Outpost.Docked()) return;
        var now = Timing.TotalTime;
        foreach (var gone in heard.Keys.Concat(alarmed.Keys).Where(c => c.Removed || c.IsDead).Distinct().ToList())
        {
            heard.Remove(gone);
            alarmed.Remove(gone);
            farSince.Remove(gone);
        }

        var near = false;
        foreach (var c in Character.CharacterList)
        {
            if (c.Submarine == sub || !Is(c)) continue;
            var d = Mechanic.DistanceToHull(sub, c.WorldPosition);
            if (d > ForgetRange)
            {
                if (!farSince.ContainsKey(c)) farSince[c] = now;
                else if (now - farSince[c] > ForgetSeconds) { heard.Remove(c); alarmed.Remove(c); }
                continue;
            }
            farSince.Remove(c);
            if (d < HearRange) near = true;
            if (d < HearRange && !heard.ContainsKey(c)) Hear(sub, c, d, now, print);
            if (d < AlarmRange && !alarmed.ContainsKey(c) && CaptainAboard(sub)) Alarm(sub, c, d, now, print);
        }
        if (near) ShutBrig(sub, print);
        else toldShut = false;
    }

    private static Character? Speaker(Submarine sub) => Hydrophone.Listener(sub)
        ?? Security.Bots().Where(b => b.Submarine == sub && Life.Able(b)).OrderBy(b => SecurityTeam.Of(b) == SbRole.Hydro ? 0 : 1).ThenBy(b => b.ID).FirstOrDefault();

    private static void Hear(Submarine sub, Character c, float d, double now, Action<string, Color?> print)
    {
        // One call for several at once: the first of them heard in the last 20 s counts for the rest.
        var recent = heard.Values.Any(t => now - t < 20);
        heard[c] = now;
        print($"бездна: слышим {c.DisplayName} — {(int)(d / 100)} м от борта", Color.Orange);
        if (recent || Speaker(sub) is not { } who) return;
        Ustav.Report(who, "ЗВУК. БЕЗДНА.", Channel.Emergency, identifier: "ntcslogistics.abyss.sound".ToIdentifier(), minDurationBetweenSimilar: 5);
        Later.Invoke(() =>
        {
            if (Submarine.MainSub is null) return;
            var again = who is { IsDead: false, Removed: false, IsIncapacitated: false } ? who : Speaker(Submarine.MainSub);
            if (again is not null)
                Ustav.Report(again, "ПОВТОРЯЮ: ЗВУК. БЕЗДНА.", Channel.Emergency, identifier: "ntcslogistics.abyss.repeat".ToIdentifier(), minDurationBetweenSimilar: 5);
        }, 10f);
        lastShut = double.MinValue;   // shut the brig at once
    }

    private static bool CaptainAboard(Submarine sub) => Character.CharacterList.Any(c => c.IsHuman && !c.IsDead && !c.Removed && !c.IsIncapacitated
        && c.IsOurCrew() && c.HasJob("captain") && c.Submarine is { } s && (s == sub || sub.IsConnectedTo(s)));

    private static void Alarm(Submarine sub, Character c, float d, double now, Action<string, Color?> print)
    {
        var recent = alarmed.Values.Any(t => now - t < 30);
        alarmed[c] = now;
        if (recent) return;
        var name = Ustav.ContactName(c);
        Ustav.Banner($"ТРЕВОГА! {Marker} — {name}, {(int)(d / 100)} м от борта.");
        if (Captain.Bot() is { } cap)
            Ustav.Report(cap, $"Тревога! Тварь бездны у борта — {name}, {(int)(d / 100)} м. Всем по местам.", Channel.Emergency,
                identifier: "ntcslogistics.abyss.alarm".ToIdentifier(), minDurationBetweenSimilar: 20);
        print($"бездна: сигнал тревоги — {name} в {(int)(d / 100)} м", Color.Red);
    }

    private static double lastShut = double.MinValue;
    private static bool toldShut;

    /// <summary>The brig's hatches shut (none of them with someone in the doorway), every 5 s while an abyss creature is within hearing.</summary>
    private static void ShutBrig(Submarine sub, Action<string, Color?> print)
    {
        var now = Timing.TotalTime;
        if (now - lastShut < 5) return;
        lastShut = now;
        if (Brig.Room() is not { } room) return;
        var shut = 0;
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || item.Submarine != sub || item.GetComponent<Door>() is not { LinkedGap: { } gap } door) continue;
            if (!gap.linkedTo.Contains(room) || !door.IsOpen || door.IsBroken || door.IsStuck) continue;
            if (Character.CharacterList.Any(ch => !ch.IsDead && Vector2.Distance(ch.WorldPosition, item.WorldPosition) < 90)) continue;
            door.TrySetState(false, isNetworkMessage: false, sendNetworkMessage: true);
            shut++;
        }
        if (shut == 0) return;
        var near = Character.CharacterList.Where(ch => ch.IsBot && !ch.IsDead && !ch.IsIncapacitated && ch.IsOurCrew() && ch.Submarine == sub)
            .OrderBy(ch => ch.CurrentHull == room ? 0 : 1).ThenBy(ch => Vector2.DistanceSquared(ch.WorldPosition, room.WorldPosition)).FirstOrDefault();
        if (!toldShut && near is not null)
            near.Report($"Люк «{room.DisplayName}» задраен — бездна рядом.", identifier: "ntcslogistics.abyss.brig".ToIdentifier(), minDurationBetweenSimilar: 60);
        toldShut = true;
        print($"бездна: люки «{room.DisplayName}» закрыты ({shut})", Color.Orange);
    }
}
