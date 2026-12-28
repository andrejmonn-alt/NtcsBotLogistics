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
    private static List<Controller> all = [];
    private static double scanned = -1;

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
    internal static Item? FreeIn(Hull? hull) => hull is null || Heel(hull.Submarine) > StaysOnAt ? null : Item.ItemList.FirstOrDefault(i => !i.Removed && i.CurrentHull == hull && IsBed(i)
        && i.Condition > 0 && i.GetComponent<Controller>() is { User: null, AllowPuttingInOtherCharacters: true });

    /// <summary>
    /// The bed or table he lies in, by the bed's own record of its user. Not by his <c>SelectedItem</c>: the game clears that every tick
    /// for anyone unconscious, so nobody unconscious was ever known to be in a bed — not laid out, dragged against it, never taken off.
    /// </summary>
    internal static Item? Of(Character c)
    {
        var now = Timing.TotalTime;
        if (scanned < 0 || now < scanned || now - scanned > 2)
        {
            scanned = now;
            all = Item.ItemList.Where(i => !i.Removed && IsBed(i)).Select(i => i.GetComponent<Controller>()).OfType<Controller>().ToList();
        }
        foreach (var bed in all)
            if (bed.User == c && !bed.Item.Removed) return bed.Item;
        return null;
    }

    internal static bool InBed(Character c) => Of(c) is not null;

    /// <summary>
    /// Puts him at a place of a room in the submarine's own coordinates. The game's TeleportTo goes through the world's: takes him off the
    /// submarine and looks for the room anew — and on a submarine that heels over (the SubmarineTilt mod) that place is outside the hull.
    /// </summary>
    internal static void Put(Character c, Hull room, Vector2 position)
    {
        c.AnimController.CurrentHull = room;
        c.CurrentHull = room;
        c.Submarine = room.Submarine;
        c.AnimController.SetPosition(FarseerPhysics.ConvertUnits.ToSimUnits(position));
    }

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

    private static readonly System.Reflection.MethodInfo? SetUser = HarmonyLib.AccessTools.PropertySetter(typeof(Controller), nameof(Controller.User));
    private static readonly System.Reflection.MethodInfo? CancelUsing = HarmonyLib.AccessTools.Method(typeof(Controller), "CancelUsing", new[] { typeof(Character) });

    /// <summary>From this heel a man who cannot hold on slides off; nobody is laid in bed again till it is under <see cref="StaysOnAt"/>.</summary>
    private const float ThrownAt = 30, StaysOnAt = 25;

    /// <summary>How far the submarine heels over, degrees (0 in the plain game; the SubmarineTilt mod turns the hull itself).</summary>
    internal static float Heel(Submarine? sub) => sub?.PhysicsBody is { } body ? Math.Abs(MathHelper.ToDegrees(MathHelper.WrapAngle(body.Rotation))) : 0;

    internal static bool TooSteep(Submarine? sub) => Heel(sub) > StaysOnAt;

    /// <summary>
    /// The heel throws the helpless off the bed: onto the deck or the wall below, inside the submarine. Those awake the SubmarineTilt mod
    /// throws off itself; the unconscious it does not see in a bed at all.
    /// </summary>
    internal static bool Throw(Controller bed, Character patient)
    {
        if (GameMain.NetworkMember is { IsClient: true } || patient.Submarine is not { PhysicsBody: { } hull } sub || Heel(sub) < ThrownAt) return false;
        CancelUsing?.Invoke(bed, [patient]);
        SetUser?.Invoke(bed, [null]);
        // Down, as the submarine's own coordinates have it.
        var slide = new Vector2(-MathF.Sin(hull.Rotation), -MathF.Cos(hull.Rotation)) * 1.8f;
        patient.AnimController.Collider.LinearVelocity += slide;
        foreach (var limb in patient.AnimController.Limbs)
            if (!limb.IsSevered && !limb.Removed && limb.body is { } body) body.LinearVelocity += slide;
        Rkkf.Log($"койка: {patient.Name} сброшен креном {Heel(sub):0}°", null);
        return true;
    }

    /// <summary>Takes a patient off his bed to carry him elsewhere (a fire, the surgery) or to pump his heart on the floor; the bed is free at once.</summary>
    internal static void Release(Character patient)
    {
        if (Of(patient) is not { } bedItem || bedItem.GetComponent<Controller>() is not { } bed) return;
        CancelUsing?.Invoke(bed, [patient]);
        SetUser?.Invoke(bed, [null]);
        // Down on the floor beside the bed, towards the middle of the room: let go where he lay, the body stayed on the bed's frame
        // half off it, folded and twisted (Sherry Pearson in the reanimation, 01:10 — and every CPR started "on the floor" so).
        if (GameMain.NetworkMember is not { IsClient: true } && bedItem.CurrentHull is { } room && (patient.IsDead || patient.IsIncapacitated))
        {
            var side = bedItem.Position.X < room.Rect.Center.X ? 1 : -1;
            var x = MathHelper.Clamp(bedItem.Position.X + side * (bedItem.Rect.Width / 2f + 50), room.Rect.X + 40, room.Rect.Right - 40);
            Put(patient, room, new Vector2(x, room.Rect.Y - room.Rect.Height + 60));
        }
    }

    internal static void Reset()
    {
        prepared.Clear();
        all = [];
        scanned = -1;
        BedPose.Reset();
        timer = 0;
    }
}
