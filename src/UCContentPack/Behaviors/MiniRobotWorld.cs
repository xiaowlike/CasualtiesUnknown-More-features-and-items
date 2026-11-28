using System.Collections.Generic;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class MiniRobotWorld
    {
        internal const string Id = "ucb_mini_war_robot";
        internal static readonly Vector2 HitSize = new Vector2(1.1f, 1.25f) * WarRobotArt.ModelScale;
        internal static readonly Vector2 HitOffset = Vector2.up * (HitSize.y * .5f);
        private static readonly int Terrain = LayerMask.GetMask("Ground");

        internal static void Install()
        {
            if (!WarRobotArt.Load()) return;
            using (BuildingEntityRegistry.BeginOwnerRegistration(Plugin.Guid))
            {
                BuildingEntityRegistry.Register(Id, new CustomBuildingEntityDefinition {
                    Name = "迷你战争机器人",
                    Description = "一台四足巡逻机器人，炮塔下方有装填指示灯。",
                    Sprite = WarRobotArt.Portrait,
                    RenderReferenceId = "turret",
                    HitSoundReferenceId = "turret",
                    Health = 300f,
                    Animal = true,
                    Metallic = true,
                    IgnoreBodyOptimize = true,
                    Layer = LayerMask.NameToLayer("Descriptor"),
                    AddRigidbody2D = true,
                    RigidbodyBodyType = RigidbodyType2D.Kinematic,
                    RigidbodyGravityScale = 0f,
                    ColliderSize = HitSize,
                    ColliderOffset = HitOffset,
                    RequireGround = false,
                    RandomFlip = false,
                    Placement = BuildingPlacementType.Floor,
                    SurfaceOffset = 0.025f,
                    GenerationStyle = BuildingGenerationStyle.Standard,
                    SpawnLayers = BuildingEntityRegistry.LayersToMask(2, 3, 4, 6, 10),
                    SpawnMinPerChunk = 0.05f,
                    SpawnMaxPerChunk = 0.08f,
                    PlaceCheck = CanPlace,
                    ConfigurePrefab = Configure
                });
            }
            SaveRegistry.RegisterWorldProvider(Id, new MiniRobotSave());
            MiniRobotNetwork.Install();
        }

        private static bool CanPlace(Vector2Int block)
        {
            WorldGeneration world = WorldGeneration.world;
            if (NetSync.IsClient || world == null || world.totalTrapRarity <= 0f) return false;
            Vector2 feet = world.BlockToWorldPos(block) + Vector2.up * 0.5f;
            var player = PlayerCamera.main?.body;
            if (player != null && feet.y >= player.transform.position.y - 5f) return false;
            if (world.totalTrapRarity < 1f && Random.value > world.totalTrapRarity) return false;
            // The sampler may land anywhere across the supporting block. Reserve its full width plus the hitbox.
            return Physics2D.OverlapBox(feet + HitOffset + Vector2.up * 0.04f,
                HitSize + Vector2.right, 0f, Terrain) == null;
        }

        internal static void Configure(GameObject go)
        {
            var collider = go.GetComponent<BoxCollider2D>();
            collider.size = HitSize;
            collider.offset = HitOffset;
            var body = go.GetComponent<Rigidbody2D>();
            body.freezeRotation = true;
            var renderer = go.GetComponent<SpriteRenderer>();
            renderer.color = new Color(1f, 1f, 1f, 0f);
            if (!go.TryGetComponent<MiniWarRobot>(out _)) go.AddComponent<MiniWarRobot>();
            if (!go.TryGetComponent<MiniRobotEntity>(out _)) go.AddComponent<MiniRobotEntity>();
        }
    }

    internal sealed class MiniRobotEntity : MonoBehaviour
    {
        internal static readonly HashSet<MiniRobotEntity> Active = new HashSet<MiniRobotEntity>();
        internal MiniWarRobot Robot { get; private set; }
        private bool dropped;
        private float nextState;
        private float nextReliablePose;
        private int poseSequence;
        private RobotPhase sentPhase;
        private int sentFacing;
        private int sentAmmo;

        private void Awake() => Robot = GetComponent<MiniWarRobot>();
        private void OnEnable() => Active.Add(this);
        private void OnDisable() => Active.Remove(this);

        // Native melee also sends AnimalHit after applying damage through BuildingEntity.health.
        private void AnimalHit(float damage) { }

        // BuildingEntity.CheckDamage dispatches this once, only on actual lethal damage.
        private void AnimalDeath()
        {
            if (NetSync.IsClient || dropped || Robot == null) return;
            dropped = true;
            RobotCombat.DropLoot((Vector2)transform.position + MiniRobotWorld.HitOffset,
                Robot.UsesBuckshot, Robot.AmmoRemaining);
        }

        private void LateUpdate()
        {
            if (Robot == null || !NetSync.IsHost) return;
            float now = Time.unscaledTime;
            bool transition = poseSequence == 0 || sentPhase != Robot.Phase ||
                sentFacing != Robot.Facing || sentAmmo != Robot.AmmoRemaining;
            if (now < nextState) return;
            bool reliable = transition || now >= nextReliablePose;
            nextState = now + MiniRobotNetwork.PoseInterval;
            if (!MiniRobotNetwork.Publish(Robot, poseSequence + 1, reliable)) return;
            poseSequence++;
            sentPhase = Robot.Phase;
            sentFacing = Robot.Facing;
            sentAmmo = Robot.AmmoRemaining;
            if (reliable) nextReliablePose = now + 1.2f;
        }
    }
}
