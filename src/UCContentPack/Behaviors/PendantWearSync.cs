using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace UCContentPack.Behaviors
{
    internal static class PendantWearSync
    {
        private static Action<GameObject> publish;
        private static MethodInfo write;

        internal static void Install()
        {
            var inventory = MultiplayerApi.ResolveKrokMpType("Together.ItemSync");
            var move = MultiplayerApi.ResolveKrokMpType("Together.MoveCommit");
            var sync = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
            var registry = MultiplayerApi.ResolveKrokMpType("Together.NetObjectRegistry");
            if (inventory == null || move == null || sync == null || registry == null) return;
            write = AccessTools.Method(sync, "WriteObjectIntoPacket");
            var register = AccessTools.Method(registry, "SafeNewGO", new[] { typeof(GameObject) });
            if (register != null) publish = (Action<GameObject>)register.CreateDelegate(typeof(Action<GameObject>));

            var harmony = new Harmony(Plugin.Guid + ".pendant-wear");
            var forceWear = AccessTools.Method(inventory, "Body_ForceWearWearable", new[] { typeof(Body), typeof(Item) });
            if (forceWear != null)
                harmony.Patch(forceWear, postfix: new HarmonyMethod(typeof(PendantWearSync), nameof(AfterWear)));
            var describe = AccessTools.Method(move, "TryDescribe");
            if (describe != null && write != null)
                harmony.Patch(describe, prefix: new HarmonyMethod(typeof(PendantWearSync), nameof(PublishHostWear)));
        }

        internal static Limb ConfirmWornSeat(Body body, Item item)
        {
            if (body == null || body.limbs == null || item == null || item.id != HeartPendantItem.Id || item.transform.parent == null ||
                item.transform.parent.TryGetComponent<InventorySlot>(out _) ||
                !item.transform.parent.TryGetComponent<Limb>(out var current) || current.body != body)
                return null;

            var torso = body.LimbByName("UpTorso");
            if (torso == null || torso.dismembered) return null;
            var occupied = body.GetWearableBySlotID("neck", torso);
            if (occupied != null && occupied != item) return null;
            if (current != torso)
            {
                item.transform.SetParent(torso.transform, false);
                item.transform.localPosition = Vector3.zero;
                item.transform.localRotation = Quaternion.identity;
                item.transform.localScale = Vector3.one;
                if (item.TryGetComponent<SpriteRenderer>(out var renderer) && torso.TryGetComponent<SpriteRenderer>(out var anchor))
                    renderer.sortingOrder = anchor.sortingOrder + item.Stats.wearableVisualOffset;
            }
            if (item.rb != null) item.rb.simulated = false;
            return torso;
        }

        private static void AfterWear(Body __0, Item __1) => ConfirmWornSeat(__0, __1);

        private static bool PublishHostWear(Item __0, ref bool __result)
        {
            if (!NetSync.IsHost || PlayerCamera.main == null || ConfirmWornSeat(PlayerCamera.main.body, __0) == null)
                return true;
            publish?.Invoke(__0.gameObject);
            if (!NetSync.TryGetItemSync(__0, out var state)) return true;
            // 主机已经在正确槽位，直接发布结果，避免同一拖放动作再经 MoveCommit 回放一遍。
            write.Invoke(state, null);
            __result = false;
            return false;
        }

        [HarmonyPatch(typeof(PlayerCamera), "TryPerformUIActions")]
        private static class RadialWear
        {
            private static readonly Func<PlayerCamera, RaycastResult, bool> TryRadial =
                (Func<PlayerCamera, RaycastResult, bool>)AccessTools.Method(typeof(PlayerCamera), "TryPerformRadialAction")
                    .CreateDelegate(typeof(Func<PlayerCamera, RaycastResult, bool>));

            private static bool Prefix(PlayerCamera __instance, List<RaycastResult> __0, ref bool __result)
            {
                var item = __instance.dragItem;
                if (item == null || item.id != HeartPendantItem.Id) return true;
                foreach (var hit in __0)
                {
                    if (hit.gameObject != null && hit.gameObject.CompareTag("RadialCenter") && TryRadial(__instance, hit))
                    {
                        __result = true;
                        return false;
                    }
                }
                return true;
            }
        }
    }
}
