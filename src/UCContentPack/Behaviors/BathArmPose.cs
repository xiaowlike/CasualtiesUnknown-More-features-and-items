using UnityEngine;

namespace UCContentPack.Behaviors
{
    // 原版 Update 从动画参考骨骼拷贝位置。洗澡绘制在它之后，下一轮 Update/物理前还原。
    [DefaultExecutionOrder(-10000)]
    internal sealed class BathPoseRestore : MonoBehaviour
    {
        private void Update() => BathPourDriver.RestoreDrawnPoses();
        private void FixedUpdate() => BathPourDriver.RestoreDrawnPoses();
    }

    internal sealed class BathArmPose
    {
        private const float RaiseSeconds = 0.32f;
        private const float LowerSeconds = 0.34f;
        private const float ForearmForwardDegrees = 180f;
        private const float ElbowBendDegrees = 85f;

        internal int Slot { get; }
        internal bool Finished => lowering && amount <= 0f;

        private readonly TransformState upperState = new();
        private readonly TransformState lowerState = new();
        private readonly TransformState handState = new();
        private readonly TransformState bottleState = new();
        private float amount;
        private float until;
        private bool lowering;
        private Item heldBottle;
        private Limb head;
        private SpriteRenderer headSprite;

        internal BathArmPose(int slot)
        {
            Slot = slot;
        }

        internal void Raise(float expiresAt)
        {
            until = expiresAt;
            lowering = false;
        }

        internal void Lower() => lowering = true;

        internal void Apply(Body target, float deltaTime)
        {
            if (Time.unscaledTime >= until)
            {
                Lower();
            }
            if (lowering)
            {
                amount = Mathf.MoveTowards(amount, 0f, deltaTime / LowerSeconds);
                if (Finished)
                {
                    return;
                }
            }

            if (target == null || target.slots == null || Slot < 0 || Slot >= target.slots.Length)
            {
                return;
            }

            var slot = target.slots[Slot];
            if (slot == null || !slot.isHand || !TryGetArm(target, slot.limb, out var upper, out var lower))
            {
                return;
            }

            Item bottle = target.GetItem(Slot);
            if (lowering)
            {
                if (bottle != heldBottle)
                {
                    bottle = null;
                }
            }
            else if (bottle == null || !bottle.TryGetComponent<WaterContainerItem>(out _))
            {
                Lower();
                return;
            }
            else
            {
                heldBottle = bottle;
                amount = Mathf.MoveTowards(amount, 1f, deltaTime / RaiseSeconds);
            }

            Limb hand = slot.limb;
            Vector2 shoulder = upper.transform.TransformPoint(upper.joint.anchor);
            Vector2 nativeElbowOnUpper = upper.transform.TransformPoint(lower.joint.connectedAnchor);
            Vector2 nativeElbowOnLower = lower.transform.TransformPoint(lower.joint.anchor);
            Vector2 nativeWristOnLower = lower.transform.TransformPoint(hand.joint.connectedAnchor);
            Vector2 nativeWristOnHand = hand.transform.TransformPoint(hand.joint.anchor);
            Vector2 downUpper = nativeElbowOnUpper - shoulder;
            Vector2 downLower = nativeWristOnLower - nativeElbowOnLower;
            float upperLength = downUpper.magnitude;
            float lowerLength = downLower.magnitude;
            if (upperLength < 0.05f || lowerLength < 0.05f)
            {
                return;
            }

            var currentHead = target.limbs[(int)Body.LimbNum.Head];
            if (head != currentHead)
            {
                head = currentHead;
                headSprite = head != null ? head.GetComponent<SpriteRenderer>() : null;
            }
            if (head == null)
            {
                return;
            }

            float facing = target.isRight ? 1f : -1f;
            float armUnit = Mathf.Min(upperLength, lowerLength);
            Vector2 headCenter = head.transform.position;
            float spriteTop = headSprite != null && headSprite.sprite != null
                ? headSprite.bounds.max.y
                : headCenter.y + armUnit * 0.65f;
            // 头顶位置以头部本体为准，长耳尖会把贴图上界拉高。
            float headTop = Mathf.Min(spriteTop, headCenter.y + armUnit * 0.74f);
            float upperTurn = ForwardTurn(downUpper, ForearmForwardDegrees - ElbowBendDegrees, facing);
            float lowerTurn = ForwardTurn(downLower, ForearmForwardDegrees, facing);
            Vector2 gripPosition = bottle != null ? bottle.transform.position : hand.transform.position;
            float gripAtTop = shoulder.y + Rotate(downUpper, upperTurn).y + lowerLength +
                Rotate(gripPosition - nativeWristOnHand, lowerTurn).y;
            float lift = Mathf.Clamp(headTop + armUnit * 0.07f - gripAtTop, 0f, armUnit * 0.36f);

            float blend = Mathf.SmoothStep(0f, 1f, amount);
            Vector2 drawnShoulder = shoulder + Vector2.up * (lift * blend);
            float upperAngle = upperTurn * blend;
            float lowerAngle = lowerTurn * blend;
            Vector2 elbow = drawnShoulder + Rotate(downUpper, upperAngle);
            Vector2 wrist = elbow + Rotate(downLower, lowerAngle);

            upperState.Capture(upper.transform);
            lowerState.Capture(lower.transform);
            handState.Capture(hand.transform);
            if (bottle != null)
            {
                bottleState.Capture(bottle.transform);
            }

            MoveSegment(upper.transform, shoulder, drawnShoulder, upperAngle);
            MoveSegment(lower.transform, nativeElbowOnLower, elbow, lowerAngle);
            MoveSegment(hand.transform, nativeWristOnHand, wrist, lowerAngle);

            // 原版把瓶子挂在手的物品槽上。位置跟手走，瓶身朝头部转横。
            if (bottle != null)
            {
                float upright = bottleState.WorldRotation.eulerAngles.z;
                float horizontal = facing * 90f;
                if (bottle.TryGetComponent<SpriteRenderer>(out var bottleSprite) && bottleSprite.sprite != null)
                {
                    Vector3 size = bottleSprite.sprite.bounds.size;
                    if (size.x > size.y * 1.1f)
                    {
                        horizontal -= 90f;
                    }
                }
                bottle.transform.rotation = Quaternion.Euler(0f, 0f, Mathf.LerpAngle(upright, horizontal, blend));
                bottleState.Record();
            }

            upperState.Record();
            lowerState.Record();
            handState.Record();
        }

