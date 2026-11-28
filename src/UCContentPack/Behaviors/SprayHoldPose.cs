using UnityEngine;

namespace UCContentPack.Behaviors
{
    [DefaultExecutionOrder(-9000)]
    internal sealed class SprayHoldPose : MonoBehaviour
    {
        private readonly BathArmPose.TransformState upperState = new();
        private readonly BathArmPose.TransformState lowerState = new();
        private readonly BathArmPose.TransformState handState = new();
        private readonly BathArmPose.TransformState bottleState = new();
        private Item item;
        private SpriteRenderer sprite;
        private bool drawn;
        private bool originalFlip;
        private bool drawnFlip;
        private Vector2 shotDirection;
        private Vector2? shotTarget;
        private float shotUntil;

        internal readonly struct SprayRay
        {
            internal readonly Vector2 Origin;
            internal readonly Vector2 Direction;

            internal SprayRay(Vector2 origin, Vector2 direction)
            {
                Origin = origin;
                Direction = direction;
            }
        }

        private void Awake()
        {
            item = GetComponent<Item>();
            sprite = GetComponent<SpriteRenderer>();
        }

        private void Update() => Restore();
        private void FixedUpdate() => Restore();
        private void OnDisable() => Restore();

        private void LateUpdate()
        {
            InventorySlot slot = transform.parent != null ? transform.parent.GetComponent<InventorySlot>() : null;
            Body body = slot != null ? slot.body : null;
            if (body == null || !body.conscious || body.sleeping || body.handSlot != slot.slot ||
                TetherHandRelease.HandItem(body, slot.slot) != item || BathPourDriver.HasArmPose(body, slot.slot)) return;

            bool showLastShot = PlayerCamera.main?.body != body && Time.time < shotUntil;
            Vector2? target = showLastShot ? shotTarget : SprayBottle.AimPoint(body);
            Vector2 fallback = showLastShot ? shotDirection : Face(body);
            Draw(body, slot, fallback, target, out _);
        }

        internal void RecordShot(Vector2 direction, Vector2? target)
        {
            shotDirection = direction;
            shotTarget = target;
            shotUntil = Time.time + 0.22f;
        }

        internal static SprayRay AimForUse(Body body, int slotIndex, Item item, Vector2? target)
        {
            Vector2 fallback = Face(body);
            if (item.TryGetComponent<SprayHoldPose>(out var pose))
            {
                pose.Restore();
                var slot = body.slots[slotIndex];
                if (!BathPourDriver.HasArmPose(body, slotIndex) && pose.Draw(body, slot, fallback, target, out var shot))
                {
                    pose.RecordShot(shot.Direction, target);
                    pose.Restore();
                    return shot;
                }
            }
            Vector2 origin = Nozzle(item.GetComponent<SpriteRenderer>(), item.transform);
            return new SprayRay(origin, DirectionTo(origin, target, fallback));
        }

        private static Vector2 Face(Body body) => body.isRight ? Vector2.right : Vector2.left;

        private static Vector2 DirectionTo(Vector2 origin, Vector2? target, Vector2 fallback)
        {
            if (!target.HasValue) return fallback;
            Vector2 delta = target.Value - origin;
            return delta.sqrMagnitude > 0.0001f && delta.sqrMagnitude < float.PositiveInfinity ? delta.normalized : fallback;
        }

