using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Continuity lines spoken by the bots, controlled by <c>ntcsbotai.speech</c>. The interval applies to the whole crew:
/// the game's own (<c>Character.Speak</c>) is per character, and four bots asking for the same item became noise. Portuguese when
/// the game runs in Portuguese; English otherwise.
/// </summary>
internal static class Speech
{
    private const double ImmediateCooldown = 15;
    private const double MissingItemCooldown = 120;
    private const double EscalationCooldown = 120;
    private const double UnreachableCooldown = 60;
    private const double ActingMedicCooldown = 120;
    private const double SurgeryCooldown = 60;
    private const double SurgeryNeedCooldown = 120;
    private const double MinorFindingCooldown = 120;

    // Key → last time said (Timing.TotalTime, monotonic across rounds). Cleared in Runtime.Reset.
    private static readonly Dictionary<string, double> LastSaid = new();

    // Body is systemic (medicine, serum): the line does not mention a body part.
    private static readonly Dictionary<BodySite, (string Pt, string En)> Sites = new()
    {
        [BodySite.Head] = ("na cabeça", "head"),
        [BodySite.Torso] = ("no tronco", "torso"),
        [BodySite.LeftArm] = ("no braço esquerdo", "left arm"),
        [BodySite.RightArm] = ("no braço direito", "right arm"),
        [BodySite.LeftLeg] = ("na perna esquerda", "left leg"),
        [BodySite.RightLeg] = ("na perna direita", "right leg"),
    };

    private static readonly Dictionary<string, (string Pt, string En)> Procedures = new()
    {
        ["repair_artery"] = ("reparo da artéria", "artery repair"),
        ["repair_carotid"] = ("reparo da carótida", "carotid repair"),
        ["repair_aorta"] = ("reparo da aorta", "aortic repair"),
        ["repair_internal_bleeding"] = ("contenção do sangramento interno", "internal bleeding repair"),
        ["repair_stroke"] = ("cirurgia do AVC", "stroke surgery"),
        ["repair_aneurysm_aorta"] = ("cirurgia do aneurisma da aorta", "aortic aneurysm repair"),
        ["stent_rupture"] = ("stent na aorta", "aortic stent"),
        ["stent_aneurysm"] = ("stent na aorta", "aortic stent"),
        ["stent_coronary"] = ("stent coronário", "coronary stent"),
        ["stent_ischemia"] = ("stent coronário", "coronary stent"),
        ["repair_lung_clot"] = ("retirada do coágulo do pulmão", "lung clot removal"),
        ["repair_leg_clot"] = ("retirada do coágulo da perna", "leg clot removal"),
        ["repair_varices"] = ("sutura das varizes", "varices repair"),
        ["pacemaker"] = ("marca-passo", "pacemaker"),
        ["repair_aneurysm_brain"] = ("cirurgia do aneurisma cerebral", "brain aneurysm repair"),
        ["osteosynthesis"] = ("fixação da fratura", "fracture fixation"),
        ["spinal_implant"] = ("implante na coluna", "spinal implant"),
        ["drain_chest"] = ("dreno no tórax", "chest drain"),
        ["amputation"] = ("amputação do membro necrosado", "amputation of the necrotic limb"),
        ["close_incision"] = ("fechar a incisão", "closing the incision"),
    };

    // Told to a real player whose minor injury is left to heal (ADR-0022); {0} is the patient's name.
    private static readonly Dictionary<string, (string Pt, string En)> MinorFindings = new()
    {
        ["bleeding"] = ("O sangramento de {0} é leve, deve parar sozinho.", "{0}'s bleeding is minor, it should stop on its own."),
        ["burn"] = ("A queimadura de {0} é leve, deve sarar sozinha.", "{0}'s burn is minor, it should heal on its own."),
        ["foreign_body"] = ("O fragmento em {0} é pequeno, deve sair sozinho.", "The fragment in {0} is small, it should work its way out."),
        ["blood_loss"] = ("{0} perdeu pouco sangue, vai se recuperar sozinho.", "{0} lost only a little blood, it will recover on its own."),
    };

