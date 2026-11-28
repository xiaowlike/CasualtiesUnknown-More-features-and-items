using System.Reflection;
using CUCoreLib.Networking;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    // 客机仍与本地角色进行实体碰撞。物体自身的位置和转角只取房主的同步轨迹。
    internal sealed class StalactiteReplicaMotion : MonoBehaviour
    {
        private static MethodInfo glidePose;
        private static FieldInfo scaleField;
        private static PropertyInfo scaleValue;
        private readonly object[] pose = new object[2];
        private Rigidbody2D body;
        private RigidbodyType2D originalType;
        private Vector2 target;
        private float angle;
        private bool controlled;

        internal static void Install()
        {
            var sync = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
            if (sync == null) return;
            glidePose = AccessTools.Method(sync, "GlidePose");
            scaleField = AccessTools.Field(sync, "_scale");
            scaleValue = scaleField != null ? AccessTools.Property(scaleField.FieldType, "Value") : null;
            var apply = AccessTools.Method(sync, "ApplyTransform");
            if (apply == null || glidePose == null) return;

            var harmony = new Harmony(Plugin.Guid + ".cone-replica");
            harmony.Patch(apply, prefix: new HarmonyMethod(typeof(StalactiteReplicaMotion), nameof(ApplyReplicaPose)));
            var optimizer = MultiplayerApi.ResolveKrokMpType("Together.BuildingEntity_Update_MultiplayerPatch");
            var optimize = optimizer != null ? AccessTools.Method(optimizer, "BuildingOptimization") : null;
            if (optimize != null)
                harmony.Patch(optimize, prefix: new HarmonyMethod(typeof(StalactiteReplicaMotion), nameof(AllowOptimization)));
        }

        internal static bool IsLooseCone(GameObject go)
        {
            if (go == null) return false;
            if (go.TryGetComponent<Item>(out var item))
                return item.transform.parent == null && StalactiteFeature.TryGetByItemId(item.id, out _);
            return go.TryGetComponent<BuildingEntity>(out var building) &&
                StalactiteFeature.ResolveForBuilding(building) != null && !go.TryGetComponent<WedgedStalactiteController>(out _);
        }

        private static bool ApplyReplicaPose(object __instance, GameObject ___go)
        {
            if (!NetSync.IsClient || !IsLooseCone(___go) || !___go.TryGetComponent<Rigidbody2D>(out var rb))
                return true;
            var motion = ___go.GetComponent<StalactiteReplicaMotion>() ?? ___go.AddComponent<StalactiteReplicaMotion>();
            bool snap = (bool)glidePose.Invoke(__instance, motion.pose);
            if (scaleValue?.GetValue(scaleField.GetValue(__instance)) is Vector2 scale &&
                Mathf.Abs(scale.x) > .001f && Mathf.Abs(scale.y) > .001f)
            {
                var current = ___go.transform.localScale;
                if (current.x != scale.x || current.y != scale.y)
                    ___go.transform.localScale = new Vector3(scale.x, scale.y, current.z);
            }
            motion.SetPose(rb, (Vector2)motion.pose[0], (float)motion.pose[1], snap);
            return false;
        }

        private static bool AllowOptimization(Rigidbody2D __0) => !NetSync.IsClient || __0 == null ||
            !__0.TryGetComponent<StalactiteReplicaMotion>(out var motion) || !motion.controlled;

        internal void SetPose(Rigidbody2D rb, Vector2 position, float rotation, bool snap)
        {
            if (!controlled)
            {
                body = rb;
                originalType = rb.bodyType;
                controlled = true;
            }
            if (rb.bodyType != RigidbodyType2D.Kinematic) rb.bodyType = RigidbodyType2D.Kinematic;
            target = position;
            angle = rotation;
            if (snap || !rb.simulated || (target - rb.position).sqrMagnitude > 16f)
            {
                rb.position = target;
                rb.rotation = angle;
            }
        }

        private void FixedUpdate()
        {
            if (!controlled || body == null) return;
            if (!NetSync.IsClient || !IsLooseCone(gameObject))
            {
                Release();
                return;
            }
            if (!body.simulated) return;
            if ((target - body.position).sqrMagnitude > .025f * .025f) body.MovePosition(target);
            if (Mathf.Abs(Mathf.DeltaAngle(body.rotation, angle)) > .6f) body.MoveRotation(angle);
        }

        private void Release()
        {
            if (!controlled) return;
            controlled = false;
            if (body != null && body.bodyType == RigidbodyType2D.Kinematic) body.bodyType = originalType;
        }

        private void OnDisable() => Release();
    }
}
