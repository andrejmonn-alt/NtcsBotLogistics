using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// How an unconscious man lies on a hospital bed or an operating table. The game cannot do it itself: the bed sets where his limbs should be
/// pulled, but the unconscious body's own animation runs after it and drops every pull, unless somebody is holding him — and it is the
/// middle of the bed, not his torso's place on it, that he is teleported to every tick. So he hung there folded up, shaking, on his side or
/// his face. Here he is laid out limb by limb, from the seat of the bed outwards along the ragdoll's own joints, so nothing is stretched:
/// back on the raised headrest, face up, knees over the bend. Conscious men lie as the game has it. Runs on the server and on every client.
/// </summary>
internal static class BedPose
{
    private static Harmony? harmony;
    private static readonly HashSet<Controller> occupied = new();
    private static readonly Dictionary<Limb, (Vector2 Pos, float Rot)> placed = new();
    private static Character? held;   // the man whose bed is being updated right now

    // The seat of the bed, from the middle of its picture (px of the picture), and how far above it the pelvis lies (px of the world).
    private const float SeatX = -38, SeatY = 43, PelvisAbove = 10.5f;

    internal static void Patch()
    {
        try
        {
            harmony ??= new Harmony("ntcs.logistics.bedpose");
            harmony.Patch(AccessTools.Method(typeof(Controller), nameof(Controller.Update), new[] { typeof(float), typeof(Camera) }),
                prefix: new HarmonyMethod(typeof(BedPose), nameof(BeforeBed)), finalizer: new HarmonyMethod(typeof(BedPose), nameof(AfterBed)));
            harmony.Patch(AccessTools.Method(typeof(Character), nameof(Character.TeleportTo), new[] { typeof(Vector2) }),
                prefix: new HarmonyMethod(typeof(BedPose), nameof(NotByTheBed)));
            // The last thing before the physics step: whatever the animations did to him in between does not matter.
            harmony.Patch(AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.UpdateAll)), postfix: new HarmonyMethod(typeof(BedPose), nameof(LayAll)));
        }
        catch { Unpatch(); }   // as the game has it, then
    }

    internal static void Unpatch()
    {
        try { harmony?.UnpatchSelf(); } catch { /* closing */ }
        harmony = null;
        Reset();
    }

    internal static void Reset() { occupied.Clear(); placed.Clear(); held = null; }

    private static bool Lies(Controller bed, out Character patient)
    {
        patient = bed.User;
        return patient is { Removed: false, IsDead: false, CanMove: false, AnimController: HumanoidAnimController { SimplePhysicsEnabled: false } }
            && !bed.Item.Removed && patient.SelectedItem == bed.Item && patient.Submarine == bed.Item.Submarine;
    }

    private static void BeforeBed(Controller __instance)
    {
        if (!Beds.IsBed(__instance.Item)) return;
        if (__instance.User is null) { occupied.Remove(__instance); return; }
        occupied.Add(__instance);
        if (!Lies(__instance, out var patient)) return;
        held = patient;
        // His collider follows his torso, which is not in the middle of the bed; the bed treats only a man it finds in its middle.
        patient.AnimController.Collider.SetTransformIgnoreContacts(__instance.Item.SimPosition, patient.AnimController.Collider.Rotation);
    }

    private static void AfterBed() => held = null;

    /// <summary>
    /// The game teleports the man in a bed to its middle every tick: takes him off the submarine and looks for the room anew each time. A second after he
    /// was laid in the surgery Борислав Жуков was in the sea at 1200 m, and died of the pressure (28 Dec, 16:22). Laid out here, he
    /// never leaves the submarine at all.
    /// </summary>
    private static bool NotByTheBed(Character __instance) => __instance != held;

    private static void LayAll()
    {
        if (occupied.Count == 0) return;
        occupied.RemoveWhere(b => b.Item.Removed || b.User is null or { Removed: true });
        foreach (var bed in occupied)
            if (Lies(bed, out var patient)) Lay(bed, patient);
    }

    /// <summary>Degrees, for a head to the left and the face up (he faces right); mirrored for a bed turned round. Within the joints' limits.</summary>
    private static float Angle(LimbType limb) => limb switch
    {
        LimbType.Head => 52,
        LimbType.LeftThigh => 104,
        LimbType.RightThigh => 107,
        LimbType.LeftLeg => 76,
        LimbType.RightLeg => 74,
        LimbType.LeftFoot => 80,
        LimbType.RightFoot => 78,
        LimbType.LeftArm => 60,
        LimbType.RightArm => 64,
        LimbType.LeftForearm => 86,
        LimbType.RightForearm => 92,
        LimbType.LeftHand => 88,
        LimbType.RightHand => 94,
        _ => 66,
    };

    private static void Lay(Controller bed, Character patient)
    {
        var anim = patient.AnimController;
        var side = bed.Direction == Direction.Left ? -1f : 1f;
        // Face up: turned the other way he would lie on his face, his knees and elbows bent backwards.
        if (Math.Sign(anim.Dir) != Math.Sign(side)) anim.Flip();
        if ((anim.GetLimb(LimbType.Waist) ?? anim.GetLimb(LimbType.Torso)) is not { IsSevered: false } pelvis) return;

        float Rotation(Limb l) => MathHelper.ToRadians(Angle(l.type)) * side;
        placed.Clear();
        placed[pelvis] = (bed.Item.SimPosition + ConvertUnits.ToSimUnits(new Vector2(SeatX * side * bed.Item.Scale, SeatY * bed.Item.Scale + PelvisAbove)), Rotation(pelvis));
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var joint in anim.LimbJoints)
            {
                if (joint.IsSevered) continue;
                if (placed.TryGetValue(joint.LimbA, out var a) && !placed.ContainsKey(joint.LimbB))
                {
                    var rot = Rotation(joint.LimbB);
                    placed[joint.LimbB] = (a.Pos + Turn(joint.LocalAnchorA, a.Rot) - Turn(joint.LocalAnchorB, rot), rot);
                    grew = true;
                }
                else if (placed.TryGetValue(joint.LimbB, out var b) && !placed.ContainsKey(joint.LimbA))
                {
                    var rot = Rotation(joint.LimbA);
                    placed[joint.LimbA] = (b.Pos + Turn(joint.LocalAnchorB, b.Rot) - Turn(joint.LocalAnchorA, rot), rot);
                    grew = true;
                }
            }
        }
        foreach (var (limb, at) in placed)
        {
            if (limb.Removed || limb.IsSevered || limb.body is null) continue;
            limb.PullJointEnabled = false;
            limb.body.SetTransformIgnoreContacts(at.Pos, at.Rot);
            limb.body.ResetDynamics();
        }
        anim.Collider.SetTransformIgnoreContacts(anim.MainLimb.SimPosition, anim.MainLimb.Rotation);
        anim.Collider.ResetDynamics();
        placed.Clear();
    }

    private static Vector2 Turn(Vector2 v, float angle)
    {
        var (sin, cos) = MathF.SinCos(angle);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }
}
