using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>Describes a game item for selection, with what the profile knows about it (contents, readiness, blood).</summary>
internal interface IItemInspector
{
    ItemOption Describe(Item item, ItemSource source, float secondsToHand);

    /// <summary>Charge of the device (battery condition), or <c>null</c> if the item has no battery.</summary>
    float? Charge(Item item);
}
