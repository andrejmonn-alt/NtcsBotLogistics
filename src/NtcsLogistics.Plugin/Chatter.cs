#if CLIENT
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace NtcsLogistics;

/// <summary>
/// Bots' talk stays in the speech bubble over their heads and is kept out of the chat window: the chat is for the radio (reports on
/// the channels, orders, alarms) and for the players. Every ordinary (non-radio) line a bot speaks — the crew's chatter, jokes,
/// reactions, the game's own «мне нужно подводное снаряжение» — still shows above him as before. Client side only.
/// </summary>
internal static class Chatter
{
    private static Harmony? harmony;
    internal static string Status { get; private set; } = "не подключено";

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.chatter");
            var target = AccessTools.Method(typeof(ChatBox), nameof(ChatBox.AddMessage), [typeof(ChatMessage)]);
            if (target is null) { Status = "метод игры не найден"; return; }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Chatter), nameof(Prefix)));
            Status = "болтовня ботов — только в облачке";
        }
        catch (Exception ex)
        {
            Status = $"патч не встал: {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
    }

    private static bool Prefix(ChatMessage message) =>
        !(message?.SenderCharacter is { IsBot: true } && message.Type == ChatMessageType.Default);
}
#endif
