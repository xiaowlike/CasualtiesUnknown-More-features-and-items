using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using CUCoreLib.Data;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    [DefaultExecutionOrder(10020)]
    public sealed class ToolTether : MonoBehaviour, ICustomItemSetup
    {
        public const string Id = "ucb_tool_tether";
        internal const string Slot = "tooltether";
        private const string Channel = "ucb_tool_tether_visible";
        private const string LengthChannel = "ucb_tool_tether_length";
        private const string BlockedChannel = "ucb_tool_tether_blocked";
        private const float ReelTolerance = 0.16f;
        internal const int DefaultLengthSteps = 6;
        internal const int MinLengthSteps = 1;
        internal const int MaxLengthSteps = 20;

        private Item _gear;
        private Body _wearer;
        private Item _caught;
        private Rigidbody2D _cargoBody;
        private CollisionDetectionMode2D _cargoCollisionMode;
        private ToolTetherLine _line;
        private bool _noticeSent;
        private int _lengthSteps = DefaultLengthSteps;
        private static int wheelSequence;
        private int _lastWheelRequest;
        private int _reelRestoreSteps;
        private int _reelRequest;
        private float _reelProgress;
        private float _reelStallTime;

        internal static float Meters(int steps) => steps * 0.5f;
        internal static float WorldLength(int steps) => Meters(steps) / 0.3f;

        public void OnSetup(CustomItemInfo info) => info.wearable = true;

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(Channel, packet =>
            {
                if (!NetSync.IsClient || !(packet is JObject)) return;
                Body body = NetSync.ReadTarget(packet);
                if (body == null) return;
                ushort id = packet.Value<ushort?>("item") ?? 0;
                var line = body.GetComponent<ToolTetherLine>();
                if (id == 0)
                    line?.Clear();
                else
                    (line ?? body.gameObject.AddComponent<ToolTetherLine>()).ShowNetwork(id,
                        packet.Value<int?>("length") ?? DefaultLengthSteps);
            });
            MultiplayerApi.RegisterClientHandler(BlockedChannel, packet =>
            {
                if (!NetSync.IsClient || !(packet is JObject) || PlayerCamera.main == null) return;
                Body body = PlayerCamera.main.body;
                var tether = Of(body);
                int sequence = packet.Value<int?>("request") ?? 0;
                if (tether == null || sequence <= 0 || sequence != tether._lastWheelRequest) return;
                int steps = Mathf.Clamp(packet.Value<int?>("length") ?? tether._lengthSteps, MinLengthSteps, MaxLengthSteps);
                tether.ApplyLength(steps);
                tether.ReportBlocked(0);
            });
            NetSync.Register(LengthChannel, (body, packet) =>
            {
                var tether = Of(body);
                int steps = packet.Value<int?>("length") ?? 0;
                int request = packet.Value<int?>("request") ?? 0;
                if (body.conscious && tether != null && steps >= MinLengthSteps && steps <= MaxLengthSteps)
                {
                    tether.SetLength(body, steps, request, out bool blocked);
                    if (blocked) tether.ReportBlocked(request);
                }
            });
            TetherHandRelease.Install();
        }

        private void Awake() => _gear = GetComponent<Item>();
        private void OnDisable() => SetWearer(null);

        private void SetWearer(Body body)
        {
            if (ReferenceEquals(_wearer, body)) return;
            Release();
            _wearer = body;
            _lengthSteps = DefaultLengthSteps;
            _lastWheelRequest = 0;
        }

        internal static Body Wearer(Item gear)
        {
            var limb = gear != null && gear.transform.parent != null
                ? gear.transform.parent.GetComponent<Limb>() : null;
            var body = limb != null ? limb.body : null;
            return body != null && body.alive && body.GetWearableBySlotID(Slot, limb) == gear ? body : null;
        }

        internal static ToolTether Of(Body body)
        {
            if (body == null || body.limbs == null) return null;
            foreach (Limb limb in body.limbs)
            {
                if (limb == null) continue;
                var gear = body.GetWearableBySlotID(Slot, limb);
                if (gear != null) return gear.GetComponent<ToolTether>();
            }
            return null;
        }

        private static bool Loose(Item item) =>
            item != null && item.transform.parent == null && item.rb != null && item.rb.simulated;

        internal bool SetLength(Body body, int steps, int request, out bool blocked)
        {
            blocked = false;
            if (Wearer(_gear) != body || body == null) return false;
            SetWearer(body);
            steps = Mathf.Clamp(steps, MinLengthSteps, MaxLengthSteps);
            if (_lengthSteps == steps) return false;
            if (steps < _lengthSteps && !NetSync.IsClient && _line != null && Loose(_caught) &&
                ToolTetherPhysics.Waist(body) is Rigidbody2D waist)
            {
                ToolTetherPath path = _line.Path;
                path.Resolve(ToolTetherPhysics.Anchor(body, waist), _cargoBody.position);
                if (path.Length > WorldLength(steps) + ReelTolerance)
                {
                    if (!ToolTetherPhysics.CanReel(body, waist, _cargoBody, path))
                    {
                        steps = ShortestReachable(path.Length, steps, _lengthSteps);
                        blocked = true;
                        _reelRestoreSteps = 0;
                    }
                    else
                    {
                        _reelRestoreSteps = Mathf.Max(_lengthSteps, _reelRestoreSteps);
                        _reelRequest = request;
                        _reelProgress = path.Length;
                        _reelStallTime = 0f;
                    }
                }
                else _reelRestoreSteps = 0;
            }
            else _reelRestoreSteps = 0;
            if (_lengthSteps == steps) return false;
            ApplyLength(steps);
            return true;
        }

        private static int ShortestReachable(float distance, int requested, int previous) =>
            Mathf.Clamp(Mathf.CeilToInt((distance - ReelTolerance) / WorldLength(1)), requested, previous);

        private void ApplyLength(int steps)
        {
            _lengthSteps = steps;
            var line = _line != null ? _line : _wearer?.GetComponent<ToolTetherLine>();
            line?.SetLength(steps);
            if (NetSync.IsHost && _caught != null) _noticeSent = Publish(_caught);
        }

        private void ReportBlocked(int request)
        {
            PlayerCamera camera = PlayerCamera.main;
            if (camera != null && camera.body == _wearer)
                ToolTetherLengthHud.Show(camera, Meters(_lengthSteps), true);
            else if (request > 0 && NetSync.IsHost && NetSync.TryGetId(_wearer, out uint player))
                MultiplayerApi.SendToClient(player, BlockedChannel,
                    new JObject { ["length"] = _lengthSteps, ["request"] = request });
        }

        internal static void ReadWheel(PlayerCamera camera, float scroll)
        {
            if (scroll == 0f || camera != PlayerCamera.main || camera.body == null || !camera.body.conscious ||
                PauseHandler.paused || camera.radialOpen || camera.tradeMenu != null && camera.tradeMenu.activeInHierarchy)
                return;
            var tether = Of(camera.body);
            if (tether == null) return;
            tether.SetWearer(camera.body);
            int steps = tether._lengthSteps - (int)Mathf.Sign(scroll) *
                Mathf.Clamp(Mathf.RoundToInt(Mathf.Abs(scroll)), 1, MaxLengthSteps);
            int request = NetSync.IsClient ? ++wheelSequence : 0;
            bool changed = tether.SetLength(camera.body, steps, request, out bool blocked);
            if (blocked)
            {
                tether.ReportBlocked(request);
                return;
            }
            if (!changed) return;
            ToolTetherLengthHud.Show(camera, Meters(tether._lengthSteps));
            if (NetSync.IsClient)
            {
                tether._lastWheelRequest = request;
                MultiplayerApi.SendToServer(LengthChannel,
                    new JObject { ["length"] = tether._lengthSteps, ["request"] = request });
            }
        }

        private void FixedUpdate()
        {
            Body body = Wearer(_gear);
            SetWearer(body);
            if (NetSync.IsClient) return;
            if (body == null) return;
            if (_line != null && Loose(_caught) && ToolTetherPhysics.Waist(body) is Rigidbody2D waist)
            {
                ToolTetherPhysics.Pull(body, waist, _caught.rb, true, Time.fixedDeltaTime, _line.Path,
                    WorldLength(_lengthSteps));
                CheckReel(body, waist, Time.fixedDeltaTime);
                if (!_noticeSent && NetSync.IsHost) _noticeSent = Publish(_caught);
                return;
            }
            if (!ReferenceEquals(_caught, null)) Release();
        }

        private void CheckReel(Body body, Rigidbody2D waist, float delta)
        {
            if (_reelRestoreSteps == 0) return;
            ToolTetherPath path = _line.Path;
            if (path.Length <= WorldLength(_lengthSteps) + ReelTolerance)
            {
                _reelRestoreSteps = 0;
                return;
            }
            if (path.Length < _reelProgress - 0.10f)
            {
                _reelProgress = path.Length;
                _reelStallTime = 0f;
                return;
            }
            _reelStallTime += delta;
            if (_reelStallTime < 0.42f) return;
            _reelStallTime = 0f;
            if (ToolTetherPhysics.CanReel(body, waist, _cargoBody, path)) return;

            int reachable = ShortestReachable(path.Length, _lengthSteps, _reelRestoreSteps);
            _reelRestoreSteps = 0;
            ApplyLength(reachable);
            ReportBlocked(_reelRequest);
        }

        internal bool TryCatch(Body body, Item item)
        {
            if (NetSync.IsClient || TotemNapPatch.InNap || _caught != null ||
                !Loose(item) || body == null || body.rb == null || Wearer(_gear) != body)
                return false;
            SetWearer(body);
            var waist = ToolTetherPhysics.Waist(body);
            if (waist == null || Vector2.Distance(ToolTetherPhysics.Anchor(body, waist),
                item.rb.position) > ToolTetherPhysics.HardLength(WorldLength(_lengthSteps))) return false;

            _caught = item;
            _cargoBody = item.rb;
            _cargoCollisionMode = _cargoBody.collisionDetectionMode;
            if (_cargoBody.bodyType == RigidbodyType2D.Dynamic)
                _cargoBody.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            _line = body.GetComponent<ToolTetherLine>() ?? body.gameObject.AddComponent<ToolTetherLine>();
            _line.Show(item, _lengthSteps);
            _noticeSent = Publish(item);
            return true;
        }

        private void Release()
        {
            if (_line != null) _line.Clear();
            _line = null;
            if (_cargoBody != null) _cargoBody.collisionDetectionMode = _cargoCollisionMode;
            _cargoBody = null;
            _caught = null;
            _reelRestoreSteps = 0;
            if (_wearer != null && _noticeSent) Publish(null);
            _noticeSent = false;
        }

        private bool Publish(Item item)
        {
            if (!NetSync.IsHost || !NetSync.TryGetId(_wearer, out uint target)) return false;
            ushort id = 0;
            if (item != null && !NetSync.TryGetItemId(item, out id)) return false;
            MultiplayerApi.Broadcast(Channel,
                new JObject { ["target"] = target, ["item"] = id, ["length"] = _lengthSteps });
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "HandleInput")]
    internal static class ToolTetherWheelPatch
    {
        private static void Postfix(PlayerCamera __instance) =>
            ToolTether.ReadWheel(__instance, Input.mouseScrollDelta.y);
    }

    internal static class ToolTetherPhysics
    {
        private const float Stretch = 3f / 0.3f;
        private const float Spring = 28f;
        private const float Damping = 4.25f;
        private const float MaxStepLiftSpeed = 4f;
        private const float MaxPositionCorrection = 0.55f;
        private static readonly Vector2 WaistOffset = new Vector2(0f, -0.17f);

        internal static float HardLength(float restLength) => restLength + Stretch;

        internal static Rigidbody2D Waist(Body body)
        {
            if (body == null) return null;
            if (!body.standing && body.limbs != null)
            {
                var torso = body.LimbByName("DownTorso");
                if (torso != null && torso.rb != null && torso.rb.simulated) return torso.rb;
            }
            return body.rb;
        }

        internal static Vector2 Offset(Body body, Rigidbody2D waist) =>
            waist == body.rb ? WaistOffset : Vector2.zero;

        internal static Vector2 Anchor(Body body, Rigidbody2D waist)
        {
            if (waist == null) return body.transform.position;
            Vector2 offset = Offset(body, waist);
            float angle = waist.rotation * Mathf.Deg2Rad;
            return waist.position + new Vector2(-Mathf.Sin(angle) * offset.y, Mathf.Cos(angle) * offset.y);
        }

        internal static void Pull(Body body, Rigidbody2D waist, Rigidbody2D item, bool moveItem, float step,
            ToolTetherPath path, float restLength)
        {
            if (waist == null || !waist.simulated || item == null || step <= 0f) return;
            path.Resolve(Anchor(body, waist), item.position);
            if (path.Length <= 0.001f) return;
            var points = path.Points;
            float length = path.Length;
            float hardLength = HardLength(restLength);
            if (length <= hardLength + 0.004f) path.RememberWithinLimit(waist.position, hardLength);
            Vector2 waistSpan = points[0] - points[1];
            Vector2 itemSpan = points[points.Count - 1] - points[points.Count - 2];
            Vector2 waistOut = waistSpan.normalized;
            Vector2 itemOut = itemSpan.normalized;
            float outwardSpeed = Vector2.Dot(waist.velocity, waistOut) + Vector2.Dot(item.velocity, itemOut);
            if (length < restLength - 0.12f &&
                length + (waist.velocity.magnitude + item.velocity.magnitude) * step < hardLength - 0.1f)
            {
                path.CargoLoad = 0f;
                return;
            }
            Vector2 waistDrive = Drive(waist, -waistOut, path, out _);
            Vector2 itemDrive = CargoDrive(item, -itemOut, points[0], path,
                out float contactPressure, out bool climbingStep);
            float inverseWaist = Mathf.Max(0f, Vector2.Dot(-waistOut, waistDrive));
            float inverseItem = Mathf.Max(0f, Vector2.Dot(-itemOut, itemDrive));
            float inverses = inverseWaist + inverseItem;
            float response = Mathf.Max(inverses, (waistDrive.magnitude + itemDrive.magnitude) * 0.42f);
            if (inverseWaist <= 0.0001f && (inverseItem > 0.0001f || climbingStep))
                response = Mathf.Max(response, contactPressure * 0.65f / item.mass);
            float gravityAlongRope = (inverseWaist > 0f ? Vector2.Dot(Physics2D.gravity * waist.gravityScale, waistOut) : 0f) +
                (inverseItem > 0f && !climbingStep ? Vector2.Dot(Physics2D.gravity * item.gravityScale, itemOut) : 0f);
            if (length >= restLength - 0.12f)
            {
                float extension = Mathf.Min(length, hardLength) - restLength;
                // Every terrain bend reduces the same spring impulse at both ends. The hard length
                // constraint below is unchanged; bends cannot buy extra rope travel.
                float tension = Mathf.Max(0f, Spring * extension + Damping * outwardSpeed + gravityAlongRope) *
                    path.BendTransmission;
                if (inverses > 0.0001f || climbingStep)
                {
                    float impulse = tension * step / response;
                    ApplyVelocity(waist, waistDrive * impulse);
                    if (moveItem)
                    {
                        Vector2 delta = itemDrive * impulse;
                        if (climbingStep && tension > 0f)
                        {
                            // Support the weight only while a taut rope is pulling into a clear step.
                            float gravity = Mathf.Max(0f, -Physics2D.gravity.y * item.gravityScale);
                            delta.y = Mathf.Min(delta.y + gravity * step,
                                Mathf.Max(0f, MaxStepLiftSpeed + gravity * step - item.velocity.y));
                        }
                        ApplyVelocity(item, delta);
                    }
                }
                if (moveItem && !climbingStep) RockCargo(item, -itemOut, points[0], tension, contactPressure, path);
            }

            // Assist is a velocity impulse only; the hard stop cannot push the cargo up a step.
            float hardCargoShare = climbingStep || contactPressure >= 0.28f ? 0f : 1f - contactPressure;
            float itemShare = moveItem ? inverseItem * hardCargoShare : 0f;
            float correctionWeight = inverseWaist + itemShare;
            if (length > hardLength && correctionWeight > 0.0001f)
            {
                float excess = Mathf.Min(length - hardLength, MaxPositionCorrection);
                var waistMotion = waistDrive * (excess / correctionWeight);
                CorrectPosition(body, waist, waistMotion.normalized,
                    Mathf.Min(waistSpan.magnitude, waistMotion.magnitude, MaxPositionCorrection), path);
                if (itemShare > 0.0001f)
                {
                    Vector2 itemMotion = itemDrive * (excess * hardCargoShare / correctionWeight);
                    item.position += itemMotion.normalized * path.ClearMotion(item, itemMotion.normalized,
                        Mathf.Min(itemSpan.magnitude, itemMotion.magnitude, MaxPositionCorrection));
                }
                path.Resolve(Anchor(body, waist), item.position);
            }
            if (path.Length > hardLength + 0.03f && path.TryLastWithinLimit(hardLength, out Vector2 previousWaist))
            {
                Vector2 back = Vector2.ClampMagnitude(RestrictAxes(waist, previousWaist - waist.position),
                    Mathf.Min(path.Length - hardLength, MaxPositionCorrection));
                if (back.sqrMagnitude > 0.0001f && PredictedLength(points, path.Length, back, Vector2.zero) < path.Length)
                {
                    CorrectPosition(body, waist, back.normalized, back.magnitude, path);
                    path.Resolve(Anchor(body, waist), item.position);
                }
            }

            float slack = Mathf.Max(0f, hardLength - length);
            float radialSpeed = Vector2.Dot(waist.velocity, waistOut) + Vector2.Dot(item.velocity, itemOut);
            float turnLoss;
            if (points.Count == 2)
            {
                Vector2 relative = waist.velocity - item.velocity;
                float sideTravel = (relative - waistOut * radialSpeed).magnitude * step;
                turnLoss = hardLength - Mathf.Sqrt(Mathf.Max(0f, hardLength * hardLength - sideTravel * sideTravel));
            }
            else
            {
                turnLoss = TurnGrowth(waistSpan, waist.velocity, step) + TurnGrowth(itemSpan, item.velocity, step);
            }
            float allowedSpeed = (slack - turnLoss) / step - Mathf.Max(0f, gravityAlongRope) * step;
            if (slack < 0.03f && radialSpeed > 0f)
                allowedSpeed = Mathf.Min(allowedSpeed, -radialSpeed * 0.32f);
            if (radialSpeed > allowedSpeed && response > 0.0001f)
            {
                float stopImpulse = (radialSpeed - allowedSpeed) / response;
                ApplyVelocity(waist, waistDrive * stopImpulse);
                if (moveItem && hardCargoShare > 0f)
                    ApplyVelocity(item, itemDrive * (stopImpulse * hardCargoShare));
            }

            LimitTravel(waist, item, moveItem, step, path, hardLength);
        }

        private static Vector2 Drive(Rigidbody2D body, Vector2 pull, ToolTetherPath path, out float pressure)
        {
            pressure = 0f;
            if (body.bodyType != RigidbodyType2D.Dynamic || pull.sqrMagnitude < 0.0001f) return Vector2.zero;
            pull = RestrictAxes(body, pull);
            Vector2 free = RestrictAxes(body, path.ProjectAtWall(body, pull));
            pressure = Mathf.Clamp01((pull - free).magnitude);
            return free / body.mass;
        }

        private static Vector2 Grip(Vector2 drive, float mass, float pressure)
        {
            if (pressure <= 0.025f) return drive;
            float along = drive.magnitude * mass;
            if (along <= 0.0001f) return Vector2.zero;
            // Rope force into a surface contributes normal load, increasing resistance to sliding.
            float slip = Mathf.Max(0f, along - pressure * 1.15f - 0.043f) / along;
            return drive * (slip * (1f - pressure * 0.70f));
        }

        private static Vector2 CargoDrive(Rigidbody2D item, Vector2 pull, Vector2 wearer, ToolTetherPath path,
            out float pressure, out bool climbingStep)
        {
            Vector2 free = Drive(item, pull, path, out pressure);
            // The last span can point almost straight into the lip even when the wearer is above it.
            // Test the local cargo clearance independently of whether the whole rope route is solved.
            climbingStep = false;
            if (item.bodyType == RigidbodyType2D.Dynamic && pressure >= 0.15f &&
                Mathf.Abs(pull.x) > 0.06f && pull.y >= -0.16f &&
                (item.constraints & RigidbodyConstraints2D.FreezePositionY) == 0 &&
                path.TryLowStep(item, Mathf.Sign(pull.x), wearer.y, out bool overTop))
            {
                // Keep lifting until the bottom clears the edge, then let the same pull carry the
                // item across before gravity lowers it to the new surface.
                climbingStep = true;
                Vector2 drive = new Vector2(overTop ? pull.x : 0f, Mathf.Max(free.y * item.mass, 0.55f * pull.y + 0.18f));
                return RestrictAxes(item, drive) / item.mass;
            }
            if (free.sqrMagnitude > 0.0001f && path.IsSqueezed(item, free.normalized))
                pressure = Mathf.Max(pressure, 0.73f);
            return Grip(free, item.mass, pressure);
        }

        internal static bool CanReel(Body body, Rigidbody2D waist, Rigidbody2D item, ToolTetherPath path)
        {
            var points = path.Points;
            Vector2 waistIn = (points[1] - points[0]).normalized;
            var waistDrive = Drive(waist, waistIn, path, out _);
            if (Vector2.Dot(waistIn, waistDrive) * waist.mass > 0.04f)
            {
                float free = Clearance(body, waist, waistDrive.normalized, 0.10f, path);
                if (free > 0.025f) return true;
            }
            Vector2 itemIn = (points[points.Count - 2] - points[points.Count - 1]).normalized;
            var itemDrive = CargoDrive(item, itemIn, points[0], path, out _, out bool climbingStep);
            return climbingStep || (Vector2.Dot(itemIn, itemDrive) * item.mass > 0.04f &&
                path.ClearMotion(item, itemDrive.normalized, 0.10f) > 0.025f);
        }

        private static Vector2 RestrictAxes(Rigidbody2D body, Vector2 pull)
        {
            if ((body.constraints & RigidbodyConstraints2D.FreezePositionX) != 0) pull.x = 0f;
            if ((body.constraints & RigidbodyConstraints2D.FreezePositionY) != 0) pull.y = 0f;
            return pull;
        }

        private static void ApplyVelocity(Rigidbody2D body, Vector2 delta)
        {
            if (delta.sqrMagnitude < 0.0000001f) return;
            body.velocity += delta;
            body.WakeUp();
        }

        private static void RockCargo(Rigidbody2D item, Vector2 inward, Vector2 wearer,
            float tension, float pressure, ToolTetherPath path)
        {
            float tug = tension - path.CargoLoad;
            path.CargoLoad = tension;
            if (tug <= 0.3f || pressure < 0.35f || item.bodyType != RigidbodyType2D.Dynamic ||
                (item.constraints & RigidbodyConstraints2D.FreezeRotation) != 0 ||
                Mathf.Abs(item.angularVelocity) >= 16f) return;
            float side = Vector2.Dot(new Vector2(-inward.y, inward.x), wearer - item.position);
            if (Mathf.Abs(side) < 0.02f) return;
            item.angularVelocity += Mathf.Sign(side) * Mathf.Min(tug * pressure * 0.12f, 8f);
            item.WakeUp();
        }

        private static void LimitTravel(Rigidbody2D waist, Rigidbody2D item, bool moveItem, float step,
            ToolTetherPath path, float hardLength)
        {
            // Even if neither end can move toward the other, they can be moving away from each other.
            // The cable can stop that movement without supplying a push into a wall.
            var points = path.Points;
            float maximum = Mathf.Max(hardLength, path.Length);
            float speedBound = waist.velocity.magnitude + item.velocity.magnitude +
                Physics2D.gravity.magnitude * (Mathf.Abs(waist.gravityScale) + Mathf.Abs(item.gravityScale)) * step;
            if (path.Length + speedBound * step <= maximum) return;
            Vector2 waistMove = PredictedMotion(waist, step, path);
            Vector2 itemMove = PredictedMotion(item, step, path);
            if (path.Length + waistMove.magnitude + itemMove.magnitude <= maximum) return;

            float predicted = PredictedLength(points, path.Length, waistMove, itemMove);
            if (predicted <= maximum + 0.001f) return;
            bool stopWaist = waist.bodyType == RigidbodyType2D.Dynamic &&
                PredictedLength(points, path.Length, Vector2.zero, itemMove) < predicted - 0.0001f;
            bool stopItem = moveItem && item.bodyType == RigidbodyType2D.Dynamic &&
                PredictedLength(points, path.Length, waistMove, Vector2.zero) < predicted - 0.0001f;
            if (!stopWaist && !stopItem) return;

            float lower = 0f;
            float upper = 1f;
            for (int i = 0; i < 10; ++i)
            {
                float fraction = (upper + lower) * 0.5f;
                float length = PredictedLength(points, path.Length,
                    stopWaist ? waistMove * fraction : waistMove, stopItem ? itemMove * fraction : itemMove);
                if (length > maximum) upper = fraction;
                else lower = fraction;
            }
            if (stopWaist) ApplyVelocity(waist, waistMove * ((lower - 1f) / step));
            if (stopItem) ApplyVelocity(item, itemMove * ((lower - 1f) / step));
        }

        private static Vector2 PredictedMotion(Rigidbody2D body, float step, ToolTetherPath path)
        {
            if (!body.simulated || body.bodyType == RigidbodyType2D.Static) return Vector2.zero;
            Vector2 motion = body.velocity * step;
            if (body.bodyType == RigidbodyType2D.Dynamic && body.gravityScale != 0f)
                motion += path.ProjectAtWall(body, Physics2D.gravity * body.gravityScale) * (step * step);
            return RestrictAxes(body, motion);
        }

        private static float PredictedLength(IReadOnlyList<Vector2> points, float length, Vector2 waistMove, Vector2 itemMove)
        {
            if (points.Count == 2) return Vector2.Distance(points[0] + waistMove, points[1] + itemMove);
            Vector2 near = points[0] - points[1];
            Vector2 far = points[points.Count - 1] - points[points.Count - 2];
            return length + (near + waistMove).magnitude - near.magnitude + (far + itemMove).magnitude - far.magnitude;
        }
        private static float TurnGrowth(Vector2 span, Vector2 motion, float step)
        {
            Vector2 normal = span.normalized;
            Vector2 lateral = motion - normal * Vector2.Dot(motion, normal);
            return (span + lateral * step).magnitude - span.magnitude;
        }

        private static void CorrectPosition(Body body, Rigidbody2D waist, Vector2 inward, float distance, ToolTetherPath path)
        {
            if (distance <= 0f || waist.bodyType != RigidbodyType2D.Dynamic) return;
            distance = Clearance(body, waist, inward, distance, path);
            if (waist == body.rb)
            {
                waist.position += inward * distance;
                return;
            }

            Vector2 displacement = inward * distance;
            var positions = new List<(Rigidbody2D, Vector2)>(body.limbs.Length);
            foreach (Limb limb in body.limbs)
                if (limb != null && limb.rb != null && limb.rb.simulated)
                    positions.Add((limb.rb, limb.rb.position + displacement));
            body.rb.position += displacement;
            foreach (var endpoint in positions) endpoint.Item1.position = endpoint.Item2;
        }

        private static float Clearance(Body body, Rigidbody2D waist, Vector2 direction, float distance, ToolTetherPath path)
        {
            distance = path.ClearMotion(waist, direction, distance);
            if (waist != body.rb)
                foreach (Limb limb in body.limbs)
                    if (limb != null && limb.rb != null && limb.rb.simulated)
                        distance = path.ClearMotion(limb.rb, direction, distance);
            return distance;
        }
    }

    internal static class TetherHandRelease
    {
        private const string DropChannel = "ucb_tool_tether_release_v103";

        internal static void Install()
        {
            NetSync.Register(DropChannel, (body, packet) =>
            {
                int slot = packet.Value<int?>("slot") ?? -1;
                Item item = HandItem(body, slot);
                if (item == null || !NetSync.TryGetItemId(item, out ushort id) || packet.Value<int?>("item") != id)
                    return;
                if (packet.Value<bool?>("forced") == true)
                {
                    var hand = body.slots[slot];
                    if (body.conscious && body.brainHealth >= 93.5f &&
                        (hand.limb == null || hand.canPickUp)) return;
                }
                else if (!body.conscious || body.handSlot != slot) return;
                DropWithTether(body, slot);
            });

            var damage = MultiplayerApi.ResolveKrokMpType("Together.CharacterLimbHealthState");
            var dropHeld = damage != null ? AccessTools.Method(damage, "DropHeld") : null;
            if (dropHeld != null)
                new Harmony(Plugin.Guid + ".tether-limb").Patch(dropHeld, transpiler:
                    new HarmonyMethod(typeof(TetherSlotDropPatch), nameof(TetherSlotDropPatch.Transpiler)));
        }

        internal static Item HandItem(Body body, int slot) =>
            body?.slots != null && slot >= 0 && slot < body.slots.Length && body.slots[slot]?.isHand == true
                ? body.GetItem(slot) : null;

        internal static void TapThrow(Body body, int slot)
        {
            if (!RequestClientDrop(body, slot, false)) DropWithTether(body, slot);
        }

        internal static void ForcedDrop(Body body, int slot)
        {
            RequestClientDrop(body, slot, true);
            DropWithTether(body, slot);
        }

        private static bool RequestClientDrop(Body body, int slot, bool forced) =>
            NetSync.IsClient && PlayerCamera.main != null && PlayerCamera.main.body == body &&
            ToolTether.Of(body) != null && NetSync.TryGetItemId(HandItem(body, slot), out ushort id) &&
            MultiplayerApi.SendToServer(DropChannel, new JObject { ["slot"] = slot, ["item"] = id, ["forced"] = forced });

        private static void DropWithTether(Body body, int slot)
        {
            Item item = HandItem(body, slot);
            var tether = item != null && !NetSync.IsClient ? ToolTether.Of(body) : null;
            body.DropItem(slot);
            tether?.TryCatch(body, item);
        }
    }

    [HarmonyPatch(typeof(Body), nameof(Body.ThrowItem))]
    internal static class TetherThrowPatch
    {
        private static void Prefix(Body __instance, out (ToolTether tether, Item item) __state)
        {
            Item item = TetherHandRelease.HandItem(__instance, __instance.handSlot);
            // A boomerang's launched flight controls its own range and return.
            var tether = item != null && !NetSync.IsClient && !item.TryGetComponent<BoomerangItem>(out _)
                ? ToolTether.Of(__instance) : null;
            __state = (tether, item);
        }

        private static void Postfix(Body __instance, (ToolTether tether, Item item) __state) =>
            __state.tether?.TryCatch(__instance, __state.item);
    }

    [HarmonyPatch]
    internal static class TetherSlotDropPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(PlayerCamera), "HandleInput");
            yield return AccessTools.Method(typeof(InventorySlot), "Update");
            yield return AccessTools.Method(typeof(Body), "HandlePeriodicChecks");
            yield return AccessTools.Method(typeof(Limb), nameof(Limb.Dismember));
        }

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var drop = AccessTools.Method(typeof(Body), nameof(Body.DropItem), new[] { typeof(int) });
            var release = AccessTools.Method(typeof(TetherHandRelease), __originalMethod.DeclaringType == typeof(PlayerCamera)
                ? nameof(TetherHandRelease.TapThrow) : nameof(TetherHandRelease.ForcedDrop));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(drop))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = release;
                }
                yield return instruction;
            }
        }
    }

    [HarmonyPatch(typeof(Item), "HandleDecay")]
    internal static class TetherWearDecayPatch
    {
        private static bool Prefix(Item __instance)
        {
            if (__instance.id != ToolTether.Id) return true;
            if (NetSync.IsClient) return false;
            Body wearer = ToolTether.Wearer(__instance);
            if (wearer != null && wearer.rb != null && wearer.rb.velocity.sqrMagnitude >= 0.25f)
            {
                float seconds = __instance.Stats.decayMinutes * 60f;
                if (seconds > 0f)
                    __instance.condition = Mathf.Max(0f, __instance.condition -
                        Time.deltaTime * WorldGeneration.globalDecayRate * __instance.decayMultiplier / seconds);
                if (__instance.condition <= 0f)
                    Object.Destroy(__instance.gameObject);
            }
            return false;
        }
    }

    [DefaultExecutionOrder(10021)]
    internal sealed class ToolTetherLine : MonoBehaviour
    {
        private static Material material;
        private LineRenderer _base;
        private LineRenderer _stripe;
        private LineRenderer _farBase;
        private LineRenderer _farStripe;
        private Item _item;
        private ushort _networkItem;
        private ushort _pending;
        private float _expires;
        private float _nextTry;
        private bool _sawDrop;
        private Body _body;
        private int _lengthSteps = ToolTether.DefaultLengthSteps;
        private ToolTetherPath _replicaPath;
        private Vector2 _displayStart, _displayEnd;
        private bool _hasDisplayPose;
        internal ToolTetherPath Path { get; } = new();

        internal void Show(Item item, int lengthSteps)
        {
            Clear();
            _lengthSteps = Mathf.Clamp(lengthSteps, ToolTether.MinLengthSteps, ToolTether.MaxLengthSteps);
            _item = item;
        }

        internal void ShowNetwork(ushort id, int lengthSteps)
        {
            if (_networkItem == id && (_pending != 0 || _item != null))
            {
                SetLength(lengthSteps);
                return;
            }
            Clear();
            _networkItem = id;
            _pending = id;
            _expires = Time.unscaledTime + 3f;
            _nextTry = 0f;
            SetLength(lengthSteps);
        }

        internal void SetLength(int steps) =>
            _lengthSteps = Mathf.Clamp(steps, ToolTether.MinLengthSteps, ToolTether.MaxLengthSteps);

        internal void Clear()
        {
            _pending = _networkItem = 0;
            _item = null;
            _sawDrop = false;
            _hasDisplayPose = false;
            Path.Clear();
            _replicaPath?.Clear();
            if (_base != null) _base.enabled = _stripe.enabled = false;
            if (_farBase != null) _farBase.enabled = _farStripe.enabled = false;
        }

        private void Awake() => _body = GetComponent<Body>();

        private void FixedUpdate()
        {
            if (!NetSync.IsClient || _body == null || PlayerCamera.main == null ||
                PlayerCamera.main.body != _body || _item == null || _item.transform.parent != null) return;
            ToolTetherPhysics.Pull(_body, ToolTetherPhysics.Waist(_body), _item.rb, false, Time.fixedDeltaTime, Path,
                ToolTether.WorldLength(_lengthSteps));
        }

        private void LateUpdate()
        {
            if (_pending != 0 && Time.unscaledTime >= _nextTry)
            {
                if (Time.unscaledTime > _expires) _pending = 0;
                else if (NetSync.TryGetNetworkItem(_pending, out var item))
                {
                    _pending = 0;
                    _item = item;
                }
                else _nextTry = Time.unscaledTime + 0.12f;
            }
            if (_item == null || _item.transform.parent != null)
            {
                if (_sawDrop) Clear();
                return;
            }
            _sawDrop = true;
            if (_base == null) Build();
            if (_base == null) return;
            ToolTetherPath drawing = ResolveDrawingPath();
            if (drawing.Split)
            {
                if (_farBase == null) (_farBase, _farStripe) = MakePair("Far ");
                Draw(drawing, _base, _stripe, 0, 1);
                Draw(drawing, _farBase, _farStripe, 2, 3);
                return;
            }
            if (_farBase != null) _farBase.enabled = _farStripe.enabled = false;
            Draw(drawing, _base, _stripe, 0, drawing.Points.Count - 1);
        }

        private ToolTetherPath ResolveDrawingPath()
        {
            var waist = ToolTetherPhysics.Waist(_body);
            if (!NetSync.IsClient || _networkItem == 0)
            {
                Vector2 root = _body != null ? ToolTetherPhysics.Anchor(_body, waist) : (Vector2)transform.position;
                Vector2 tip = _item.rb != null ? _item.rb.position : (Vector2)_item.transform.position;
                Path.Resolve(root, tip);
                return Path;
            }

            // Both ends use the displayed transforms. Physics keeps its own route and contact state.
            Vector2 start = waist != null
                ? (Vector2)waist.transform.TransformPoint(ToolTetherPhysics.Offset(_body, waist)) : (Vector2)transform.position;
            Vector2 end = _item.transform.position;
            bool localBody = PlayerCamera.main != null && PlayerCamera.main.body == _body;
            _replicaPath ??= new ToolTetherPath();
            _displayStart = localBody || !_hasDisplayPose ? start : SmoothAnchor(_displayStart, start, Time.unscaledDeltaTime);
            _displayEnd = !_hasDisplayPose ? end : SmoothAnchor(_displayEnd, end, Time.unscaledDeltaTime);
            _hasDisplayPose = true;
            _replicaPath.Resolve(_displayStart, _displayEnd);
            return _replicaPath;
        }

        internal static Vector2 SmoothAnchor(Vector2 current, Vector2 target, float deltaTime)
        {
            Vector2 delta = current - target;
            if (delta.sqrMagnitude > 3f * 3f) return target;
            return target + Vector2.ClampMagnitude(delta * Mathf.Exp(-24f * deltaTime), 0.34f);
        }

        private void Draw(ToolTetherPath drawing, LineRenderer sheath, LineRenderer braid, int first, int last)
        {
            int count = last - first + 1;
            sheath.positionCount = braid.positionCount = count;
            for (int i = 0; i < count; ++i)
            {
                Vector3 point = drawing.Points[first + i];
                sheath.SetPosition(i, point);
                braid.SetPosition(i, point + Vector3.up * 0.023f);
            }
            sheath.enabled = braid.enabled = count > 1;
        }

        private void Build()
        {
            if (material == null)
            {
                var shader = Shader.Find("Sprites/Default");
                if (shader == null) return;
                material = new Material(shader);
            }
            (_base, _stripe) = MakePair("");
        }

        private (LineRenderer, LineRenderer) MakePair(string prefix) =>
            (MakeLine(prefix + "Oak sheath", new Color32(137, 80, 38, 255), 0.155f, 22),
                MakeLine(prefix + "Orange braid", new Color32(245, 166, 43, 255), 0.090f, 23));

        private LineRenderer MakeLine(string name, Color color, float width, int sort)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.widthMultiplier = width;
            line.numCornerVertices = 4;
            line.numCapVertices = 4;
            line.sharedMaterial = material;
            line.sortingOrder = sort;
            line.startColor = line.endColor = color;
            return line;
        }
    }
}