        internal void Restore()
        {
            upperState.Restore();
            lowerState.Restore();
            handState.Restore();
            bottleState.Restore();
        }

        internal static bool TryGetArm(Body target, Limb hand, out Limb upper, out Limb lower)
        {
            upper = null;
            lower = null;
            var limbs = target.limbs;
            int front = (int)Body.LimbNum.ArmF;
            int back = (int)Body.LimbNum.ArmB;
            if (limbs == null || limbs.Length <= back + 2 || hand == null ||
                hand.dismembered || hand.joint == null)
            {
                return false;
            }

            int first = hand == limbs[front + 2] ? front : back;
            if (hand != limbs[first + 2])
            {
                return false;
            }
            upper = limbs[first];
            lower = limbs[first + 1];
            return upper != null && lower != null && !upper.dismembered && !lower.dismembered &&
                upper.joint != null && lower.joint != null;
        }

        private static float ForwardTurn(Vector2 nativeDirection, float targetAngle, float facing)
        {
            // 从垂下的手臂往面朝的一侧量角度。180° 始终从正面经过，左右转身时镜像。
            float nativeAngle = Mathf.Atan2(nativeDirection.x * facing, -nativeDirection.y) * Mathf.Rad2Deg;
            if (nativeAngle < -90f)
            {
                nativeAngle += 360f;
            }
            return (targetAngle - nativeAngle) * facing;
        }

        internal static Vector2 Rotate(Vector2 vector, float angle)
        {
            return Quaternion.Euler(0f, 0f, angle) * (Vector3)vector;
        }

        internal static void MoveSegment(Transform bone, Vector2 joint, Vector2 destination, float angle)
        {
            Vector3 native = bone.position;
            Vector2 moved = destination + Rotate((Vector2)native - joint, angle);
            bone.SetPositionAndRotation(new Vector3(moved.x, moved.y, native.z),
                Quaternion.Euler(0f, 0f, angle) * bone.rotation);
        }

        internal sealed class TransformState
        {
            internal Quaternion WorldRotation { get; private set; }

            private Transform target;
            private Transform parent;
            private Vector3 originalPosition;
            private Quaternion originalRotation;
            private Vector3 drawnPosition;
            private Quaternion drawnRotation;

            internal void Capture(Transform transform)
            {
                target = transform;
                parent = transform.parent;
                originalPosition = transform.localPosition;
                originalRotation = transform.localRotation;
                WorldRotation = transform.rotation;
            }

            internal void Record()
            {
                drawnPosition = target.localPosition;
                drawnRotation = target.localRotation;
            }

            internal void Restore()
            {
                if (target != null && target.parent == parent)
                {
                    if (target.localPosition == drawnPosition)
                    {
                        target.localPosition = originalPosition;
                    }
                    if (Quaternion.Angle(target.localRotation, drawnRotation) < 0.01f)
                    {
                        target.localRotation = originalRotation;
                    }
                }
                target = null;
            }
        }
    }
}
