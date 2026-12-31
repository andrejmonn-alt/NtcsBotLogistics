using Barotrauma;
using NtcsBotAi.Core;
using NtcsBotAi.Profiles.Neurotrauma;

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
        int? charges = IsShockDevice(id) ? battery is null ? 0 : Shots(battery) : item.HasTag(MobileBattery) ? Shots(item) : Uses(item, id);
        // Ready: no refill of the device itself and not spent (empty battery, tank running out). A spent battery inside the device
        // shows up as charge 0, so selection can plan the swap.
        // A rag or a drip that has gone cold does nothing until a heating container warms it again («NTCS Thermal»).
        var ready = !ItemFinder.Depleted(item) && charges is not 0 || IsShockDevice(id) && !ItemFinder.Depleted(item);
        return new ItemOption(id, source, secondsToHand, item.ID, ready, tags, charges,
            profile?.BloodGroupOfItem(id), Contaminated: profile is not null && tags.Any(profile.IsContaminationTag));
    }

    public float? Charge(Item item) => Battery(item)?.Condition;

    /// <summary>Uses left in the addon's items («NTCS Thermal»): the warm rag gives four, the nanites four, the warm drip one.</summary>
    private static int? Uses(Item item, string id) => id switch
    {
        ThermalPack.WarmRag => item.Condition <= ThermalPack.ColdCondition ? 0 : (int)Math.Ceiling((item.Condition - ThermalPack.ColdCondition) / ThermalPack.UseCondition),
        ThermalPack.WarmBag => item.Condition <= ThermalPack.ColdCondition ? 0 : 1,
        ThermalPack.Nanites => (int)Math.Ceiling(item.Condition / ThermalPack.UseCondition),
        _ => null,
    };

    private static bool IsShockDevice(string id) => id is "aed" or "defibrillator" or ChronicPack.Cardioverter;

    private static readonly Identifier MobileBattery = "mobilebattery".ToIdentifier();

    /// <summary>Shocks the battery gives: each spends 10 (fulgurium) or 20 condition, and NT accepts the last partial charge.</summary>
    private static int Shots(Item battery) => (int)Math.Ceiling(battery.Condition / (battery.Prefab.Identifier.Value.Contains("fulgurium") ? 10f : 20f));

    private static Item? Battery(Item item) => item.ContainedItems.FirstOrDefault(i => i.Prefab.Identifier.Value.Contains("battery"));
}
