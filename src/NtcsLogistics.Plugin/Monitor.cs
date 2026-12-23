#if CLIENT
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// A heart monitor at every operating table and hospital bed (the Neurotrauma items that put out «heartrate_out»): it beeps at
/// each heartbeat of the patient lying there, and in asystole it gives the continuous tone. The heart rate is worked out exactly as
/// Neurotrauma's table does it and as Better Health UI draws its graph: 60 at rest, up to 180 with increased heart rate, 180–300 in
/// fibrillation (irregular, some beats missed), 0 in cardiac arrest. The sounds are the same ones the health window uses
/// («ecg1», «flatline2»), heard from the bed itself. Client only: each player hears it with their own volume setting.
/// </summary>
internal static class Monitor
{
    private const float NormalRate = 60, MaxTachycardia = 180, MaxFibrillation = 300;
    private const float Range = 900;          // 9 m: the sick bay, not the whole deck
    private const float BeepVolume = 0.45f, FlatlineVolume = 0.3f;
    private const double DeadToneSeconds = 30;   // a dead patient: the long tone for half a minute, then the monitor is silent

    private sealed class Bed
    {
        internal Character? Patient;
        internal float SinceBeat, PerBeat = 1;
        internal SoundChannel? Flatline;
        internal double DeadSince = -1;
        internal double NextTry;
    }

    private static readonly Dictionary<Item, Bed> beds = new();
    private static readonly Random rnd = new();
    private static double nextScan;

    internal static void Update(float deltaTime)
    {
        var volume = ModSettings.MonitorVolume;
        if (volume <= 0 || GameMain.GameSession is not { IsRunning: true } || Submarine.MainSub is null) { StopAll(); return; }

        if (Timing.TotalTime >= nextScan)
        {
            nextScan = Timing.TotalTime + 5;
            Scan();
        }

        foreach (var (item, bed) in beds)
        {
            if (item.Removed) { Silence(bed); continue; }
            var patient = item.GetComponent<Controller>()?.User;
            if (patient is null || !patient.IsHuman || patient.Removed)
            {
                Silence(bed);
                bed.Patient = null;
                continue;
            }
            if (patient != bed.Patient)
            {
                Silence(bed);
                bed.Patient = patient;
                bed.SinceBeat = 0;
                bed.DeadSince = -1;
            }

            var (rate, stability) = HeartRate(patient);
            if (rate <= 0)
            {
                if (patient.IsDead)
                {
                    if (bed.DeadSince < 0) bed.DeadSince = Timing.TotalTime;
                    if (Timing.TotalTime - bed.DeadSince > DeadToneSeconds) { Silence(bed); continue; }
                }
                // Asystole: the continuous tone (started again if the player came back into range).
                if (bed.Flatline is not { IsPlaying: true } && Timing.TotalTime >= bed.NextTry)
                {
                    bed.NextTry = Timing.TotalTime + 1;
                    bed.Flatline?.Dispose();
                    bed.Flatline = SoundPlayer.PlaySound("flatline2", item.WorldPosition, FlatlineVolume * volume, Range, item.CurrentHull);
                    if (bed.Flatline is not null) bed.Flatline.Looping = true;
                }
                continue;
            }

            bed.DeadSince = -1;
            if (bed.Flatline is not null) { bed.Flatline.Dispose(); bed.Flatline = null; }

            bed.SinceBeat += deltaTime;
            if (bed.SinceBeat < bed.PerBeat) continue;
            bed.SinceBeat -= bed.PerBeat;
            if (bed.SinceBeat > 1) bed.SinceBeat = 0;
            // The next beat: in fibrillation the rhythm is irregular (as in Better Health UI's graph).
            bed.PerBeat = 1 / (rate / 60 * (1 + (1 - stability) * 2 * (float)rnd.NextDouble()));
            // In fibrillation some beats do not register at all.
            if (rnd.NextDouble() < stability || stability <= 0.05f && rnd.NextDouble() < 0.3)
                SoundPlayer.PlaySound("ecg1", item.WorldPosition, BeepVolume * volume, Range, item.CurrentHull);
        }
    }

    /// <summary>Neurotrauma's heart rate (its table's «heartrate_out», Better Health UI's monitor): rate per minute and rhythm stability.</summary>
    private static (float Rate, float Stability) HeartRate(Character c)
    {
        if (c.CharacterHealth is not { } health || c.IsDead) return (0, 0);
        if (health.GetAffliction("cardiacarrest") is { Strength: >= 0.5f }) return (0, 0);
        if (health.GetAffliction("fibrillation") is { } fib)
            return (MathHelper.Lerp(MaxTachycardia, MaxFibrillation, fib.Strength / 100 * (0.25f + (float)rnd.NextDouble())),
                Math.Clamp(1 - fib.Strength / 100, 0, 1));
        if ((health.GetAffliction("tachycardia") ?? health.GetAffliction("increasedheartrate")) is { } tachy)
            return (MathHelper.Lerp(NormalRate, MaxTachycardia, tachy.Strength / 100), 1);
        return (NormalRate, 1);
    }

    /// <summary>Every item with a «heartrate_out» connection: Neurotrauma's operating table and hospital bed.</summary>
    private static void Scan()
    {
        foreach (var gone in beds.Keys.Where(i => i.Removed).ToList())
        {
            Silence(beds[gone]);
            beds.Remove(gone);
        }
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || beds.ContainsKey(item) || item.Connections is not { } connections) continue;
            if (connections.Any(c => c.Name == "heartrate_out") && item.GetComponent<Controller>() is not null) beds[item] = new Bed();
        }
    }

    private static void Silence(Bed bed)
    {
        if (bed.Flatline is null) return;
        try { bed.Flatline.Dispose(); } catch { /* the sound system is closing */ }
        bed.Flatline = null;
    }

    /// <summary>Stops every tone and forgets the beds (round end, setting off, unload).</summary>
    internal static void StopAll()
    {
        if (beds.Count == 0) return;
        foreach (var bed in beds.Values) Silence(bed);
        beds.Clear();
        nextScan = 0;
    }
}
#endif
