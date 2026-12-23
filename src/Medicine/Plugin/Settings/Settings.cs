using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// NtcsBotAi settings in the game menu (FR-14). The bots run on the server, so the server's value applies
/// (<see cref="SettingSyncMode.ServerAuthority"/>); clients with permission to configure the server can change them.
/// The game loads the saved values into these same instances after Init.
/// </summary>
internal static class Settings
{
    private static BooleanSetting? enabled;
    private static BooleanSetting? nonMedic;
    private static BooleanSetting? selfCare;
    private static BooleanSetting? conserve;
    private static BooleanSetting? speech;
    private static BooleanSetting? debug;
    private static NtcsBotAiOptions options = new();

    internal static void Register(ISettingsService service)
    {
        service.RegisterSetting(enabled = Create("ntcsbotai.enabled", true, "NTCS Bot AI Support: enabled",
            "Bots give first aid with NTCS Bot AI Support. When off, they drop their treatments immediately."));
        service.RegisterSetting(nonMedic = Create("ntcsbotai.nonmedic", true, "NTCS Bot AI Support: non-medic help",
            "With no medic available, other bots treat immediate life threats (e.g. a tourniquet on an arterial cut). With no conscious bot medic on the team, the bot with the highest medical skill steps in as acting medic."));
        service.RegisterSetting(selfCare = Create("ntcsbotai.selfcare", true, "NTCS Bot AI Support: self-care",
            "Injured bots with no medic available treat themselves."));
        service.RegisterSetting(conserve = Create("ntcsbotai.conserve", true, "NTCS Bot AI Support: conserve supplies",
            "Bots leave minor injuries that heal on their own (a small burn, a bleed that is clotting, mild blood loss) and keep scarce supplies for those who need them. Anything that threatens life is always treated."));
        service.RegisterSetting(speech = Create("ntcsbotai.speech", true, "NTCS Bot AI Support: speech",
            "The bots announce what they are doing in chat."));
        service.RegisterSetting(debug = Create("ntcsbotai.debug", false, "NTCS Bot AI Support: debug commands",
            "Enables the \"ntcsbotai debug\" subcommands in the console."));
    }

    internal static bool Enabled => enabled?.Value ?? true;

    internal static bool Speech => speech?.Value ?? true;

    /// <summary>Enables the <c>ntcsbotai debug</c> subcommands.</summary>
    internal static bool Debug => debug?.Value ?? false;

    /// <summary>Policy options; the same instance while the settings do not change (read every frame, without allocating).</summary>
    internal static NtcsBotAiOptions Options
    {
        get
        {
            var nonMedicValue = nonMedic?.Value ?? true;
            var selfCareValue = selfCare?.Value ?? true;
            var conserveValue = conserve?.Value ?? true;
            if (options.NonMedicLifeSaving != nonMedicValue || options.SelfCare != selfCareValue || options.Conserve != conserveValue)
                options = new NtcsBotAiOptions(nonMedicValue, selfCareValue, conserveValue);
            return options;
        }
    }

    internal static void Detach()
    {
        foreach (var s in new[] { enabled, nonMedic, selfCare, conserve, speech, debug }) NtcsLogistics.ModSettings.Scrub(s);
        enabled = nonMedic = selfCare = conserve = speech = debug = null;
        options = new();
    }

    private static BooleanSetting Create(string id, bool defaultValue, string label, string tooltip) => new(id.ToIdentifier(), defaultValue, label)
    {
        ToolTip = tooltip,
        ShowInUI = true,
        SyncMode = SettingSyncMode.ServerAuthority,
        IsAllowedToSet = (_, client) => client is null || client.HasPermission(ClientPermissions.ManageSettings),
    };
}