        private bool Draw(Body body, InventorySlot slot, Vector2 fallback, Vector2? target, out SprayRay shot)
        {
            shot = default;
            if (slot == null || !BathArmPose.TryGetArm(body, slot.limb, out var upper, out var lower)) return false;
            Limb hand = slot.limb;
            Vector2 shoulder = upper.transform.TransformPoint(upper.joint.anchor);
            Vector2 onUpper = upper.transform.TransformPoint(lower.joint.connectedAnchor);
            Vector2 onLower = lower.transform.TransformPoint(lower.joint.anchor);
            Vector2 wristOnLower = lower.transform.TransformPoint(hand.joint.connectedAnchor);
            Vector2 wristOnHand = hand.transform.TransformPoint(hand.joint.anchor);
            Vector2 upperVector = onUpper - shoulder;
            Vector2 lowerVector = wristOnLower - onLower;
            if (upperVector.sqrMagnitude < 0.0025f || lowerVector.sqrMagnitude < 0.0025f) return false;

            float facing = body.isRight ? 1f : -1f;
            Vector2 armAim = DirectionTo(shoulder, target, fallback);
            float pitch = Mathf.Atan2(armAim.y, Mathf.Max(0.01f, armAim.x * facing)) * Mathf.Rad2Deg;
            pitch = Mathf.Clamp(pitch, -65f, 70f);
            Vector2 upperGoal = BathArmPose.Rotate(new Vector2(0.26f * facing, -1f), facing * pitch * 0.62f);
            Vector2 lowerGoal = BathArmPose.Rotate(new Vector2(facing, 0.20f), facing * pitch);
            float upperAngle = Vector2.SignedAngle(upperVector, upperGoal);
            float lowerAngle = Vector2.SignedAngle(lowerVector, lowerGoal);
            Vector2 elbow = shoulder + BathArmPose.Rotate(upperVector, upperAngle);
            Vector2 wrist = elbow + BathArmPose.Rotate(lowerVector, lowerAngle);

            upperState.Capture(upper.transform);
            lowerState.Capture(lower.transform);
            handState.Capture(hand.transform);
            bottleState.Capture(transform);
            BathArmPose.MoveSegment(upper.transform, shoulder, shoulder, upperAngle);
            BathArmPose.MoveSegment(lower.transform, onLower, elbow, lowerAngle);
            BathArmPose.MoveSegment(hand.transform, wristOnHand, wrist, lowerAngle);

            if (sprite != null) originalFlip = sprite.flipX;

            // First pose the arm around the shoulder, then reconcile the rotating nozzle with the cursor.
            Vector2 grip = transform.position;
            Vector2 direction = DirectionTo(grip, target, fallback);
            bool pointsRight = Mathf.Abs(direction.x) < 0.015f ? body.isRight : direction.x > 0f;
            int passes = target.HasValue && (target.Value - grip).sqrMagnitude > 1f ? 4 : 1;
            Vector2 nozzle = grip;
            for (int i = 0; i < passes; i++)
            {
                TurnBottle(direction, pointsRight);
                nozzle = Nozzle(sprite, transform);
                Vector2 corrected = DirectionTo(nozzle, target, direction);
                if ((corrected - direction).sqrMagnitude < 0.000001f) break;
                direction = corrected;
            }
            shot = new SprayRay(nozzle, DirectionTo(nozzle, target, direction));

            upperState.Record();
            lowerState.Record();
            handState.Record();
            bottleState.Record();
            drawn = true;
            return true;
        }

        private void TurnBottle(Vector2 direction, bool pointsRight)
        {
            float aim = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            float z = Mathf.DeltaAngle(pointsRight ? 0f : 180f, aim);
            transform.rotation = Quaternion.Euler(0f, 0f, z);
            if (sprite == null) return;

            // The source artwork faces left. Account for the character's mirrored parent transform.
            drawnFlip = Vector2.Dot(transform.TransformVector(Vector3.right), direction) > 0f;
            sprite.flipX = drawnFlip;
        }

        internal static Vector2 Nozzle(SpriteRenderer renderer, Transform bottle)
        {
            if (renderer == null || renderer.sprite == null) return bottle.position;
            Sprite art = renderer.sprite;
            // The stock 6 × 12 sprites share a nozzle. The custom artwork has its own anchor.
            Vector2 point = bottle.TryGetComponent<Item>(out var held) && SprayBottle.IsVanillaSprayer(held.id)
                ? new Vector2(0.5f, 10.5f)
                : new Vector2(30.5f, art.rect.height - 15.5f);
            Vector2 local = (point - art.pivot) / art.pixelsPerUnit;
            if (renderer.flipX) local.x = -local.x;
            if (renderer.flipY) local.y = -local.y;
            return renderer.transform.TransformPoint(local);
        }

        private void Restore()
        {
            if (!drawn) return;
            drawn = false;
            upperState.Restore();
            lowerState.Restore();
            handState.Restore();
            bottleState.Restore();
            if (sprite != null && sprite.flipX == drawnFlip) sprite.flipX = originalFlip;
        }
    }
}
