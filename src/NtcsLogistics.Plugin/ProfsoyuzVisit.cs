using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The RKKF's «Profsoyuz-19-N-1», a trade-union ship. It never docks: it crosses the level along the main passage and greets us
/// on the way (curtly on bad terms; at war it attacks). Its traders and agitators come to us on the Komarik.
/// </summary>
internal sealed class ProfsoyuzVisit : RkkfVisit
{
    private enum Phase { Transit, Attack }
    private Phase phase;
    private double start;
    private bool hailed;

    internal ProfsoyuzVisit(SubmarineEncounterMission mission, Action<string, Color?> print) : base(mission, print) { }

    internal override string State => phase == Phase.Transit ? "идёт транзитом" : "атакует";
    internal override bool HoldsUs => false;
    protected override bool CanHunt => phase == Phase.Transit;

    private void Tell(string text, string key)
    {
        if (Commander is not { } cmd) return;
        if (Ustav.Radio(cmd, $"[К1] «{Name}», {Rank(cmd)} {cmd.Name}: {text}", 1,
                identifier: $"ntcslogistics.profsoyuz.{key}".ToIdentifier(), minDurationBetweenSimilar: 20))
            Ustav.Banner($"«{Name}»: {text}");
    }

    protected override bool Place()
    {
        if (Submarine.MainSub is null || Rkkf.MainPath().Count < 2) return false;
        var from = Rkkf.StartPoint();
        Sub.SetPosition(from);
        CrewOrdersOff();
        if (StartWar()) { phase = Phase.Attack; return true; }
        Travel(Rkkf.ExitRoad(from));
        phase = Phase.Transit;
        start = Timing.TotalTime;
        return true;
    }

    internal override void OnOffended()
    {
        if (Rkkf.Current != Rkkf.Stance.War || phase == Phase.Attack) return;
        Say("attacked");
        TurnHostile();
        phase = Phase.Attack;
    }

    internal override void Update(float deltaTime)
    {
        if (Submarine.MainSub is not { } us) { Hide(); return; }
        if (Crew.All(c => c.IsDead || c.Removed)) { AutoBeacon(); Done = true; return; }
        if (phase == Phase.Attack) { War(us); return; }
        CrewOrdersOff();
        ArmTurrets();
        if (Emergency(us) || Hunt()) return;
        if (!hailed && Vector2.Distance(Sub.WorldPosition, us.WorldPosition) < 8000)
        {
            hailed = true;
            Tell(Rkkf.Current == Rkkf.Stance.Bad
                ? $"«{Ustav.CallSign(us)}», идём своим курсом. Дистанцию держите."
                : $"«{Ustav.CallSign(us)}», «{Name}» идёт транзитом. Привет экипажу от профсоюза, товарищи! Держитесь там.", "transit");
            Print($"РККФ: «{Name}» проходит мимо", Color.LightBlue);
        }
        if (Travel() || Timing.TotalTime - start > 900) Depart();
    }
}
