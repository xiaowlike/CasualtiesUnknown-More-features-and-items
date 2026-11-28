using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(Item), "Start")]
    [DefaultExecutionOrder(-8800)]
    internal sealed class RaisedThrowPose : MonoBehaviour
    {
        private readonly BathArmPose.TransformState lowerState = new();
        private readonly BathArmPose.TransformState handState = new();
        private Item item;
        private bool drawn;
        internal Vector2? LaunchOrigin;
        internal Vector2? LaunchVelocity;

        private static void Postfix(Item __instance)
        {
            if (Supports(__instance) && !__instance.TryGetComponent<RaisedThrowPose>(out _))
                __instance.gameObject.AddComponent<RaisedThrowPose>();
        }

        internal static bool IsDropper(Item held) => held != null && StalactiteFeature.TryGetByItemId(held.id, out _);

        internal static bool Supports(Item held) => held != null &&
            (IsDropper(held) || System.Array.IndexOf(BoomerangItem.AllIds, held.id) >= 0);

        private void Awake() => item = GetComponent<Item>();
        private void OnDisable() => Restore();
        private void FixedUpdate() => Restore();
        private void Update() => Restore();

        private void Restore()
        {
            lowerState.Restore();
            handState.Restore();
            drawn = false;
        }

        private void LateUpdate()
        {
            var slot = transform.parent != null ? transform.parent.GetComponent<InventorySlot>() : null;
            Body body = slot != null ? slot.body : null;
            if (body == null || !body.conscious || body.sleeping || !slot.isHand ||
                TetherHandRelease.HandItem(body, slot.slot) != item || BathPourDriver.HasArmPose(body, slot.slot) ||
                !TryPlan(body, slot, transform.position, out var pose)) return;

            lowerState.Capture(pose.Lower);
            handState.Capture(pose.Hand);
            BathArmPose.MoveSegment(pose.Lower, pose.Elbow, pose.Elbow, pose.Angle);
            BathArmPose.MoveSegment(pose.Hand, pose.HandAnchor, pose.Wrist, pose.Angle);
            lowerState.Record();
            handState.Record();
            drawn = true;
        }

        internal static Vector2 Grip(Body body, Item held, int slotIndex, bool useDrawnPose = false)
        {
            if (held.TryGetComponent<RaisedThrowPose>(out var arm))
            {
                if (arm.LaunchOrigin.HasValue) return arm.LaunchOrigin.Value;
                if (useDrawnPose && arm.drawn) return held.transform.position;
                arm.Restore();
            }
            Vector2 grip = held.transform.position;
            var slot = body.slots != null && slotIndex >= 0 && slotIndex < body.slots.Length ? body.slots[slotIndex] : null;
            return TryPlan(body, slot, grip, out var pose) ? pose.Grip : grip + Vector2.up * 0.42f;
        }

        private static bool TryPlan(Body body, InventorySlot slot, Vector2 grip, out ArmPlan plan)
        {
            plan = default;
            if (slot == null || !slot.isHand || !BathArmPose.TryGetArm(body, slot.limb, out _, out var lower)) return false;
            var hand = slot.limb;
            Vector2 elbow = lower.transform.TransformPoint(lower.joint.anchor);
            Vector2 forearm = (Vector2)lower.transform.TransformPoint(hand.joint.connectedAnchor) - elbow;
            if (forearm.sqrMagnitude < 0.0025f) return false;

            float facing = body.isRight ? 1f : -1f;
            float angle = Mathf.Clamp(Vector2.SignedAngle(forearm, new Vector2(facing, 0.22f)), -78f, 78f);
            Vector2 handAnchor = hand.transform.TransformPoint(hand.joint.anchor);
            Vector2 wrist = elbow + BathArmPose.Rotate(forearm, angle);
            Vector2 raised = wrist + BathArmPose.Rotate(grip - handAnchor, angle);
            if (raised.y < grip.y)
            {
                angle = 0f;
                wrist = handAnchor;
                raised = grip;
            }
            plan = new ArmPlan(lower.transform, hand.transform, elbow, handAnchor, wrist, raised, angle);
            return true;
        }

        private readonly struct ArmPlan
        {
            internal readonly Transform Lower, Hand;
            internal readonly Vector2 Elbow, HandAnchor, Wrist, Grip;
            internal readonly float Angle;

            internal ArmPlan(Transform lower, Transform hand, Vector2 elbow, Vector2 handAnchor, Vector2 wrist, Vector2 grip, float angle)
            {
                Lower = lower;
                Hand = hand;
                Elbow = elbow;
                HandAnchor = handAnchor;
                Wrist = wrist;
                Grip = grip;
                Angle = angle;
            }
        }
    }
}
