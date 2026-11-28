using System;
using System.Collections.Generic;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class StalactiteDrag
    {
        private const string RequestChannel = "uca_cone_drag_136";
        private const string ItemChannel = "uca_cone_drag_item_136";
        private const float Reach = 10f;
        private const float HoldLease = 2.5f;
        private static readonly int Targets = LayerMask.GetMask("Ground", "Descriptor");
        private static readonly int Items = LayerMask.GetMask("Item");
        private static readonly int Ground = LayerMask.GetMask("Ground");
        private static Action<GameObject> publish;
        private static readonly Dictionary<uint, RemoteHold> remoteHolds = new();
        private static Pending pending;
        private static int sequence;

        private sealed class Pending
        {
            internal PlayerCamera Camera;
            internal BuildingEntity Source;
            internal Vector2 Point;
            internal int Sequence;
            internal float Deadline;
            internal ushort ItemId;
            internal bool Requested;
            internal DraggedDropperAnchor Anchor;
        }

        private sealed class RemoteHold
        {
            internal int Sequence;
            internal DraggedDropperAnchor Anchor;
        }

        internal static void Install()
        {
            var registry = MultiplayerApi.ResolveKrokMpType("Together.NetObjectRegistry");
            var method = registry != null ? AccessTools.Method(registry, "SafeNewGO", new[] { typeof(GameObject) }) : null;
            if (method != null) publish = (Action<GameObject>)method.CreateDelegate(typeof(Action<GameObject>));
            NetSync.Register(RequestChannel, ReceiveRequest);
            MultiplayerApi.RegisterClientHandler(ItemChannel, ReceiveItem);
        }

        internal static bool Begin(PlayerCamera camera, Vector2 point)
        {
            if (Physics2D.OverlapPoint(point, Items) != null) return false;
            var source = FindSource(camera.body, point);
            if (source == null) return false;
            Cancel(camera);
            pending = new Pending { Camera = camera, Source = source, Point = point, Sequence = ++sequence };
            return true;
        }

        internal static void Continue(PlayerCamera camera, bool held, Vector2 mousePosition)
        {
            if (pending == null || pending.Camera != camera)
            {
                return;
            }
            if (!held || !camera.body.conscious)
            {
                Cancel(camera);
                return;
            }
            if (pending.Anchor != null)
            {
                if (camera.dragItem == null || camera.dragItem.gameObject != pending.Anchor.gameObject)
                    Cancel(camera);
                else if (pending.Requested && Time.unscaledTime >= pending.Deadline)
                {
                    SendHold("renew");
                    pending.Deadline = Time.unscaledTime + 0.75f;
                }
                return;
            }
            if (camera.dragItem != null || (pending.Requested && Time.unscaledTime >= pending.Deadline))
            {
                Cancel(camera);
                return;
            }
            if ((mousePosition - camera.clickPos).sqrMagnitude <= 100f)
            {
                return;
            }
            if (NetSync.IsClient)
            {
                if (!pending.Requested)
                {
                    pending.Requested = true;
                    pending.Deadline = Time.unscaledTime + 2f;
                    MultiplayerApi.SendToServer(RequestChannel, new JObject {
                        ["x"] = pending.Point.x, ["y"] = pending.Point.y, ["request"] = pending.Sequence
                    });
                }
                if (pending.ItemId != 0 && NetSync.TryGetNetworkItem(pending.ItemId, out var remoteItem))
                {
                    if (StartNativeDrag(camera, remoteItem)) pending.Deadline = Time.unscaledTime;
                }
                return;
            }

            var source = FindSource(camera.body, pending.Point);
            if (source != pending.Source || !StartNativeDrag(camera, DetachInReach(camera.body, source, pending.Point)))
                Cancel(camera);
        }

        internal static void Cancel(PlayerCamera camera)
        {
            if (pending?.Camera != camera) return;
            if (pending.Requested && NetSync.IsClient) SendHold("end");
            if (pending.Anchor != null) pending.Anchor.Release();
            pending = null;
        }

        private static void SendHold(string action) => MultiplayerApi.SendToServer(RequestChannel,
            new JObject { ["request"] = pending.Sequence, ["action"] = action });

        private static bool StartNativeDrag(PlayerCamera camera, Item item)
        {
            if (item == null || item.transform.parent != null || !item.TryGetComponent<SpriteRenderer>(out var renderer) || renderer.sprite == null)
            {
                return false;
            }
            pending.Anchor = DraggedDropperAnchor.Acquire(item, float.PositiveInfinity);
            camera.dragItem = item;
            if (camera.dragImage == null) return true;
            camera.dragImage.enabled = true;
            camera.dragImage.transform.localScale = Vector3.one * 1.75f;
            camera.dragImage.sprite = renderer.sprite;
            camera.dragImage.rectTransform.sizeDelta = PlayerCamera.ImageSizeDelta(renderer.sprite.texture, 5f, 128f);
            camera.PlayUISound(PlayerCamera.UISoundType.MiniClick);
            return true;
        }

        private static BuildingEntity FindSource(Body actor, Vector2 position)
        {
            if (actor == null || !actor.conscious || !(Vector2.Distance(actor.transform.position, position) < Reach))
            {
                return null;
            }
            foreach (var collider in Physics2D.OverlapPointAll(position, Targets))
            {
                var building = collider.GetComponentInParent<BuildingEntity>();
                if (building == null || building.health < 0.5f || StalactiteFeature.ResolveForBuilding(building) == null)
                {
                    continue;
                }
                var peg = building.GetComponent<WedgedStalactiteController>();
                var watcher = building.GetComponent<DroppedStalactitePickupWatcher>();
                if ((peg == null || !peg.IsWedged) && (watcher == null || !watcher.CanDetach))
                {
                    continue;
                }
                var obstruction = Physics2D.Linecast(actor.transform.position, position, Ground).collider;
                if (obstruction == null || obstruction.GetComponentInParent<BuildingEntity>() == building)
                {
                    return building;
                }
            }
            return null;
        }

        private static Item DetachInReach(Body actor, BuildingEntity building, Vector2 point)
        {
            if (building == null) return null;
            var item = building.TryGetComponent<WedgedStalactiteController>(out var peg)
                ? peg.Detach() : building.GetComponent<DroppedStalactitePickupWatcher>()?.ConvertToItem();
            if (item == null) return null;

            // The building's pivot can be embedded in the wall. Use the place the player actually grabbed.
            Physics2D.SyncTransforms();
            Vector2 actorPosition = actor.transform.position;
            var obstruction = Physics2D.Linecast(actorPosition, point, Ground);
            if (obstruction.collider != null) point = obstruction.point;
            point = Vector2.MoveTowards(point, actorPosition, 0.18f);
            Vector2 center = item.TryGetComponent<Collider2D>(out var collider) ? collider.bounds.center : item.transform.position;
            item.transform.position += (Vector3)(point - center);
            Physics2D.SyncTransforms();
            return item;
        }

        private static void ReceiveRequest(Body actor, JToken packet)
        {
            int request = packet.Value<int?>("request") ?? 0;
            if (request == 0 || !NetSync.TryGetId(actor, out uint recipient)) return;

            string action = packet.Value<string>("action");
            if (remoteHolds.TryGetValue(recipient, out var previous))
            {
                if (action == "renew" && previous.Sequence == request && previous.Anchor != null)
                {
                    previous.Anchor.Renew(HoldLease);
                    return;
                }
                if (action == null || previous.Sequence == request)
                {
                    if (previous.Anchor != null) previous.Anchor.Release();
                    remoteHolds.Remove(recipient);
                }
            }
            if (action != null) return;

            var point = new Vector2(packet.Value<float?>("x") ?? float.NaN, packet.Value<float?>("y") ?? float.NaN);
            var item = DetachInReach(actor, FindSource(actor, point), point);
            ushort itemId = 0;
            if (item != null)
            {
                var anchor = DraggedDropperAnchor.Acquire(item, HoldLease);
                publish?.Invoke(item.gameObject);
                if (NetSync.TryGetItemId(item, out itemId) && itemId != 0)
                    remoteHolds[recipient] = new RemoteHold { Sequence = request, Anchor = anchor };
                else
                    anchor.Release();
            }
            MultiplayerApi.SendToClient(recipient, ItemChannel, new JObject { ["request"] = request, ["item"] = itemId });
        }

        private static void ReceiveItem(JToken packet)
        {
            if (!NetSync.IsClient || pending == null || !(packet is JObject) || packet.Value<int?>("request") != pending.Sequence)
            {
                return;
            }
            pending.ItemId = packet.Value<ushort?>("item") ?? 0;
            if (pending.ItemId == 0) Cancel(pending.Camera);
        }

        [HarmonyPatch(typeof(PlayerCamera), "TryPickupFromWorld")]
        private static class WorldPickup
        {
            [HarmonyBefore("CasualtiesMP")]
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(PlayerCamera __instance)
            {
                var camera = Camera.main;
                return __instance.dragItem != null || camera == null || !Begin(__instance, camera.ScreenToWorldPoint(Input.mousePosition));
            }
        }

        [HarmonyPatch(typeof(PlayerCamera), "HandleWhileDragging")]
        private static class WhileDragging
        {
            private static void Prefix(PlayerCamera __instance) =>
                Continue(__instance, Input.GetKey(KeyBinds.GetBind("iteminteract")), Input.mousePosition);
        }

        [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
        private static class Release
        {
            private static void Postfix(PlayerCamera __instance) => Cancel(__instance);
        }
    }

    internal sealed class DraggedDropperAnchor : MonoBehaviour
    {
        private Rigidbody2D body;
        private RigidbodyConstraints2D constraints;
        private float deadline;

        internal static DraggedDropperAnchor Acquire(Item item, float duration)
        {
            var anchor = item.gameObject.AddComponent<DraggedDropperAnchor>();
            anchor.body = item.GetComponent<Rigidbody2D>();
            if (anchor.body != null)
            {
                anchor.constraints = anchor.body.constraints;
                anchor.body.velocity = Vector2.zero;
                anchor.body.angularVelocity = 0f;
                anchor.body.constraints = RigidbodyConstraints2D.FreezeAll;
            }
            anchor.Renew(duration);
            return anchor;
        }

        internal void Renew(float duration) => deadline = Time.unscaledTime + duration;

        private void Update()
        {
            if (transform.parent != null || Time.unscaledTime >= deadline) Release();
        }

        internal void Release()
        {
            if (body != null && body.constraints == RigidbodyConstraints2D.FreezeAll) body.constraints = constraints;
            body = null;
            Destroy(this);
        }

        private void OnDisable()
        {
            if (body != null && body.constraints == RigidbodyConstraints2D.FreezeAll) body.constraints = constraints;
        }
    }
}
