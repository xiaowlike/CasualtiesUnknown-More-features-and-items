using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UCContentPack.Behaviors
{
    internal sealed class BoomerangFlightSync : MonoBehaviour
    {
        private const string RequestChannel = "uca_projectile_throw_v139";
        private const string FlightChannel = "uca_projectile_flight_v139";
        private const float HandSyncWindow = 0.75f;
        private const float RequestTimeout = 4f;
        private const float PoseInterval = 1f / 30f;
        private const float CorrectionTime = 0.025f;
        private const float MaxSampleAge = 0.07f;
        private const float FlightTimeout = 5f;
        private const float PreviewWindow = 0.5f;
        private const float MaxPoseLead = 0.22f;
        private const float MaxOriginError = 1.35f;
        private static readonly List<RaycastHit2D> previewWalls = new List<RaycastHit2D>();

        private static BoomerangFlightSync instance;
        private static Action<Item> detachHeld;
        private static Action<Body, Item, int> seatHeld;
        private static Action<Body> recordInventory;
        private static Action<GameObject> publishItem;

        private readonly Dictionary<Body, ThrowRequest> hostRequests = new Dictionary<Body, ThrowRequest>();
        private readonly Dictionary<Body, int> hostSequences = new Dictionary<Body, int>();
        private readonly List<Body> processed = new List<Body>();
        private readonly Dictionary<int, ReplicaFlight> replicas = new Dictionary<int, ReplicaFlight>();
        private readonly List<int> finished = new List<int>();
        private readonly HashSet<object> controlledSync = new HashSet<object>();
        private ThrowRequest pending;
        private int sequence = new System.Random().Next(1, 1 << 29);

        internal static void Install()
        {
            var sync = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
            if (sync == null) return;

            var held = MultiplayerApi.ResolveKrokMpType("Together.HeldSeat");
            detachHeld = Bind<Action<Item>>(held, "Detach");
            seatHeld = Bind<Action<Body, Item, int>>(held, "Seat");
            recordInventory = Bind<Action<Body>>(MultiplayerApi.ResolveKrokMpType("Together.ItemSync"), "RecordAndApplyInvState");
            publishItem = Bind<Action<GameObject>>(MultiplayerApi.ResolveKrokMpType("Together.NetObjectRegistry"), "SafeNewGO");

            // These two replica operations can replay an old hand or pose while a flight is already acknowledged.
            var patch = new Harmony(Plugin.Guid + ".boomerang-flight");
            var guard = new HarmonyMethod(typeof(BoomerangFlightSync), nameof(AllowNativeItemUpdate));
            foreach (string method in new[] { "UpdateItemContainer", "UpdateTransform" })
            {
                var target = AccessTools.Method(sync, method);
                if (target != null) patch.Patch(target, prefix: guard);
            }
            var stockThrow = MultiplayerApi.ResolveKrokMpType("Together.Body_ThrowItem_MultiplayerPatch");
            var stockRequest = stockThrow != null ? AccessTools.Method(stockThrow, "Prefix") : null;
            if (stockRequest != null)
                patch.Patch(stockRequest, prefix: new HarmonyMethod(typeof(BoomerangFlightSync), nameof(AllowStockThrowRequest)));

            instance = Plugin.Instance.gameObject.AddComponent<BoomerangFlightSync>();
            NetSync.Register(RequestChannel, instance.ReceiveRequest);
            MultiplayerApi.RegisterClientHandler(FlightChannel, instance.ReceiveFlight);
        }

        private static T Bind<T>(Type type, string method) where T : Delegate
        {
            MethodInfo target = type != null ? AccessTools.Method(type, method) : null;
            return target?.CreateDelegate(typeof(T)) as T;
        }

        private static bool AllowNativeItemUpdate(object __instance) =>
            instance == null || !NetSync.IsClient || !instance.controlledSync.Contains(__instance);

        // Harmony still runs Together's void prefix after Body.ThrowItem is skipped.
        private static bool AllowStockThrowRequest(Body __0)
        {
            if (!NetSync.IsClient || __0 == null) return true;
            var item = TetherHandRelease.HandItem(__0, __0.handSlot);
            return !RaisedThrowPose.Supports(item);
        }

        internal static void RequestThrow(Body body, Item item, float power)
        {
            if (instance == null || PlayerCamera.main == null || PlayerCamera.main.body != body ||
                !body.conscious || item.condition <= 0f || instance.pending != null) return;
            if (NetSync.TryGetItemSync(item, out var sync) && instance.controlledSync.Contains(sync)) return;

            var camera = Camera.main;
            bool ballistic = RaisedThrowPose.IsDropper(item);
            Vector2 cursor = !ballistic && camera != null ? camera.ScreenToWorldPoint(Input.mousePosition) : body.targetLookPos;
            Vector2 origin = RaisedThrowPose.Grip(body, item, body.handSlot);
            Vector2 direction = AimAt(origin, cursor, body.isRight);
            float spin = ballistic ? 0f : body.isRight ? -900f : 900f;
            Vector2 velocity = ballistic ? PreviewThrowVelocity(body, item, direction, power) : direction * BoomerangItem.OutwardSpeed(item.id);
            instance.pending = new ThrowRequest
            {
                Body = body, Item = item, Slot = body.handSlot, Sequence = ++instance.sequence,
                Origin = origin, Aim = direction, Power = Mathf.Clamp01(power), Deadline = Time.unscaledTime + HandSyncWindow,
                Preview = LaunchPreview.Create(item, origin, velocity, spin, ballistic),
            };
            instance.SendPending();
            body.attackRot -= body.isRight ? 20f : -20f;
            body.armsAnimator?.Play("ArmsSwing", -1, 0f);
            Sound.Play("BSSwing" + UnityEngine.Random.Range(1, 5), body.transform.position);
        }

        internal static Vector2 AimAt(Vector2 origin, Vector2 cursor, bool facingRight)
        {
            Vector2 aim = cursor - origin;
            return ValidDirection(aim) ? aim.normalized : facingRight ? Vector2.right : Vector2.left;
        }

        private static Vector2 PreviewThrowVelocity(Body body, Item item, Vector2 aim, float power) =>
            ThrowableStalactiteItem.BoostLaunch(ThrowVelocityInDirection(body, item, aim, power), power);

        internal static Vector2 ThrowVelocityInDirection(Body body, Item item, Vector2 aim, float power)
        {
            Vector3 previous = body.targetLookPos;
            try
            {
                body.targetLookPos = item.transform.position + (Vector3)aim * 12f;
                return body.ThrowVelocity(item, Mathf.Clamp01(power));
            }
            finally { body.targetLookPos = previous; }
        }

        private void ClearPending()
        {
            pending?.Preview?.Dispose();
            pending = null;
        }

        private void SendPending()
        {
            var request = pending;
            if (request == null) return;
            if (Time.unscaledTime >= request.Deadline || request.Body == null || request.Item == null)
            {
                ClearPending();
                return;
            }
            if (request.Id != 0) return;
            if (TetherHandRelease.HandItem(request.Body, request.Slot) != request.Item)
            {
                ClearPending();
                return;
            }
            if (NetSync.TryGetItemId(request.Item, out ushort id) &&
                MultiplayerApi.SendToServer(RequestChannel, new JObject
                {
                    ["id"] = id, ["seq"] = request.Sequence, ["slot"] = request.Slot,
                    ["x"] = request.Aim.x, ["y"] = request.Aim.y, ["power"] = request.Power,
                    ["ox"] = request.Origin.x, ["oy"] = request.Origin.y,
                }))
            {
                request.Id = id;
                request.SentAt = Time.unscaledTime;
                request.Deadline = Time.unscaledTime + RequestTimeout;
            }
        }

        private void ReceiveRequest(Body body, JToken packet)
        {
            ushort id = packet.Value<ushort?>("id") ?? 0;
            int number = packet.Value<int?>("seq") ?? 0;
            int slot = packet.Value<int?>("slot") ?? -1;
            Vector2 aim = ReadPosition(packet);
            var origin = new Vector2(packet.Value<float?>("ox") ?? float.NaN, packet.Value<float?>("oy") ?? float.NaN);
            float power = packet.Value<float?>("power") ?? float.NaN;
            if (id == 0 || number <= 0 || !ValidDirection(aim) || !Finite(origin.sqrMagnitude) || !Finite(power) ||
                body.slots == null || slot < 0 || slot >= body.slots.Length || body.slots[slot]?.isHand != true ||
                !NetSync.TryGetId(body, out uint player) ||
                (hostSequences.TryGetValue(body, out int last) && last == number)) return;

            hostSequences[body] = number;
            var request = new ThrowRequest
            {
                Body = body, Id = id, Player = player, Sequence = number, Slot = slot,
                Origin = origin, Aim = aim.normalized, Power = Mathf.Clamp01(power), Deadline = Time.unscaledTime + HandSyncWindow,
            };
            if (hostRequests.TryGetValue(body, out var previous)) Reject(previous);
            if (!TryHandle(request)) hostRequests[body] = request;
            else hostRequests.Remove(body);
        }

        private static bool TryHandle(ThrowRequest request)
        {
            var body = request.Body;
            if (body == null || !body.conscious || WorldGeneration.world == null || !WorldGeneration.world.worldExists ||
                Time.unscaledTime >= request.Deadline)
            {
                Reject(request);
                return true;
            }
            // The requested item must actually be in the sender's hand. Let a preceding inventory move arrive first.
            if (!NetSync.TryGetNetworkItem(request.Id, out Item item) ||
                !RaisedThrowPose.Supports(item) ||
                HeldSlot(body, item, request.Slot, handsOnly: true) < 0) return false;

            if (LaunchFromHand(body, item, request.Slot, request.Aim, request.Power, request.Origin))
            {
                var flight = new HostFlight(request.Player, request.Id, request.Sequence);
                if (item.TryGetComponent<BoomerangItem>(out var boomerang)) boomerang.TrackFlightForClient(flight);
                else if (item.TryGetComponent<ThrowableStalactiteItem>(out var dropper)) dropper.TrackFlightForClient(flight);
                publishItem?.Invoke(item.gameObject);
            }
            else
                Reject(request);
            return true;
        }

        internal static bool LaunchFromHand(Body body, Item item, int preferredSlot, Vector2 aim, float power, Vector2? requestedOrigin = null)
        {
            int slot = HeldSlot(body, item, preferredSlot, handsOnly: true);
            if (slot < 0 || !body.conscious || item.condition <= 0f || !ValidDirection(aim) || !RaisedThrowPose.Supports(item))
                return false;
            item.TryGetComponent<BoomerangItem>(out var boomerang);
            if (boomerang != null && boomerang.IsFlying) return false;

            int oldSlot = body.handSlot;
            Vector3 oldAim = body.targetLookPos;
            Vector2 origin = RaisedThrowPose.Grip(body, item, slot);
            if (requestedOrigin.HasValue) origin = SelectOrigin(origin, requestedOrigin.Value);
            var pose = item.GetComponent<RaisedThrowPose>() ?? item.gameObject.AddComponent<RaisedThrowPose>();
            Vector2? oldOrigin = pose.LaunchOrigin;
            Vector2? oldVelocity = pose.LaunchVelocity;
            try
            {
                body.handSlot = slot;
                pose.LaunchOrigin = origin;
                pose.LaunchVelocity = ThrowVelocityInDirection(body, item, aim, power);
                body.targetLookPos = new Vector3(origin.x, origin.y, item.transform.position.z) + (Vector3)aim * 12f;
                if (boomerang != null) boomerang.ThrowWithDirection(body, power, aim);
                else body.ThrowItem(power);
            }
            finally
            {
                pose.LaunchOrigin = oldOrigin;
                pose.LaunchVelocity = oldVelocity;
                body.handSlot = oldSlot;
                body.targetLookPos = oldAim;
            }
            return boomerang != null ? boomerang.IsFlying : item.transform.parent == null && item.rb != null && item.rb.simulated;
        }

        internal static Vector2 SelectOrigin(Vector2 host, Vector2 requested)
        {
            Vector2 delta = requested - host;
            float distance = delta.magnitude;
            if (!Finite(distance) || distance > MaxOriginError) return host;
            if (distance < 0.001f) return requested;
            return BoomerangItem.ClearFlightDistance(host, delta / distance, distance, previewWalls) >= distance - 0.001f
                ? requested : host;
        }

        internal static int HeldSlot(Body body, Item item, int preferredSlot = -1, bool handsOnly = false)
        {
            if (body == null || item == null || body.slots == null) return -1;
            if (Matches(preferredSlot)) return preferredSlot;
            for (int slot = 0; slot < body.slots.Length; slot++)
                if (Matches(slot)) return slot;
            return -1;

            bool Matches(int slot) => slot >= 0 && slot < body.slots.Length && body.slots[slot] != null &&
                (!handsOnly || body.slots[slot].isHand) && item.transform.parent == body.slots[slot].transform &&
                body.GetItem(slot) == item;
        }

        private static void Reject(ThrowRequest request) =>
            MultiplayerApi.SendToClient(request.Player, FlightChannel, new JObject
            {
                ["op"] = "reject", ["id"] = request.Id, ["seq"] = request.Sequence,
            });

        private void ReceiveFlight(JToken packet)
        {
            if (!NetSync.IsClient || !(packet is JObject)) return;
            int number = packet.Value<int?>("seq") ?? 0;
            ushort id = packet.Value<ushort?>("id") ?? 0;
            string operation = packet.Value<string>("op");
            if (operation == "reject")
            {
                if (pending?.Sequence == number && pending.Id == id) ClearPending();
                return;
            }

            int frame = packet.Value<int?>("frame") ?? -1;
            Vector2 pos = ReadPosition(packet);
            float angle = packet.Value<float?>("angle") ?? float.NaN;
            var velocity = new Vector2(packet.Value<float?>("vx") ?? 0f, packet.Value<float?>("vy") ?? 0f);
            float spin = packet.Value<float?>("spin") ?? 0f;
            if (frame < 0 || !Finite(pos.x) || !Finite(pos.y) || !Finite(angle) ||
                !Finite(velocity.sqrMagnitude) || !Finite(spin)) return;

            if (operation == "start" && pending?.Sequence == number && pending.Id == id)
            {
                var request = pending;
                request.Preview?.Step(Time.unscaledTime);
                Vector2? shownAt = request.Preview?.Position;
                float shownAngle = request.Preview?.Angle ?? angle;
                float lead = Mathf.Clamp((Time.unscaledTime - request.SentAt) * 0.5f, 0f, MaxPoseLead);
                ClearPending();
                Item item = NetSync.TryGetNetworkItem(id, out var replica) ? replica : request.Item;
                if (item == null || request.Body == null || !RaisedThrowPose.Supports(item)) return;
                NetSync.TryGetItemSync(item, out var sync);
                if (sync != null) controlledSync.Add(sync);
                replicas[number] = new ReplicaFlight(id, request.Body, item, sync, pos, angle, frame,
                    request.Aim, lead, shownAt, shownAngle, velocity, spin, RaisedThrowPose.IsDropper(item));
                return;
            }
            if (!replicas.TryGetValue(number, out var flight) || flight.Id != id) return;
            if (operation == "pose" || operation == "end")
                flight.AcceptPose(frame, pos, angle, operation == "end", packet.Value<int?>("slot") ?? -1,
                    packet.Value<bool?>("out") == true, velocity, spin);
        }

        private void LateUpdate()
        {
            if (NetSync.IsHost)
            {
                foreach (var pair in hostRequests)
                    if (TryHandle(pair.Value)) processed.Add(pair.Key);
                foreach (var body in processed) hostRequests.Remove(body);
                processed.Clear();
            }
            else
            {
                hostRequests.Clear();
                hostSequences.Clear();
            }

            if (NetSync.IsClient)
            {
                SendPending();
                pending?.Preview?.Step(Time.unscaledTime);
            }
            else ClearPending();

            foreach (var pair in replicas)
            {
                var flight = pair.Value;
                if (NetSync.IsClient && flight.Render()) continue;
                flight.Restore(allowReseat: NetSync.IsClient);
                if (flight.NativeSync != null) controlledSync.Remove(flight.NativeSync);
                finished.Add(pair.Key);
            }
            foreach (int number in finished) replicas.Remove(number);
            finished.Clear();
        }

        private static Vector2 ReadPosition(JToken packet) =>
            new Vector2(packet.Value<float?>("x") ?? float.NaN, packet.Value<float?>("y") ?? float.NaN);

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static Vector3 WorldScale(Item item)
        {
            if (ItemRegistry.TryGetCustomInfo(item, out var info) && Finite(info.SpriteScale) && info.SpriteScale > 0f)
                return Vector3.one * info.SpriteScale;
            return Vector3.one;
        }

        private static bool ValidDirection(Vector2 value) =>
            Finite(value.x) && Finite(value.y) && Finite(value.sqrMagnitude) && value.sqrMagnitude > 0.0001f;

        internal static Vector2 BallisticPosition(Vector2 start, Vector2 velocity, float seconds)
        {
            Vector2 step = velocity * seconds + Physics2D.gravity * (0.5f * seconds * seconds);
            float distance = step.magnitude;
            if (distance < 0.001f) return start;
            Vector2 direction = step / distance;
            return start + direction * BoomerangItem.ClearFlightDistance(start, direction, distance, previewWalls);
        }

        private sealed class ThrowRequest
        {
            internal Body Body;
            internal Item Item;
            internal ushort Id;
            internal uint Player;
            internal int Sequence, Slot;
            internal Vector2 Aim, Origin;
            internal float Power, Deadline, SentAt;
            internal LaunchPreview Preview;
        }

        // The preview has only renderers. Inventory, durability and collisions still belong to the host.
        private sealed class LaunchPreview : IDisposable
        {
            private readonly SpriteRenderer heldSprite;
            private readonly bool heldWasHidden;
            private readonly Light2D heldLight;
            private readonly bool heldLightWasEnabled;
            private readonly Transform visual;
            private readonly Vector2 origin, direction;
            private readonly Vector2 velocity;
            private readonly bool ballistic;
            private readonly float speed, spin, startedAt, initialAngle, clearDistance;

            internal Vector2 Position => visual.position;
            internal float Angle => visual.eulerAngles.z;

            internal static LaunchPreview Create(Item item, Vector2 origin, Vector2 velocity, float spin, bool ballistic)
            {
                var sprite = item.GetComponent<SpriteRenderer>();
                return sprite != null && sprite.sprite != null ? new LaunchPreview(item, sprite, origin, velocity, spin, ballistic) : null;
            }

            private LaunchPreview(Item item, SpriteRenderer sprite, Vector2 origin, Vector2 velocity, float spin, bool ballistic)
            {
                heldSprite = sprite;
                heldWasHidden = sprite.forceRenderingOff;
                this.velocity = velocity;
                this.ballistic = ballistic;
                direction = velocity.normalized;
                bool hasTipDirection = ballistic && velocity.sqrMagnitude > 0.25f;
                this.origin = ballistic ? DropperThrowTrajectory.ReleasePosition(origin, velocity) : origin;
                this.spin = spin;
                speed = velocity.magnitude;
                initialAngle = hasTipDirection ? Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg + 90f : item.transform.eulerAngles.z;
                startedAt = Time.unscaledTime;
                if (!ballistic) clearDistance = BoomerangItem.ClearFlightDistance(origin, direction, speed * PreviewWindow, previewWalls);

                visual = new GameObject("Projectile launch preview").transform;
                visual.localScale = WorldScale(item);
                var actor = visual.gameObject.AddComponent<SpriteRenderer>();
                actor.sprite = sprite.sprite;
                actor.color = sprite.color;
                actor.flipX = sprite.flipX;
                actor.flipY = sprite.flipY;
                actor.sharedMaterial = sprite.sharedMaterial;
                actor.sortingLayerID = sprite.sortingLayerID;
                actor.sortingOrder = sprite.sortingOrder;
                heldSprite.forceRenderingOff = true;
                heldLight = item.transform.Find("Pika Boomerang Glow")?.GetComponent<Light2D>();
                if (heldLight != null)
                {
                    heldLightWasEnabled = heldLight.enabled;
                    Instantiate(heldLight.gameObject, visual, false);
                    heldLight.enabled = false;
                }
                Step(startedAt);
            }

            internal void Step(float now)
            {
                float elapsed = Mathf.Clamp(now - startedAt, 0f, PreviewWindow);
                Vector2 pos = ballistic ? BallisticPosition(origin, velocity, elapsed)
                    : origin + direction * Mathf.Min(clearDistance, speed * elapsed);
                visual.SetPositionAndRotation(pos, Quaternion.Euler(0f, 0f, initialAngle + spin * elapsed));
            }

            public void Dispose()
            {
                if (heldSprite != null) heldSprite.forceRenderingOff = heldWasHidden;
                if (heldLight != null) heldLight.enabled = heldLightWasEnabled;
                if (visual != null)
                {
                    visual.gameObject.SetActive(false);
                    Destroy(visual.gameObject);
                }
            }
        }

        internal sealed class HostFlight
        {
            private readonly uint player;
            private readonly ushort itemId;
            private readonly int sequence;
            private int frame;
            private float nextPose;
            private Vector2 position;
            private float angle;

            internal HostFlight(uint player, ushort itemId, int sequence)
            {
                this.player = player;
                this.itemId = itemId;
                this.sequence = sequence;
            }

            internal void Start(Item item, Vector2 velocity, float spin)
            {
                ReadPose(item);
                Send("start", reliable: true, outgoing: true, velocity: velocity, spin: spin);
            }

            internal void Tick(Item item, bool outgoing, Vector2 velocity, float spin, bool turned)
            {
                if (!turned && Time.unscaledTime < nextPose) return;
                nextPose = Time.unscaledTime + PoseInterval;
                ReadPose(item);
                Send("pose", reliable: turned, outgoing: outgoing, velocity: velocity, spin: spin);
            }

            internal void End(Body owner, Item item)
            {
                ReadPose(item);
                Send("end", reliable: true, slot: HeldSlot(owner, item));
            }

            private void ReadPose(Item item)
            {
                if (item == null) return;
                position = item.rb != null ? item.rb.position : (Vector2)item.transform.position;
                angle = item.rb != null ? item.rb.rotation : item.transform.eulerAngles.z;
            }

            private void Send(string op, bool reliable, int slot = -1, bool outgoing = false,
                Vector2 velocity = default, float spin = 0f) =>
                MultiplayerApi.SendToClient(player, FlightChannel, new JObject
                {
                    ["op"] = op, ["id"] = itemId, ["seq"] = sequence, ["frame"] = frame++,
                    ["x"] = position.x, ["y"] = position.y, ["angle"] = angle, ["slot"] = slot, ["out"] = outgoing,
                    ["vx"] = velocity.x, ["vy"] = velocity.y, ["spin"] = spin,
                }, reliable);
        }

        internal sealed class ReplicaFlight
        {
            internal readonly ushort Id;
            internal readonly object NativeSync;
            private readonly Body owner;
            private readonly Item item;
            private readonly RigidbodyType2D originalBodyType;
            private readonly Collider2D[] colliders;
            private readonly bool[] originalColliderState;
            private readonly int startedOnFrame;
            private readonly Vector2 aim;
            private readonly float poseLead;
            private readonly Vector3 worldScale;
            private readonly bool ballistic;
            private Vector2 from, to;
            private float fromAngle, toAngle, receivedAt;
            private float sampleSpacing = PoseInterval;
            private float correctionDuration;
            private Vector2 direction;
            private float speed, spin, travelLimit, progressAlreadyShown;
            private int latestFrame, returnSlot = -1;
            private bool ended;

            internal ReplicaFlight(ushort id, Body owner, Item item, object sync, Vector2 start, float angle, int frame,
                Vector2 aim, float lead, Vector2? displayedPosition, float displayedAngle, Vector2 velocity, float spin, bool ballistic)
            {
                Id = id;
                this.owner = owner;
                this.item = item;
                this.aim = aim;
                this.ballistic = ballistic;
                poseLead = lead;
                worldScale = WorldScale(item);
                NativeSync = sync;
                startedOnFrame = Time.frameCount;
                Detach();
                originalBodyType = item.rb != null ? item.rb.bodyType : RigidbodyType2D.Dynamic;
                colliders = item.GetComponentsInChildren<Collider2D>(true);
                originalColliderState = new bool[colliders.Length];
                for (int i = 0; i < colliders.Length; i++)
                {
                    originalColliderState[i] = colliders[i].enabled;
                    colliders[i].enabled = false;
                }
                var sprite = item.GetComponent<SpriteRenderer>();
                if (sprite != null) sprite.enabled = true;
                from = displayedPosition ?? start;
                fromAngle = displayedPosition.HasValue ? displayedAngle : angle;
                latestFrame = frame;
                SetSample(start, angle, true, velocity, spin);
                SetPose(from, fromAngle);
            }

            private void Detach()
            {
                if (item.transform.parent == null) return;
                detachHeld?.Invoke(item);
                if (item.transform.parent != null) item.transform.SetParent(null, true);
                recordInventory?.Invoke(owner);
            }

            internal void AcceptPose(int frame, Vector2 position, float angle, bool end, int slot,
                bool outgoing, Vector2 velocity, float spin)
            {
                if (ended || frame <= latestFrame || item == null) return;
                float gap = Mathf.Clamp(Time.unscaledTime - receivedAt, 0f, 0.18f);
                sampleSpacing = Mathf.Lerp(sampleSpacing, gap, 0.35f);
                latestFrame = frame;
                from = item.transform.position;
                fromAngle = item.transform.eulerAngles.z;
                ended = end;
                returnSlot = slot;
                SetSample(position, angle, outgoing && !end, end ? Vector2.zero : velocity, end ? 0f : spin);
            }

            private void SetSample(Vector2 position, float angle, bool outgoing, Vector2 velocity, float angularSpeed)
            {
                to = position;
                toAngle = angle;
                receivedAt = Time.unscaledTime;
                correctionDuration = ballistic ? (ended ? 0.065f : Mathf.Clamp(sampleSpacing, 0.065f, 0.1f))
                    : Mathf.Clamp(sampleSpacing * 0.8f, CorrectionTime, 0.075f);
                spin = angularSpeed;
                speed = velocity.magnitude;
                direction = speed > 0.001f ? velocity / speed : aim;
                if (ballistic) return;
                travelLimit = BoomerangItem.ClearFlightDistance(position, direction,
                    speed * (poseLead + MaxSampleAge), previewWalls);
                if (!outgoing && travelLimit > 0f)
                {
                    Vector2 end = position + direction * travelLimit;
                    travelLimit = Vector2.Distance(position, BoomerangItem.LimitReturnPreview(owner, position, end));
                }
                // A late outward sample should not pull the preview backward.
                progressAlreadyShown = outgoing ? Mathf.Max(0f, Vector2.Dot(from - position, direction)) : 0f;
            }

            private Vector2 ProjectPosition(float age)
            {
                float horizon = poseLead + Mathf.Clamp(age, 0f, MaxSampleAge);
                if (ballistic) return ended ? to : BallisticPosition(to, direction * speed, Mathf.Min(horizon, 0.18f));
                float travel = Mathf.Min(travelLimit, speed * horizon);
                return to + direction * Mathf.Max(travel, progressAlreadyShown);
            }

            internal bool Render()
            {
                if (item == null || owner == null || Time.unscaledTime - receivedAt >= FlightTimeout ||
                    (ended && (ballistic ? Time.unscaledTime - receivedAt >= 0.085f : Time.frameCount > startedOnFrame))) return false;
                Detach();
                float age = Time.unscaledTime - receivedAt;
                float fraction = Mathf.Clamp01(age / correctionDuration);
                float angle = toAngle + spin * (poseLead + Mathf.Clamp(age, 0f, MaxSampleAge));
                SetPose(Vector2.Lerp(from, ProjectPosition(age), fraction), Mathf.LerpAngle(fromAngle, angle, fraction));
                return true;
            }

            private void SetPose(Vector2 pos, float angle)
            {
                // Together's detach resets the transform scale and bypasses CUCoreLib's normal drop hook.
                item.transform.localScale = worldScale;
                if (item.rb != null)
                {
                    item.rb.simulated = false;
                    item.rb.bodyType = RigidbodyType2D.Kinematic;
                    item.rb.position = pos;
                    item.rb.rotation = angle;
                }
                item.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, 0, angle));
            }

            internal void Restore(bool allowReseat)
            {
                if (item == null) return;
                if (ended && item.transform.parent == null) SetPose(to, toAngle);
                for (int i = 0; i < colliders.Length; i++)
                    if (colliders[i] != null) colliders[i].enabled = originalColliderState[i];
                if (item.rb != null)
                {
                    item.rb.bodyType = originalBodyType;
                    item.rb.simulated = item.transform.parent == null;
                }
                if (!allowReseat || !ended || owner == null || returnSlot < 0 || owner.slots == null ||
                    returnSlot >= owner.slots.Length || owner.slots[returnSlot] == null) return;
                var occupant = owner.GetItem(returnSlot);
                if (occupant != null || item.transform.parent != null) return;
                seatHeld?.Invoke(owner, item, returnSlot);
                recordInventory?.Invoke(owner);
            }
        }
    }
}
