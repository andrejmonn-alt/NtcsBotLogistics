using Barotrauma;
using Microsoft.Xna.Framework;
using NtcsBotAi;

namespace NtcsLogistics;

/// <summary>
/// A player is operating — on another or on himself. The bots saw only an open wound nobody of theirs was at and sewed it up, as they
/// should a man left open: twice in half a minute, under andrejmonn's own hands (28 Dec, 18:47). While he is at it the site is his: nobody
/// closes it, carries the patient off or comes with bandages; only a stopped heart or breath brings the reanimator. Opened by a bot, or
/// left by the player (gone, unconscious, 30 s away from the patient) — the bots finish and close as before.
/// </summary>
internal static class PlayerSurgery
{
    private static readonly Identifier[] OpenSite =
        new[] { "surgeryincision", "clampedbleeding", "retractedskin", "drilledbones", "bonecut" }.Select(s => s.ToIdentifier()).ToArray();

    private const float Near = 250;
    private const double AwaySeconds = 30;

    /// <summary>Patients a bot has cut into; until they are closed the operation is the bots'.</summary>
    private static readonly HashSet<ushort> byBots = new();
    private static readonly Dictionary<ushort, double> attended = new();

    internal static void Reset() { byBots.Clear(); attended.Clear(); }

    internal static void BotActed(Character patient) { if (!Open(patient)) byBots.Add(patient.ID); }

    internal static bool Open(Character patient) => patient.CharacterHealth.GetAllAfflictions().Any(a => a.Strength > 0.1f && OpenSite.Contains(a.Identifier));

    /// <summary>Checked where the bots' AI runs.</summary>
    internal static bool On(Character patient)
    {
        if (patient.IsDead || patient.Removed) return false;
        if (!Open(patient)) { byBots.Remove(patient.ID); attended.Remove(patient.ID); return false; }
        if (byBots.Contains(patient.ID)) return false;
        var now = Timing.TotalTime;
        if (Character.CharacterList.Any(c => c.IsPlayer && !c.IsDead && !c.Removed && !c.IsIncapacitated
                && (c == patient || c.SelectedCharacter == patient
                    || DutyReader.IsMedicByJob(c) && c.CurrentHull is not null && c.CurrentHull == patient.CurrentHull && Vector2.Distance(c.WorldPosition, patient.WorldPosition) < Near)))
        {
            attended[patient.ID] = now;
            return true;
        }
        return attended.TryGetValue(patient.ID, out var at) && now >= at && now - at < AwaySeconds;
    }

    /// <summary>Whether the bots leave the patient to the player altogether: yes, unless his heart or breath has stopped.</summary>
    internal static bool HandsOff(Character patient)
    {
        if (!On(patient)) return false;
        float Strength(string id) => patient.CharacterHealth.GetAfflictionStrengthByIdentifier(id.ToIdentifier());
        return Strength("cardiacarrest") < 0.1f && Strength("respiratoryarrest") < 0.1f;
    }
}
