using Barotrauma;
using NtcsBotAi.Core;

namespace NtcsBotAi;

/// <summary>
/// Neurotrauma items: usable contents and tags as <c>Tags</c> (spent contents count as absent, and selection plans the
/// swap), blood group and contamination from the profile, AED charge.
/// </summary>
internal sealed class NtItemInspector : IItemInspector
{
    public ItemOption Describe(Item item, ItemSource source, float secondsToHand)
    {
        var id = item.Prefab.Identifier.Value;
        var tags = item.ContainedItems.Where(i => !ItemFinder.Depleted(i)).Select(i => i.Prefab.Identifier.Value).Concat(item.GetTags().Select(t => t.Value)).ToArray();
        var profile = Runtime.Profile;
        var battery = Battery(item);
        // AED and defibrillator: ready only with a battery; each shock spends 10 (fulgurium) or 20 condition, and the last charge may be partial.
        // A loose battery also reports the shocks it would give: a nearly empty one in the cabinet does not hide the preference for adrenaline.
        int? charges = IsShockDevice(id) ? battery is null ? 0 : Shots(battery) : item.HasTag(MobileBattery) ? Shots(item) : null;
        // Ready: no refill of the device itself and not spent (empty battery, tank running out). A spent battery inside the device
        // shows up as charge 0, so selection can plan the swap.
        var ready = !ItemFinder.Depleted(item);
        return new ItemOption(id, source, secondsToHand, item.ID, ready, tags, charges,
            profile?.BloodGroupOfItem(id), Contaminated: profile is not null && tags.Any(profile.IsContaminationTag));
    }

    public float? Charge(Item item) => Battery(item)?.Condition;

    private static bool IsShockDevice(string id) => id is "aed" or "defibrillator";

    private static readonly Identifier MobileBattery = "mobilebattery".ToIdentifier();

    /// <summary>Shocks the battery gives: each spends 10 (fulgurium) or 20 condition, and NT accepts the last partial charge.</summary>
    private static int Shots(Item battery) => (int)Math.Ceiling(battery.Condition / (battery.Prefab.Identifier.Value.Contains("fulgurium") ? 10f : 20f));

    private static Item? Battery(Item item) => item.ContainedItems.FirstOrDefault(i => i.Prefab.Identifier.Value.Contains("battery"));
}
