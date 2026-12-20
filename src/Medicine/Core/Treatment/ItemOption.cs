namespace NtcsBotAi.Core;

public enum ItemSource { InHand, Inventory, World }

/// <summary>
/// An item the medic can use. <c>Ready</c> is false without battery, content or condition; <c>Tags</c> holds the contained
/// items and the item's tags; <c>Charges</c> is null when unknown (treated as sufficient).
/// </summary>
public sealed record ItemOption(string ItemId, ItemSource Source, float SecondsToHand, int? ItemEntityId, bool Ready = true,
    string[]? Tags = null, int? Charges = null, BloodGroup? DonorGroup = null, bool Contaminated = false);
