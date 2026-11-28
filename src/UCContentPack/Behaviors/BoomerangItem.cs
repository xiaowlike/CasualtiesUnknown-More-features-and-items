using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Data;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UCContentPack.Behaviors
{
    public sealed class BoomerangItem : MonoBehaviour, ICustomItemSetup
    {
        public const string WoodId = "uca_boomerang_wood";
        public const string IronId = "uca_boomerang_iron";
        public const string CopperId = "uca_boomerang_copper";
        public const string PikaId = "uca_boomerang_pika";

        internal static readonly string[] AllIds = { WoodId, IronId, CopperId, PikaId };

        private const float WallGrace = 0.3f;
        private const float WallSkin = 0.045f;
        private const float FlightRadius = 0.26f;
        private const float AttractRadius = 1.3f;
        private const float ShortThrowDistance = 1f;
        private const float CatchPadding = 0.65f;

        /// <summary>接镖区域向下延伸多少（原版 0.36 只能接到大腿，手以下接不到）。</summary>
        private const float CatchBottomPadding = 0.95f;
        private const float PikaMaxTrackSpeed = 6f;
        private const float PikaCheckInterval = 0.13f;
        private const float PikaNoTurnDistance = 4f;
        private const float WetMissOffset = 0.8f;
        private const float MeleeDistance = 4.8f;
        private static readonly FieldInfo BonusStrength = AccessTools.Field(typeof(Body), "bonusStrength");
        private static readonly int GroundLayer = LayerMask.NameToLayer("Ground");
        private static readonly int WorldMask = LayerMask.GetMask("Ground", "Descriptor", "Default");
        private static readonly int FlightMask = WorldMask | LayerMask.GetMask("Body", "Limb");
        private static readonly int ItemMask = LayerMask.GetMask("Item");
        private static readonly FieldInfo MinePressed = AccessTools.Field(typeof(MineScript), "pressed");
        private static readonly FieldInfo MineExploded = AccessTools.Field(typeof(MineScript), "exploded");

        private readonly struct Spec
        {
            internal readonly float OutSpeed, BackSpeed, Durability, Damage, Structural;
            internal readonly bool IgnoreWet;

            internal Spec(float outSpeed, float backSpeed, float durability, float damage,
                float structural, bool ignoreWet = false)
            {
                OutSpeed = outSpeed;
                BackSpeed = backSpeed;
                Durability = durability;
                Damage = damage;
                Structural = structural;
                IgnoreWet = ignoreWet;
            }
        }

        private static Spec SpecOf(string id)
        {
            switch (id)
            {
                case PikaId: return new Spec(48f, 44f, 400f, 30f, 36f, ignoreWet: true);
                case CopperId: return new Spec(22f, 18f, 266f, 24f, 30f);
                case IronId: return new Spec(28f, 24f, 180f, 18f, 22f);
                default: return new Spec(36f, 30f, 100f, 12f, 15f);
            }
        }

        private enum Flight { Idle, Outward, Return }
        private Flight phase;
        private BoomerangFlightSync.HostFlight clientFlight;
        private Vector2? networkLaunchDirection;
        internal bool IsFlying => phase != Flight.Idle;
        private Item item;
        private Rigidbody2D rb;
        private Body thrower;
        private int throwSlot;
        private Spec spec;
        private Vector2 launchPosition, outward, returnDirection, lastOwnerPosition, ownerVelocity;
        private float protectedUntil, returnDistance, returnTravel, wetDrop, spin;
        private float nextPikaCheck;
        private int pikaTurnsLeft;
        private bool wetReturn;
        private RigidbodyType2D originalBodyType;
        private CollisionDetectionMode2D originalDetection;
        private float originalGravity;
        private Collider2D[] flightColliders;
        private bool[] restoreEnabled;
        private readonly List<RaycastHit2D> contacts = new List<RaycastHit2D>();
        private readonly List<RaycastHit2D> pickups = new List<RaycastHit2D>();
        private readonly List<RaycastHit2D> pickupOcclusion = new List<RaycastHit2D>();
        private readonly List<CarriedItem> carried = new List<CarriedItem>();
        private readonly HashSet<BuildingEntity> damaged = new HashSet<BuildingEntity>();
        private readonly HashSet<Body> damagedBodies = new HashSet<Body>();
        private readonly HashSet<ThrowableStalactiteItem> damagedCones = new HashSet<ThrowableStalactiteItem>();
        private readonly HashSet<Vector2Int> damagedTiles = new HashSet<Vector2Int>();
        private readonly HashSet<Collider2D> wallSounds = new HashSet<Collider2D>();

        private void Awake() => item = GetComponent<Item>();

        public void OnSetup(CustomItemInfo info)
        {
            info.usable = true;
            info.usableWithLMB = true;
            info.autoAttack = true;
            info.useAction = MeleeAsTool;
        }

        private void Start()
        {
            if (item == null || item.id != PikaId)
            {
                return;
            }
            var lightObject = new GameObject("Pika Boomerang Glow");
            lightObject.transform.SetParent(transform, false);
            var light = lightObject.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = new Color(1f, 0.93f, 0.6f);
            light.intensity = 1f;
            light.pointLightInnerRadius = 0.28f;
            light.pointLightOuterRadius = 2.9f;
            light.shadowsEnabled = false;
            // 场景的地形、角色和物品不一定都在 Default 排序层。
            var layers = SortingLayer.layers;
            var layerIds = new int[layers.Length];
            for (int i = 0; i < layers.Length; i++) layerIds[i] = layers[i].id;
            AccessTools.Field(typeof(Light2D), "m_ApplyToSortingLayers")?.SetValue(light, layerIds);
        }

        internal static float OutwardSpeed(string itemId) => SpecOf(itemId).OutSpeed;

        internal void ThrowWithDirection(Body body, float power, Vector2 direction)
        {
            networkLaunchDirection = direction.normalized;
            try { body.ThrowItem(power); }
            finally { networkLaunchDirection = null; }
        }

        internal bool OnThrown(Body body, Item thrown)
        {
            if (NetSync.IsClient || phase != Flight.Idle || body == null || thrown == null || thrown.rb == null ||
                thrown.transform.parent != null || !thrown.rb.simulated)
            {
                return false;
            }

            item = thrown;
            rb = thrown.rb;
            thrower = body;
            throwSlot = body.handSlot;
            spec = SpecOf(item.id);
            launchPosition = rb.position;
            lastOwnerPosition = body.transform.position;
            ownerVelocity = body.rb != null ? body.rb.velocity : Vector2.zero;
            // Guest throws use the captured cursor direction, without the native throw's added body velocity.
            outward = networkLaunchDirection ?? (rb.velocity.sqrMagnitude > 0.01f
                ? rb.velocity.normalized : (body.isRight ? Vector2.right : Vector2.left));
            spin = body.isRight ? -900f : 900f;
            originalBodyType = rb.bodyType;
            originalDetection = rb.collisionDetectionMode;
            originalGravity = rb.gravityScale;

            // 由扫掠处理接触。关闭实体碰撞可隔离原版的反弹、击飞和 Item 层碰撞矩阵。
            flightColliders = GetComponentsInChildren<Collider2D>(true);
            restoreEnabled = new bool[flightColliders.Length];
            for (int i = 0; i < flightColliders.Length; i++)
            {
                var collider = flightColliders[i];
                restoreEnabled[i] = collider.enabled || (collider.gameObject == gameObject && !collider.isTrigger);
                collider.enabled = false;
            }
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.gravityScale = 0f;
            rb.velocity = Vector2.zero;
            rb.angularVelocity = 0f;
            phase = Flight.Outward;
            Plugin.Log?.LogInfo($"[回旋镖] {item.id} 掷出，去程 {spec.OutSpeed:0}，回程 {spec.BackSpeed:0}，原点 {launchPosition}");
            return true;
        }

        internal void TrackFlightForClient(BoomerangFlightSync.HostFlight flight)
        {
            clientFlight = flight;
            flight.Start(item, outward * (spec.OutSpeed * Time.timeScale), spin * Time.timeScale);
        }

        private void FixedUpdate()
        {
            if (phase == Flight.Idle)
            {
                return;
            }
            if (NetSync.IsClient)
            {
                EndFlight(catchItem: false);
                return;
            }
            if (thrower == null || rb == null || item == null || item.transform.parent != null || item.condition <= 0f)
            {
                EndFlight(catchItem: false);
                return;
            }

            Vector2 start = rb.position;
            Vector2 step;
            float dt = Time.fixedDeltaTime;
            Flight previousPhase = phase;
            if (item.id == PikaId)
            {
                Vector2 playerPosition = thrower.transform.position;
                Vector2 measured = (playerPosition - lastOwnerPosition) / Mathf.Max(dt, 0.001f);
                Vector2 physics = thrower.rb != null ? thrower.rb.velocity : Vector2.zero;
                ownerVelocity = measured.sqrMagnitude > physics.sqrMagnitude ? measured : physics;
                lastOwnerPosition = playerPosition;
            }
            if (phase == Flight.Outward)
            {
                step = outward * (spec.OutSpeed * dt);
            }
            else
            {
                UpdatePikaCourse(start);
                float distance = spec.BackSpeed * dt;
                step = returnDirection * distance;
                if (wetReturn)
                {
                    returnTravel += distance;
                    float progress = Mathf.Clamp01(returnTravel / returnDistance);
                    float pastLaunch = Mathf.Max(0f, returnTravel - returnDistance) / spec.BackSpeed;
                    float drop = WetMissOffset * progress * (0.35f + 0.65f * progress) +
                        pastLaunch * (0.8f + 0.7f * pastLaunch);
                    step += Vector2.down * (drop - wetDrop);
                    wetDrop = drop;
                }
            }

            rb.rotation += spin * dt;
            Advance(start, step);
            if (clientFlight != null)
            {
                bool turned = phase != previousPhase;
                // On a turn the last movement was outward, so advertise the new return velocity immediately.
                Vector2 velocity = turned ? returnDirection * spec.BackSpeed : (rb.position - start) / dt;
                clientFlight.Tick(item, phase == Flight.Outward, velocity * Time.timeScale, spin * Time.timeScale, turned);
            }
        }

        private void Advance(Vector2 start, Vector2 step)
        {
            Vector2 end = start + step;
            bool blocked = FindImpact(start, step, phase == Flight.Outward, out var impact);
            bool hitWall = blocked && StopsFlight(impact.collider);
            if (blocked)
            {
                end = start + step.normalized * Mathf.Max(0f, impact.distance - WallSkin);
            }

            MoveAndCollect(start, end, step.normalized, blocked ? impact.collider : null);
            if (hitWall)
            {
                HitWall(impact, step.normalized);
            }
            if (item.condition <= 0f)
            {
                EndFlight(catchItem: false);
                return;
            }
            if (phase == Flight.Return && TryCatchAlong(start, end))
            {
                return;
            }
            if (blocked)
            {
                if (phase == Flight.Outward)
                {
                    Wear();
                    if (item.condition <= 0f)
                    {
                        EndFlight(catchItem: false);
                    }
                    else if (hitWall && Vector2.Distance(start, launchPosition) + impact.distance <= ShortThrowDistance)
                    {
                        EndFlight(catchItem: true);
                    }
                    else
                    {
                        BeginReturn(hitWall);
                    }
                }
                else if (Time.fixedTime >= protectedUntil)
                {
                    EndFlight(catchItem: false);
                }
                else
                {
                    // 保护期只沿表面滑开。两面都堵住时保持位置，继续检测接触。
                    Vector2 remaining = start + step - end;
                    Vector2 slide = remaining - impact.normal * Vector2.Dot(remaining, impact.normal);
                    if (slide.sqrMagnitude > 0.0001f)
                    {
                        Vector2 slideEnd = end + slide;
                        bool hitSide = FindImpact(end, slide, false, out var side);
                        if (hitSide)
                        {
                            slideEnd = end + slide.normalized * Mathf.Max(0f, side.distance - WallSkin);
                        }
                        MoveAndCollect(end, slideEnd, slide.normalized, hitSide ? side.collider : null);
                        if (hitSide)
                        {
                            HitWall(side, slide.normalized);
                        }
                        TryCatchAlong(end, slideEnd);
                    }
                }
            }
        }

        private bool TryCatchAlong(Vector2 start, Vector2 end)
        {
            if (!thrower.conscious || item.condition <= 0f ||
                !TryCatchContact(CatchRegion(thrower), start, end, out var contact, out var center) ||
                !HasClearPath(contact, center))
            {
                return false;
            }
            EndFlight(catchItem: true);
            return true;
        }

        private static Rect CatchRegion(Body body)
        {
            Vector2 root = body.transform.position;
            Vector2 chest = LimbPosition(body, Body.LimbNum.UpTorso, root + Vector2.up * 0.65f);
            Vector2 front = LimbPosition(body, Body.LimbNum.LegF, root + Vector2.down * 0.65f);
            Vector2 back = LimbPosition(body, Body.LimbNum.LegB, front);
            Vector2 thigh = (front + back) * 0.5f;
            return Rect.MinMaxRect(Mathf.Min(chest.x, thigh.x) - CatchPadding,
                Mathf.Min(chest.y, thigh.y) - CatchBottomPadding, Mathf.Max(chest.x, thigh.x) + CatchPadding,
                Mathf.Max(chest.y, thigh.y) + 0.35f);
        }

        private static Vector2 LimbPosition(Body body, Body.LimbNum index, Vector2 fallback)
        {
            int i = (int)index;
            if (body.limbs == null || i >= body.limbs.Length || body.limbs[i] == null || body.limbs[i].dismembered)
            {
                return fallback;
            }
            return body.limbs[i].transform.position;
        }

        private static bool TryCatchContact(Rect area, Vector2 start, Vector2 end, out Vector2 point, out Vector2 center)
        {
            Vector2 step = end - start;
            float first = 0f, last = 1f;
            center = area.center;
            point = default;
            if (!ClipCatchAxis(start.x, step.x, area.xMin, area.xMax, ref first, ref last) ||
                !ClipCatchAxis(start.y, step.y, area.yMin, area.yMax, ref first, ref last))
            {
                return false;
            }
            point = NearestPoint(start + step * first, start + step * last, center);
            return true;
        }

        private static bool ClipCatchAxis(float start, float step, float low, float high, ref float first, ref float last)
        {
            if (Mathf.Abs(step) < 0.00001f)
            {
                return start >= low && start <= high;
            }
            float a = (low - start) / step;
            float b = (high - start) / step;
            first = Mathf.Max(first, Mathf.Min(a, b));
            last = Mathf.Min(last, Mathf.Max(a, b));
            return first <= last;
        }

        private void BeginReturn(bool hitWall)
        {
            phase = Flight.Return;
            protectedUntil = Time.fixedTime + (hitWall ? WallGrace : 0f);
            wetReturn = !spec.IgnoreWet && item.isWet;
            Vector2 back = launchPosition - rb.position;
            returnDirection = back.sqrMagnitude > 0.0001f ? back.normalized : -outward;
            returnDistance = Mathf.Max(ShortThrowDistance, back.magnitude);
            returnTravel = 0f;
            wetDrop = 0f;
            pikaTurnsLeft = 0;
            if (item.id == PikaId && thrower.conscious)
            {
                Vector2 target = PikaTarget(rb.position);
                Vector2 aim = target - rb.position;
                if (aim.sqrMagnitude > 0.01f)
                {
                    returnDirection = aim.normalized;
                    pikaTurnsLeft = 2;
                    nextPikaCheck = Time.fixedTime + PikaCheckInterval;
                }
            }
            spin = -spin;
            Plugin.Log?.LogDebug($"[回旋镖] {item.id} 碰墙回程，方向 {returnDirection}，潮湿={wetReturn}");
        }

        private Vector2 PikaTarget(Vector2 start)
        {
            Vector2 center = CatchRegion(thrower).center;
            float leadTime = Mathf.Min(0.12f, Vector2.Distance(start, center) / spec.BackSpeed * 0.3f);
            return center + (ownerVelocity.sqrMagnitude <= PikaMaxTrackSpeed * PikaMaxTrackSpeed
                ? ownerVelocity * leadTime : Vector2.zero);
        }

        private void UpdatePikaCourse(Vector2 start)
        {
            if (pikaTurnsLeft <= 0 || Time.fixedTime < nextPikaCheck || !thrower.conscious)
            {
                return;
            }
            nextPikaCheck = Time.fixedTime + PikaCheckInterval;
            Vector2 target = PikaTarget(start) - start;
            float angle = Vector2.Angle(returnDirection, target);
            if (ownerVelocity.sqrMagnitude <= PikaMaxTrackSpeed * PikaMaxTrackSpeed &&
                target.sqrMagnitude >= PikaNoTurnDistance * PikaNoTurnDistance && angle >= 9f && angle <= 68f)
            {
                returnDirection = target.normalized;
                pikaTurnsLeft--;
            }
        }

        private static ContactFilter2D ContactFilter(int layerMask)
        {
            var filter = new ContactFilter2D { useTriggers = true };
            filter.SetLayerMask(layerMask);
            return filter;
        }

        private static bool IsWall(Collider2D collider)
        {
            return collider != null && !collider.isTrigger &&
                collider.CompareTag("BlockGround");
        }

        private static BuildingEntity BuildingAt(Collider2D collider)
        {
            return collider != null ? collider.GetComponentInParent<BuildingEntity>() : null;
        }

        private static Body BodyAt(Collider2D collider)
        {
            if (collider == null)
            {
                return null;
            }
            var limb = collider.GetComponentInParent<Limb>(true);
            return limb != null && limb.body != null ? limb.body : collider.GetComponentInParent<Body>(true);
        }

        private static bool StopsFlight(Collider2D collider)
        {
            if (IsWall(collider))
            {
                return true;
            }
            // 描述层上的植物/动物可受击。地面碰撞层的实体建筑也会挡住飞行。
            return collider != null && !collider.isTrigger &&
                collider.gameObject.layer == GroundLayer &&
                BodyAt(collider) == null && collider.GetComponentInParent<Item>() == null;
        }

        internal static float ClearFlightDistance(Vector2 start, Vector2 direction, float distance, List<RaycastHit2D> hits)
        {
            if (distance <= 0f) return 0f;
            Physics2D.CircleCast(start, FlightRadius, direction, ContactFilter(WorldMask), hits, distance);
            foreach (var hit in hits)
                if (StopsFlight(hit.collider)) distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - WallSkin));
            return distance;
        }

        internal static Vector2 LimitReturnPreview(Body owner, Vector2 from, Vector2 to)
        {
            if (owner == null || !owner.conscious) return to;
            Rect catchRegion = CatchRegion(owner);
            if (Vector2.Dot(catchRegion.center - from, to - from) <= 0f) return to;
            return TryCatchContact(catchRegion, from, to, out var contact, out _) ? contact : to;
        }

        private bool FindImpact(Vector2 start, Vector2 step, bool outgoing, out RaycastHit2D closest)
        {
            closest = default;
            if (step.sqrMagnitude <= 0.0000001f)
            {
                return false;
            }
            Physics2D.CircleCast(start, FlightRadius, step.normalized, ContactFilter(FlightMask), contacts, step.magnitude);
            float nearest = float.PositiveInfinity;
            foreach (var hit in contacts)
            {
                if (hit.distance < nearest && (StopsFlight(hit.collider) || (outgoing && StopsOutwardFlight(hit.collider))))
                {
                    nearest = hit.distance;
                    closest = hit;
                }
            }
            return closest.collider != null;
        }

        private bool StopsOutwardFlight(Collider2D collider)
        {
            var body = BodyAt(collider);
            if (BoomerangNetwork.IsPlayer(body))
            {
                return body != thrower && BoomerangNetwork.CanAttackPlayer(thrower, body);
            }
            var building = BuildingAt(collider);
            return CanDamage(building) && building.animal;
        }

        private void MoveAndCollect(Vector2 start, Vector2 end, Vector2 direction, Collider2D wall)
        {
            // contacts 是本段上一条扫掠的结果。墙后的碰撞和掉落物不参与结算。
            float travelled = Vector2.Distance(start, end);
            if (wall != null || travelled > 0.0003f)
            {
                foreach (var hit in contacts)
                {
                    if (hit.collider != wall && hit.distance > travelled + 0.001f)
                    {
                        continue;
                    }
                    if (hit.collider != null)
                    {
                        ArmMine(hit.collider.GetComponentInParent<MineScript>());
                        var looseCone = hit.collider.GetComponentInParent<ThrowableStalactiteItem>();
                        if (looseCone != null && damagedCones.Add(looseCone) &&
                            looseCone.TakeDamageInItemForm(spec.Structural, hit.point, direction))
                        {
                            Wear();
                            if (item.condition <= 0f) break;
                            continue;
                        }
                    }
                    var body = BodyAt(hit.collider);
                    bool isPlayer = BoomerangNetwork.IsPlayer(body);
                    var building = isPlayer ? null : BuildingAt(hit.collider);
                    if (CanDamage(building) && damaged.Add(building))
                    {
                        HitBuilding(building, hit, direction, spec.Damage, spec.Structural);
                        if (hit.collider != wall || phase != Flight.Outward)
                        {
                            Wear();
                        }
                    }
                    else if (building == null && body != null && body != thrower &&
                        (!isPlayer || (phase == Flight.Outward && BoomerangNetwork.CanAttackPlayer(thrower, body))) &&
                        damagedBodies.Add(body))
                    {
                        HitBody(body, hit, direction, isPlayer);
                        if (hit.collider != wall || phase != Flight.Outward)
                        {
                            Wear();
                        }
                    }
                    if (item.condition <= 0f)
                    {
                        break;
                    }
                }
            }

            rb.position = end;
            if (travelled > 0.0003f && item.condition > 0f)
            {
                CollectNearby(start, end, travelled);
            }
            // 去回程都在收到的同一物理步随动，且不继承镖的旋转。
            foreach (var load in carried)
            {
                load.Move(end);
            }
        }

        private void CollectNearby(Vector2 start, Vector2 end, float distance)
        {
            Physics2D.CircleCast(start, AttractRadius, (end - start) / distance, ContactFilter(ItemMask), pickups, distance);
            foreach (var hit in pickups)
            {
                var other = hit.collider != null ? hit.collider.GetComponentInParent<Item>() : null;
                if (other == null || other == item || other.transform.parent != null ||
                    other.rb == null || !other.rb.simulated || other.Stats.HasTag("noautopickup") ||
                    (other.TryGetComponent<BoomerangItem>(out var otherBoomerang) && otherBoomerang.phase != Flight.Idle))
                {
                    continue;
                }

                Vector2 position = other.transform.position;
                Vector2 onPath = NearestPoint(start, end, position);
                if (!HasClearPath(onPath, position))
                {
                    continue;
                }

                carried.Add(new CarriedItem(other));
            }
        }

        private bool HasClearPath(Vector2 start, Vector2 end)
        {
            Vector2 offset = end - start;
            if (offset.sqrMagnitude <= 0.0001f)
            {
                return true;
            }
            Physics2D.Raycast(start, offset.normalized, ContactFilter(WorldMask), pickupOcclusion, offset.magnitude);
            return !pickupOcclusion.Exists(hit => StopsFlight(hit.collider));
        }

        private static Vector2 NearestPoint(Vector2 start, Vector2 end, Vector2 point)
        {
            Vector2 delta = end - start;
            return delta.sqrMagnitude > 0.000001f
                ? start + delta * Mathf.Clamp01(Vector2.Dot(point - start, delta) / delta.sqrMagnitude)
                : start;
        }

        private void Wear() => item.SetCondition(item.condition - 1f / spec.Durability);

        internal static void ArmMine(MineScript mine)
        {
            if (NetSync.IsClient || mine == null || MinePressed == null || MineExploded == null ||
                (bool)MinePressed.GetValue(mine) || (bool)MineExploded.GetValue(mine))
            {
                return;
            }
            mine.timeSincePressed = 0f;
            MinePressed.SetValue(mine, true);
            ShowMinePress(mine);
            Vector2 position = mine.transform.position;
            Sound.Play("mine", position);
            BoomerangNetwork.ReportImpact(position, 0f, "mine", mine: true);
        }

        internal static void ShowMinePress(MineScript mine)
        {
            if (mine != null && mine.pressedSprite != null && mine.TryGetComponent<SpriteRenderer>(out var renderer))
            {
                renderer.sprite = mine.pressedSprite;
            }
        }

        private void HitWall(RaycastHit2D hit, Vector2 direction)
        {
            if (IsWall(hit.collider))
            {
                WorldGeneration world = WorldGeneration.world;
                if (world != null && world.worldExists && TryFindImpactTile(world, hit, direction, out var tile))
                {
                    if (damagedTiles.Add(tile))
                    {
                        string sound = world.GetBlockInfo(world.GetBlock(tile)).hitsound;
                        BoomerangBreakEffects.DamageTile(world, tile, spec.Structural);
                        ShowDamage(hit.point, spec.Structural);
                        BoomerangNetwork.ReportImpact(hit.point, spec.Structural, sound);
                    }
                    return;
                }
            }
            if (!CanDamage(BuildingAt(hit.collider)) && wallSounds.Add(hit.collider))
            {
                Sound.Play("footstep/Rock/11", hit.point, volume: 0.65f);
                BoomerangNetwork.ReportImpact(hit.point, 0f, "footstep/Rock/11");
            }
        }

        private void HitBody(Body body, RaycastHit2D hit, Vector2 direction, bool isPlayer)
        {
            var limb = hit.collider.GetComponentInParent<Limb>();
            if (limb == null && body.limbs != null && body.limbs.Length > 1)
            {
                limb = body.limbs[(int)Body.LimbNum.UpTorso];
            }
            if (limb == null)
            {
                return;
            }

            float damage;
            if (isPlayer)
            {
                damage = BoomerangNetwork.DamagePlayer(thrower, limb, item, spec.Damage);
            }
            else
            {
                float armor = Mathf.Max(0.1f, limb.GetArmorReduction());
                damage = spec.Damage / armor;
                limb.skinHealth -= damage;
                limb.muscleHealth -= damage * 0.5f;
                limb.pain += spec.Damage * 0.4f;
                limb.bleedAmount += spec.Damage * 0.05f;
            }
            Push(hit.rigidbody ?? body.rb, direction, hit.point, 2f);
            ShowDamage(hit.point, damage);
            Sound.Play("bullethit", hit.point);
            BoomerangNetwork.ReportImpact(hit.point, damage, "bullethit");
        }

        private void EndFlight(bool catchItem)
        {
            if (phase == Flight.Idle)
            {
                return;
            }
            phase = Flight.Idle;
            Body owner = thrower;
            thrower = null;
            var client = clientFlight;
            clientFlight = null;

            if (rb != null)
            {
                rb.bodyType = originalBodyType;
                rb.collisionDetectionMode = originalDetection;
                rb.gravityScale = originalGravity;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
            for (int i = 0; i < flightColliders.Length; i++)
            {
                if (flightColliders[i] != null)
                {
                    flightColliders[i].enabled = restoreEnabled[i];
                }
            }

            var loot = carried.ToArray();
            carried.Clear();
            damaged.Clear();
            damagedBodies.Clear();
            damagedCones.Clear();
            damagedTiles.Clear();
            wallSounds.Clear();
            foreach (var load in loot)
            {
                load.Release();
            }

            try
            {
                if (catchItem && owner != null && owner.conscious && item != null && item.condition > 0f)
                    ReturnToOwner(owner, loot);
            }
            finally
            {
                client?.End(owner, item);
            }
        }

        private void ReturnToOwner(Body owner, CarriedItem[] loot)
        {
            if (owner.slots != null && throwSlot >= 0 && throwSlot < owner.slots.Length &&
                owner.slots[throwSlot] != null && owner.slots[throwSlot].canPickUp && owner.GetItem(throwSlot) == null)
            {
                owner.PickUpItem(item, throwSlot, force: true);
            }
            if (item != null && item.transform.parent == null)
            {
                owner.AutoPickUpItem(item);
            }
            foreach (var load in loot)
            {
                if (load.Item != null && load.Item.transform.parent == null)
                {
                    owner.AutoPickUpItem(load.Item);
                }
            }
        }

        private void OnDisable() => EndFlight(catchItem: false);

        private sealed class CarriedItem
        {
            internal readonly Item Item;
            private readonly Collider2D[] colliders;
            private readonly bool[] enabled;
            private readonly RigidbodyType2D bodyType;

            internal CarriedItem(Item item)
            {
                Item = item;
                colliders = Item.GetComponentsInChildren<Collider2D>(true);
                enabled = new bool[colliders.Length];
                for (int i = 0; i < colliders.Length; i++)
                {
                    enabled[i] = colliders[i].enabled;
                    colliders[i].enabled = false;
                }
                bodyType = item.rb.bodyType;
                // 原版 Item.Update 会按地图区块重新启用 simulated，随动期间用运动学刚体保持稳定。
                item.rb.bodyType = RigidbodyType2D.Kinematic;
                item.rb.velocity = Vector2.zero;
                item.rb.angularVelocity = 0f;
            }

            internal void Move(Vector2 position)
            {
                if (Item != null && Item.transform.parent == null && Item.rb != null)
                {
                    Item.rb.position = position;
                }
            }

            internal void Release()
            {
                if (Item == null)
                {
                    return;
                }
                if (Item.rb != null)
                {
                    Item.rb.bodyType = bodyType;
                    Item.rb.velocity = Vector2.zero;
                    Item.rb.angularVelocity = 0f;
                }
                for (int i = 0; i < colliders.Length; i++)
                {
                    if (colliders[i] != null)
                    {
                        colliders[i].enabled = enabled[i];
                    }
                }
            }
        }

        private static bool CanDamage(BuildingEntity building)
        {
            if (building == null || building.cantHit || building.indestructible || building.health <= 0f)
            {
                return false;
            }
            return !building.TryGetComponent<StalactiteDropper>(out _) ||
                (building.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic);
        }

        internal static void ShowDamage(Vector2 position, float damage)
        {
            if (damage > 0f && WorldGeneration.world != null && WorldGeneration.world.structureDamageGrad != null)
            {
                WorldGeneration.CreateDamageNumber(position, Mathf.Max(1, Mathf.RoundToInt(damage)));
            }
        }

        private static void Push(Rigidbody2D body, Vector2 direction, Vector2 position, float velocityChange)
        {
            if (body != null && body.simulated && body.bodyType == RigidbodyType2D.Dynamic)
            {
                body.AddForceAtPosition(direction * (body.mass * velocityChange), position, ForceMode2D.Impulse);
            }
        }

        private static void HitBuilding(BuildingEntity building, RaycastHit2D hit, Vector2 direction, float damage,
            float structural, AttackInfo attack = null)
        {
            ArmMine(building.GetComponent<MineScript>());
            var body = building.GetComponent<Rigidbody2D>();
            if (body != null && building.TryGetComponent<StalactiteDropper>(out _))
            {
                float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;
                body.velocity = new Vector2(side * UnityEngine.Random.Range(3f, 6f), Mathf.Max(0f, body.velocity.y) + 1f);
            }
            else if (building.animal)
            {
                Push(hit.rigidbody ?? body, direction, hit.point, 2.5f);
            }
            else
            {
                NudgeMovable(building, direction);
            }

            float dealt = building.animal ? damage : structural;
            float shown = Mathf.Min(building.health, dealt);
            ShowDamage(hit.point, shown);
            string hitSound = building.animal ? "animalhitsweet" : "drop";
            if (building.hitSound != null)
            {
                Sound.Play(building.hitSound, hit.point);
            }
            else
            {
                Sound.Play(hitSound, hit.point);
            }
            BoomerangNetwork.ReportImpact(hit.point, shown, hitSound);

            var breaking = building.health - dealt < 0.5f ? BoomerangBreakEffects.CaptureBuilding(building) : default;
            building.health -= dealt;
            BoomerangBreakEffects.ConfirmBuilding(breaking);
            if (building.animal)
            {
                building.gameObject.SendMessage("AnimalHit", dealt, SendMessageOptions.DontRequireReceiver);
                if (building.TryGetComponent<GuardScript>(out var guard))
                {
                    guard.hurtByPlayer = true;
                }
            }
            else if (attack != null)
            {
                building.gameObject.SendMessage("BuildingHit", attack, SendMessageOptions.DontRequireReceiver);
            }
        }

        internal static void NudgeMovable(BuildingEntity building, Vector2 direction, bool wakeOnly = false)
        {
            if (!building.TryGetComponent<Rigidbody2D>(out var body) || !body.simulated)
            {
                return;
            }
            // 物资箱进入场景或离开可见区时，原版会把可移动刚体暂时设为 Static。
            if (body.bodyType == RigidbodyType2D.Static && !building.requireGround &&
                (building.TryGetComponent<DamagingCrate>(out _) || building.TryGetComponent<Container>(out _)))
            {
                body.bodyType = RigidbodyType2D.Dynamic;
            }
            else if (wakeOnly)
            {
                return;
            }
            Push(body, direction, body.worldCenterOfMass, 0.8f);
        }

        internal static void MeleeAsTool(Body body, Item item)
        {
            if (body == null || item == null || !body.conscious || body.attackCooldown > 0f)
            {
                return;
            }
            Spec spec = SpecOf(item.id);
            var attack = new AttackInfo
            {
                damage = spec.Damage, structuralDamage = spec.Structural, attackCooldownMult = 0.9f,
                distance = MeleeDistance, knockBack = 200f, cooldown = 0.4f, staminaUse = 0.1f,
                swingSounds = new[] { "BSSwing1", "BSSwing2", "BSSwing3", "BSSwing4" },
                volume = 0.4f, rotateAmount = 12f, physicalSwing = true, doAttackAnim = true
            };

            int slot = body.handSlot;
            bool hit;
            var melee = new BoomerangMeleeBlockPatch.Swing(body);
            BoomerangMeleeBlockPatch.Swing previous = BoomerangMeleeBlockPatch.ActiveSwing;
            BoomerangMeleeBlockPatch.ActiveSwing = melee;
            try
            {
                hit = body.Attack(attack, slot);
            }
            finally
            {
                BoomerangMeleeBlockPatch.ActiveSwing = previous;
            }
            if (!NetSync.IsClient && (!hit || melee.EmptyTile) && body.attackCooldown > 0f)
            {
                hit = TryMeleeContact(body, slot, attack);
            }
            if (hit)
            {
                item.SetCondition(item.condition - 1f / spec.Durability);
            }
        }

        private static bool TryMeleeContact(Body body, int slot, AttackInfo attack)
        {
            WorldGeneration world = WorldGeneration.world;
            if (world == null || body.limbs == null || body.limbs.Length < 2 || body.limbs[1] == null ||
                body.slots == null || slot < 0 || slot >= body.slots.Length || body.slots[slot] == null)
            {
                return false;
            }

            Vector2 origin = body.limbs[1].transform.position;
            Vector2 aim = ((Vector2)body.targetLookPos - origin).normalized;
            if (aim.sqrMagnitude < 0.01f)
            {
                return false;
            }
            var hits = new List<RaycastHit2D>();
            Physics2D.CircleCast(origin, 0.32f, aim, ContactFilter(WorldMask), hits, attack.distance);

            float closest = float.PositiveInfinity;
            RaycastHit2D contact = default;
            foreach (var hit in hits)
            {
                if (hit.distance < closest && (StopsFlight(hit.collider) || CanDamage(BuildingAt(hit.collider))))
                {
                    closest = hit.distance;
                    contact = hit;
                }
            }
            if (contact.collider == null)
            {
                return false;
            }

            float bonusStrength = BonusStrength?.GetValue(body) is float bonus ? bonus : 0f;
            float strength = body.slots[slot].armPowerMult * (1f + bonusStrength * 0.166f) *
                (slot == 1 ? 0.75f : 1f) * (1f + body.skills.STRFrom10 * 0.0334f);
            var building = BuildingAt(contact.collider);
            if (CanDamage(building))
            {
                HitBuilding(building, contact, aim, attack.damage * strength, attack.structuralDamage * strength, attack);
                return true;
            }
            if (!IsWall(contact.collider) || !TryFindImpactTile(world, contact, aim, out var tile))
            {
                return false;
            }
            BoomerangBreakEffects.DamageTile(world, tile, attack.structuralDamage * strength);
            WorldGeneration.CreateDamageNumber(contact.point, (int)(attack.structuralDamage * strength));
            return true;
        }

        private static bool TryFindImpactTile(WorldGeneration world, RaycastHit2D contact, Vector2 aim, out Vector2Int tile)
        {
            // 边缘和对角接触时，用接触法线往实体内部取样，再选中确实有方块的格子。
            Vector2 inside = contact.point - contact.normal * 0.15f;
            Vector2 tangent = new Vector2(-contact.normal.y, contact.normal.x) * 0.18f;
            foreach (Vector2 sample in new[] { inside, inside + tangent, inside - tangent, inside + aim * 0.15f, contact.point + aim * 0.22f })
            {
                tile = world.WorldToBlockPos(sample);
                if (tile.x >= 0 && tile.y >= 0 && tile.x < world.width && tile.y < world.height && world.GetBlock(tile) != 0)
                {
                    return true;
                }
            }
            tile = default;
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.DamageBlock),
        new[] { typeof(Vector2), typeof(float), typeof(bool), typeof(bool) })]
    internal static class BoomerangMeleeBlockPatch
    {
        internal sealed class Swing
        {
            internal bool EmptyTile;
            internal readonly Body Owner;

            internal Swing(Body owner) => Owner = owner;
        }

        [ThreadStatic]
        internal static Swing ActiveSwing;

        [HarmonyPrefix]
        private static bool Prefix(WorldGeneration __instance, Vector2 pos)
        {
            if (ActiveSwing == null || __instance.GetBlock(pos) != 0)
            {
                return true;
            }
            // 原版射线碰到地形时会报命中，即使往前取到的格子是空气。
            ActiveSwing.EmptyTile = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.health), MethodType.Setter)]
    internal static class BoomerangMeleeHitPatch
    {
        [HarmonyPrefix]
        private static void Prefix(BuildingEntity __instance, float __0, out BoomerangBreakEffects.BuildingBreak __state)
        {
            __state = default;
            Body owner = BoomerangMeleeBlockPatch.ActiveSwing?.Owner;
            if (NetSync.IsClient || owner == null || __0 >= __instance.health)
            {
                return;
            }
            if (__0 < 0.5f)
                __state = BoomerangBreakEffects.CaptureBuilding(__instance);
            BoomerangItem.ArmMine(__instance.GetComponent<MineScript>());
            Vector2 point = __instance.transform.position;
            if (__instance.hitSound == null && !__instance.animal)
            {
                Sound.Play("drop", point);
            }
            if (!__instance.animal)
            {
                BoomerangItem.NudgeMovable(__instance, (point - (Vector2)owner.limbs[1].transform.position).normalized, wakeOnly: true);
            }
        }

        [HarmonyPostfix]
        private static void Postfix(BoomerangBreakEffects.BuildingBreak __state) =>
            BoomerangBreakEffects.ConfirmBuilding(__state);
    }


    /// <summary>投掷时记下是谁扔的。</summary>
    [HarmonyPatch(typeof(Body), nameof(Body.ThrowItem))]
    internal static class BoomerangThrowPatch
    {
        private struct ThrowState
        {
            internal Item Item;
            internal float Stamina, Power;
            internal Vector3 Grip;
            internal Vector2 Origin, Velocity, ThrowerVelocity;
        }

        [HarmonyPrefix]
        [HarmonyBefore("CasualtiesMP")]
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Body __instance, float __0, out ThrowState __state)
        {
            Item held = TetherHandRelease.HandItem(__instance, __instance.handSlot);
            __state = default;
            if (!RaisedThrowPose.Supports(held)) return true;
            if (NetSync.IsClient)
            {
                BoomerangFlightSync.RequestThrow(__instance, held, __0);
                return false;
            }

            Vector2 origin = RaisedThrowPose.Grip(__instance, held, __instance.handSlot);
            __state = new ThrowState
            {
                Item = held, Stamina = __instance.stamina, Power = __0, Grip = held.transform.localPosition,
                Origin = origin, ThrowerVelocity = __instance.rb.velocity,
            };
            Vector2? velocity = held.GetComponent<RaisedThrowPose>()?.LaunchVelocity;
            if (!velocity.HasValue && RaisedThrowPose.IsDropper(held))
                velocity = DropperThrowTrajectory.VelocityFromAim(__instance, held, origin, __0);
            held.transform.position = new Vector3(origin.x, origin.y, held.transform.position.z);
            __state.Velocity = velocity ?? __instance.ThrowVelocity(held, Mathf.Clamp01(__0));
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void Postfix(Body __instance, ThrowState __state)
        {
            if (__state.Item == null)
            {
                return;
            }

            var item = __state.Item;
            if (item.transform.parent != null)
            {
                item.transform.localPosition = __state.Grip;
                return;
            }

            Vector2 origin = __state.Origin;
            item.rb.position = origin;
            item.transform.position = new Vector3(origin.x, origin.y, item.transform.position.z);
            item.rb.velocity = __state.Velocity;
            __instance.rb.velocity = __state.ThrowerVelocity +
                (__state.ThrowerVelocity - __state.Velocity) * (0.25f * item.totalWeight);
            if (item.TryGetComponent<ThrowableStalactiteItem>(out var dropper))
                dropper.ArmFromPlayerThrow(__instance, __state.Power, __state.Velocity);
            if (item.TryGetComponent<BoomerangItem>(out var boomerang) && boomerang.OnThrown(__instance, item))
            {
                __instance.stamina += Mathf.Max(0f, __state.Stamina - __instance.stamina) * 0.8f;
                BoomerangNetwork.SendHealth(__instance);
            }
        }
    }
}
