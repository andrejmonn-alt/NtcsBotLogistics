using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Neurotrauma's AutoPulse (<c>autocpr</c>) after the reanimator put it on (the <c>autopulse</c> intervention): once the heart has
/// held on its own for 6 s — no arrest, no fibrillation — or at once when the pressure is already high, a medic of ours within reach takes
/// it off (it keeps pushing the pressure up, +5 a second: at the former 30 s that made 150, from where Neurotrauma deals strokes), into
/// his pockets, so it goes back to the cabinet and serves the next one. With no medic there, whoever of our bots is near takes it off and
/// lays it down beside him. On a body it is taken off too. Every 3 s, where the bots' AI runs.
/// </summary>
internal static class AutoPulse
{
    private static readonly Identifier Id = "autocpr".ToIdentifier();
    private static readonly Identifier Arrest = "cardiacarrest".ToIdentifier();
    private static readonly Identifier Fibrillation = "fibrillation".ToIdentifier();
    private const double StableSeconds = 5;   // two checks in a row
    private const float HighPressure = 115;
    private const float Reach = 250;
    private static readonly Identifier Pressure = "bloodpressure".ToIdentifier();

    private static readonly Dictionary<ushort, double> stableSince = new();
    /// <summary>When it was last taken off him: put on again within two minutes, the heart does not hold — it stays on longer.</summary>
    private static readonly Dictionary<ushort, double> takenOff = new();
    private const double WeakStableSeconds = 30;
    private const float WeakHighPressure = 140;
    private static float timer;

    internal static void Reset() { stableSince.Clear(); takenOff.Clear(); }

    internal static void Update(float deltaTime, Action<string, Color?> print)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 3;
        var now = Timing.TotalTime;
        foreach (var patient in Character.CharacterList.Where(c => c.IsHuman && !c.Removed).ToList())
        {
            if (patient.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes) is not { } pulse || pulse.Prefab.Identifier != Id)
            {
                stableSince.Remove(patient.ID);
                continue;
            }
            var heartGoing = !patient.IsDead && patient.CharacterHealth.GetAfflictionStrengthByIdentifier(Arrest) < 0.1f
                && patient.CharacterHealth.GetAfflictionStrengthByIdentifier(Fibrillation) < 1;
            if (!heartGoing && !patient.IsDead) { stableSince.Remove(patient.ID); continue; }
            if (!patient.IsDead)
            {
                var weak = takenOff.TryGetValue(patient.ID, out var off) && now - off < 120;
                var pressed = patient.CharacterHealth.GetAfflictionStrengthByIdentifier(Pressure) > (weak ? WeakHighPressure : HighPressure);
                if (!stableSince.TryGetValue(patient.ID, out var since)) { stableSince[patient.ID] = since = now; if (!pressed) continue; }
                if (!pressed && now - since < (weak ? WeakStableSeconds : StableSeconds)) continue;
            }
            var medic = Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c != patient
                    && Vector2.Distance(c.WorldPosition, patient.WorldPosition) < Reach)
                .OrderByDescending(NtcsBotAi.DutyReader.IsMedicByJob).ThenBy(c => Vector2.DistanceSquared(c.WorldPosition, patient.WorldPosition)).FirstOrDefault();
            if (medic is null) continue;
            if (!NtcsBotAi.DutyReader.IsMedicByJob(medic)) pulse.Drop(medic);
            else if (!medic.Inventory.TryPutItem(pulse, medic, [InvSlotType.Any])) pulse.Drop(medic);
            stableSince.Remove(patient.ID);
            takenOff[patient.ID] = now;
            var line = patient.IsDead ? $"Снимаю автопульс с {patient.Name}. Пригодится живым." : $"Сердце держит само — снимаю автопульс с {patient.Name}.";
            medic.Report(line, Channel.Medic, identifier: $"ntcslogistics.autopulse.{patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"{medic.Name}: снял автопульс с {patient.Name}{(patient.IsDead ? " (погиб)" : " — сердце бьётся само")}, давление {patient.CharacterHealth.GetAfflictionStrengthByIdentifier(Pressure):0}", Color.LightBlue);
        }
    }
}
