using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Neurotrauma's AutoPulse (<c>autocpr</c>) after the reanimator put it on (the <c>autopulse</c> intervention): once the heart has
/// held on its own for 30 s — no arrest, no fibrillation — a medic of ours within reach takes it off (it keeps pushing the pressure
/// up, +5 a second, and eats the battery), into his pockets, so it goes back to the cabinet and serves the next one. On a body it is
/// taken off too. Every 3 s, where the bots' AI runs.
/// </summary>
internal static class AutoPulse
{
    private static readonly Identifier Id = "autocpr".ToIdentifier();
    private static readonly Identifier Arrest = "cardiacarrest".ToIdentifier();
    private static readonly Identifier Fibrillation = "fibrillation".ToIdentifier();
    private const double StableSeconds = 30;
    private const float Reach = 250;

    private static readonly Dictionary<ushort, double> stableSince = new();
    private static float timer;

    internal static void Reset() => stableSince.Clear();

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
                if (!stableSince.TryGetValue(patient.ID, out var since)) { stableSince[patient.ID] = now; continue; }
                if (now - since < StableSeconds) continue;
            }
            var medic = Character.CharacterList.Where(c => c.IsBot && !c.IsDead && !c.IsIncapacitated && c.IsOurCrew() && c != patient
                    && NtcsBotAi.DutyReader.IsMedicByJob(c) && Vector2.Distance(c.WorldPosition, patient.WorldPosition) < Reach)
                .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, patient.WorldPosition)).FirstOrDefault();
            if (medic is null) continue;
            if (!medic.Inventory.TryPutItem(pulse, medic, [InvSlotType.Any])) pulse.Drop(medic);
            stableSince.Remove(patient.ID);
            var line = patient.IsDead ? $"Снимаю автопульс с {patient.Name}. Пригодится живым." : $"Сердце держит само — снимаю автопульс с {patient.Name}.";
            medic.Report(line, Channel.Medic, identifier: $"ntcslogistics.autopulse.{patient.ID}".ToIdentifier(), minDurationBetweenSimilar: 20);
            print($"{medic.Name}: снял автопульс с {patient.Name}{(patient.IsDead ? " (погиб)" : " — сердце 30 с бьётся само")}", Color.LightBlue);
        }
    }
}