    /// <summary>One line per occurrence: the same key, said by any bot, only comes back after the interval.</summary>
    internal static void SayOnce(Character speaker, string key, string text, double cooldownSeconds)
    {
        if (!Settings.Speech || Runtime.IsMultiplayerClient) return;
        var now = RoundCoordinator.Now;
        if (LastSaid.TryGetValue(key, out var at) && now - at < cooldownSeconds) return;
        LastSaid[key] = now;
        speaker.Speak(text, null, 0, $"ntcsbotai.{key}".ToIdentifier(), (float)cooldownSeconds);
    }

    internal static void Reset() => LastSaid.Clear();

    /// <summary>Tells a real player that their minor injury heals on its own, instead of ignoring it in silence (ADR-0022).</summary>
    internal static void MinorFinding(Character medic, Character patient, string notice)
    {
        if (!MinorFindings.TryGetValue(notice, out var line)) return;
        SayOnce(medic, $"minor.{patient.ID}.{notice}", T(string.Format(line.Pt, patient.Name), string.Format(line.En, patient.Name)), MinorFindingCooldown);
    }

    /// <summary>Start of an intervention on a patient with an immediate threat: "Tourniquet on John's left arm!" (in Portuguese when the game is).</summary>
    internal static void Immediate(Character medic, Character patient, Candidate chosen)
    {
        var what = chosen.Item?.ItemId is { } itemId ? ItemName(itemId) : chosen.Intervention.Id == "cpr" ? T("RCP", "CPR") : chosen.Intervention.Id;
        var text = Sites.TryGetValue(chosen.Site, out var site)
            ? T($"{what} {site.Pt} de {patient.Name}!", $"{what} on {patient.Name}'s {site.En}!")
            : T($"{what} em {patient.Name}!", $"{what} on {patient.Name}!");
        SayOnce(medic, $"immediate.{patient.ID}", text, ImmediateCooldown);
    }

    internal static void ActingMedic(Character medic) =>
        SayOnce(medic, $"acting.{medic.ID}", T("Estamos sem médico: eu cuido dos feridos.", "We have no medic: I'll look after the wounded."), ActingMedicCooldown);

    internal static void MissingItem(Character medic, string itemId) =>
        SayOnce(medic, $"need.{itemId}", T($"Precisamos de {ItemName(itemId)}!", $"We need {ItemName(itemId)}!"), MissingItemCooldown);

    internal static void Escalation(Character medic, Character patient) =>
        SayOnce(medic, $"surgery.{patient.ID}", T($"{patient.Name} precisa de cirurgia.", $"{patient.Name} needs surgery."), EscalationCooldown);

    internal static void Operating(Character medic, Character patient, string procedureId)
    {
        var (pt, en) = Procedures.TryGetValue(procedureId, out var name) ? name : (procedureId, procedureId);
        SayOnce(medic, $"operate.{patient.ID}", T($"Vou operar {patient.Name}: {pt}.", $"Operating on {patient.Name}: {en}."), SurgeryCooldown);
    }

    internal static void SurgeryDone(Character medic, Character patient) =>
        SayOnce(medic, $"operated.{patient.ID}", T($"Cirurgia de {patient.Name} concluída.", $"{patient.Name}'s surgery is done."), SurgeryCooldown);

    internal static void SurgeryNeeds(Character medic, Character patient, string itemId) =>
        SayOnce(medic, $"surgery-need.{itemId}", T($"Precisamos de {ItemName(itemId)} para operar {patient.Name}.",
            $"We need {ItemName(itemId)} to operate on {patient.Name}."), SurgeryNeedCooldown);

    internal static void Unreachable(Character medic, Character patient) =>
        SayOnce(medic, $"unreachable.{patient.ID}", T($"Não consigo chegar até {patient.Name}.", $"I can't reach {patient.Name}."), UnreachableCooldown);

    private static string ItemName(string itemId) =>
        ItemPrefab.Prefabs.TryGet(itemId.ToIdentifier(), out var prefab) ? prefab.Name.Value : itemId;

    private static string T(string pt, string en) =>
        GameSettings.CurrentConfig.Language.Value.Value?.Contains("Portuguese", StringComparison.OrdinalIgnoreCase) == true ? pt : en;
}
