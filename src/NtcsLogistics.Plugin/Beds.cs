using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Hospital beds as patients' beds. The outpost hospital bed (opdeco_hospitalbed) the game gives only to someone lying down by himself: an
/// unconscious man put there is thrown off at once. On our sub its beds take a patient carried in — like Neurotrauma's operating table —
/// and keep him while he is down (a conscious man gets up as before). Runs on the server and on every client alike, so both see him lying.
/// Medics lay the unconscious they carried into their room on a free bed there (<see cref="NtcsBotAi.SecureStep"/>), and the surgeon
/// uses a bed of the surgery as a table where there is no operating table.
/// </summary>
internal static class Beds
{
    private static float timer;
    private static readonly HashSet<Item> prepared = new();

    internal static bool IsBed(Item i) => i.Prefab.Identifier == "opdeco_hospitalbed" || i.HasTag("operatingtable".ToIdentifier());

    internal static void Update(float deltaTime)
    {
        timer -= deltaTime;
        if (timer > 0) return;
        timer = 5;
        prepared.RemoveWhere(i => i.Removed);
        if (Submarine.MainSub is not { } sub) return;
        // The dead do not stay in bed: the bed held a body as it holds the unconscious (he is «knocked down»), so the corpses lay
        // there till the end of the round, the beds taken, and the medic could not carry them off (13:30, Melany Rolfe, Muoi Aguilar).
        if (GameMain.NetworkMember is not { IsClient: true })
        {
            foreach (var dead in Character.CharacterList.Where(c => c.IsDead && !c.Removed && InBed(c)).ToList()) Release(dead);
            // A medic treating someone who lies in a bed lets go of him (the twisted pose) unless he is carrying him off it; a player is left alone.
            foreach (var holder in Character.CharacterList.Where(c => c.IsBot && c.SelectedCharacter is { } p && InBed(p)
                         && c.AIController is HumanAIController { ObjectiveManager.CurrentObjective: NtcsBotAi.TreatPatientObjective }).ToList()) holder.DeselectCharacter();
            KeepResusOpen(sub);
        }
        foreach (var item in Item.ItemList)
        {
            if (item.Submarine != sub || item.Prefab.Identifier != "opdeco_hospitalbed" || prepared.Contains(item)) continue;
            if (item.GetComponent<Controller>() is not { } bed) continue;
            bed.AllowPuttingInOtherCharacters = true;
            bed.ForceUserToStayAttached = true;
            prepared.Add(item);
        }
    }

    /// <summary>
    /// The reanimation's inner door stays open. On the Legat it opens only from the surgery side (the button is there): a bot closed it
    /// behind him and the reanimation was cut off for anyone coming from inside. Reopened unless water stands on either side.
    /// </summary>
    private static void KeepResusOpen(Submarine sub)
    {
        if (NtcsBotAi.MedicTeam.ResusRoomOf(sub) is not { } resus) return;
        foreach (var door in Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<Door>()).Where(d => d?.LinkedGap is { IsRoomToRoom: true } g && g.linkedTo.Contains(resus)))
        {
            if (door!.IsOpen || door.Item.Condition <= 0) continue;
            if (door.LinkedGap.linkedTo.OfType<Hull>().Any(h => h.WaterPercentage > 15 || h.FireSources.Count > 0)) continue;
            door.TrySetState(true, isNetworkMessage: false, sendNetworkMessage: true);
        }
    }

    /// <summary>A free bed (or operating table) in this room: nobody lying in it.</summary>
    internal static Item? FreeIn(Hull? hull) => hull is null ? null : Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == hull && IsBed(i)
        && i.Condition > 0 && i.GetComponent<Controller>() is { User: null, AllowPuttingInOtherCharacters: true });

    internal static bool InBed(Character c) => c.SelectedItem is { } i && IsBed(i);

    /// <summary>
    /// The medic takes hold of his patient to treat him — unless the patient lies on a bed or a table: then he is treated where he lies,
    /// and let go if held. Held there, the game drags his arms and torso to the medic's hands while the table holds the rest of him in
    /// its pose: he ended up crouched and twisted on the table.
    /// </summary>
    internal static void Touch(Character medic, Character patient)
    {
        if (InBed(patient)) { if (medic.SelectedCharacter == patient) medic.DeselectCharacter(); return; }
        if (medic.SelectedCharacter != patient) medic.SelectCharacter(patient);
    }

    /// <summary>
    /// Takes a patient off his bed to carry him elsewhere (a fire, the surgery): the bed lets go for a moment — it stops holding him and he
    /// is no longer on it — and takes patients again a few seconds later.
    /// </summary>
    internal static void Release(Character patient)
    {
        if (patient.SelectedItem is not { } bedItem || !IsBed(bedItem) || bedItem.GetComponent<Controller>() is not { } bed) return;
        bed.ForceUserToStayAttached = false;
        patient.SelectedItem = null;
        prepared.Remove(bedItem);
        timer = Math.Min(timer, 3);
        // Down on the floor beside the bed, towards the middle of the room: let go where he lay, the body stayed on the bed's frame
        // half off it, folded and twisted (Sherry Pearson in the reanimation, 01:10 — and every CPR started "on the floor" so).
        if (GameMain.NetworkMember is not { IsClient: true } && bedItem.CurrentHull is { } room && (patient.IsDead || patient.IsIncapacitated))
        {
            // Within the submarine's own coordinates: the game's TeleportTo takes him off the submarine first and looks for the room again.
            var side = bedItem.Position.X < room.Rect.Center.X ? 1 : -1;
            var x = MathHelper.Clamp(bedItem.Position.X + side * (bedItem.Rect.Width / 2f + 50), room.Rect.X + 40, room.Rect.Right - 40);
            var y = room.Rect.Y - room.Rect.Height + 60;
            if (patient.Submarine == room.Submarine) patient.AnimController.SetPosition(FarseerPhysics.ConvertUnits.ToSimUnits(new Vector2(x, y)));
            else patient.TeleportTo(new Vector2(x, y) + (room.Submarine?.Position ?? Vector2.Zero));
        }
    }

    internal static void Reset()
    {
        prepared.Clear();
        BedPose.Reset();
        timer = 0;
    }
}
