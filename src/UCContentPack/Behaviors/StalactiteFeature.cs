using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 下坠物（钟乳石、冰锥、碎颅者、落盖菇）拾取、右键摘取、动量投掷伤害、
    /// 原版碰撞体积复刻、真实角度插墙、挖墙/父级掉落连锁脱落、空中对撞挤开功能。
    /// </summary>
    internal static class StalactiteFeature
    {
        internal sealed class DropperSpec
        {
            internal readonly string ItemId;
            internal readonly string PegBuildingId;
            internal readonly string ResourceId;
            internal readonly string PayloadName;
            internal readonly string BreakSound;
            internal readonly string FallbackNameZh;
            internal readonly string FallbackNameEn;
            internal readonly string FallbackDescZh;
            internal readonly string FallbackDescEn;
            internal readonly bool CanStick;
            internal readonly float DefaultHealth;
            internal readonly float CarryWeight;
            internal readonly string BreakLootId;
            internal readonly int BreakLootCount;

            internal GameObject VanillaPrefab;
            internal Sprite ExtractedSprite;
            internal string SourceBuildingId;
            internal string ExtractedDesc;
            internal float ExtractedHealth;
            internal float NormalizedScale = 1f;
            internal float DropMass;

            internal DropperSpec(
                string itemId,
                string pegBuildingId,
                string resourceId, string payloadName, string breakSound,
                string fallbackNameZh,
                string fallbackNameEn,
                string fallbackDescZh,
                string fallbackDescEn,
                bool canStick,
                float defaultHealth,
                float carryWeight,
                string breakLootId = null,
                int breakLootCount = 0)
            {
                ItemId = itemId;
                PegBuildingId = pegBuildingId;
                ResourceId = resourceId;
                PayloadName = payloadName;
                BreakSound = breakSound;
                FallbackNameZh = fallbackNameZh;
                FallbackNameEn = fallbackNameEn;
                FallbackDescZh = fallbackDescZh;
                FallbackDescEn = fallbackDescEn;
                CanStick = canStick;
                DefaultHealth = defaultHealth;
                ExtractedHealth = defaultHealth;
                CarryWeight = carryWeight;
                BreakLootId = breakLootId;
                BreakLootCount = breakLootCount;
            }

        }

        internal static readonly DropperSpec[] Specs =
        {
            new DropperSpec("uca_drop_icicle", "uca_peg_icicle", "icestalactite", null, "glass",
                "冰锥", "Icicle", "似乎松散地连接在洞顶上。", "It seems loosely connected to the ceiling.", true, 100f, 0.2f),
            new DropperSpec("uca_drop_stalactite", "uca_peg_stalactite", "stalactite", null, "footstep/Rock/11",
                "钟乳石", "Stalactite", "似乎松散地连接在洞顶上。", "It seems loosely connected to the ceiling.", true, 200f, 0.4f),
            new DropperSpec("uca_drop_skullcrusher", null, "skullcrusher", null, "footstep/Rock/11",
                "碎颅者", "Skullcrusher", "可能会让你头疼。", "Might give you a headache.", false, 800f, 1.2f, "scrapmetal", 1),
            new DropperSpec("uca_drop_dropcap", null, "mushroomdropper", "mushroomdropperpayload", "mushroombounce",
                "落盖菇", "Dropcap", "从高处坠落的菌盖。", "A mushroom cap that drops from above.", false, 100f, 0.3f, "funguschunk", 3),
        };

        private static readonly Dictionary<string, DropperSpec> ByItemId =
            new Dictionary<string, DropperSpec>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, DropperSpec> BySourceBuildingId =
            new Dictionary<string, DropperSpec>(StringComparer.OrdinalIgnoreCase);

        private static bool installed;

        internal static DropperSpec StalactiteSpec => Specs[1];
        internal static DropperSpec IcicleSpec => Specs[0];

        internal static void Install()
        {
            if (installed)
            {
                return;
            }
            installed = true;

            ScanVanillaPrefabs();
            RegisterAllItemsAndPegs();
            ExpBoxItems.Invalidate();
        }

        internal static bool TryGetByItemId(string itemId, out DropperSpec spec)
        {
            spec = null;
            return !string.IsNullOrEmpty(itemId) && ByItemId.TryGetValue(itemId, out spec);
        }

        internal static DropperSpec ResolveForBuilding(BuildingEntity entity)
        {
            if (entity == null)
            {
                return null;
            }

            if (entity.TryGetComponent<WedgedStalactiteController>(out var ctrl))
            {
                return ctrl.Spec;
            }

            if (!string.IsNullOrEmpty(entity.id) && BySourceBuildingId.TryGetValue(entity.id, out var exact))
            {
                return exact;
            }

            return null;
        }

        private static void ScanVanillaPrefabs()
        {
            foreach (var spec in Specs)
            {
                var resource = Resources.Load<GameObject>(spec.ResourceId);
                var prefab = spec.PayloadName == null ? resource : resource?.transform.Find(spec.PayloadName)?.gameObject;
                if (prefab == null || !prefab.TryGetComponent<BuildingEntity>(out var building) ||
                    !prefab.TryGetComponent<StalactiteDropper>(out _) ||
                    !prefab.TryGetComponent<SpriteRenderer>(out var renderer) || renderer.sprite == null)
                {
                    Plugin.Log?.LogWarning($"[下坠物] 无法加载原版资源 {spec.ResourceId}/{spec.PayloadName}");
                    continue;
                }
                spec.VanillaPrefab = prefab;
                spec.ExtractedSprite = renderer.sprite;
                spec.SourceBuildingId = building.id;
                spec.ExtractedDesc = building.description;
                spec.ExtractedHealth = building.health > 0f ? building.health : spec.DefaultHealth;
                spec.DropMass = prefab.GetComponent<StalactiteDropper>().dropMass;
                if (!string.IsNullOrEmpty(building.id))
                {
                    BySourceBuildingId[building.id] = spec;
                }
                Plugin.Log?.LogInfo($"[下坠物] {spec.ItemId} <- {prefab.name}/{renderer.sprite.name}, HP={spec.ExtractedHealth:0}");
            }

            var ice = IcicleSpec.ExtractedSprite;
            var rock = StalactiteSpec.ExtractedSprite;
            if (ice != null && rock != null)
            {
                Vector2 from = ice.bounds.size;
                Vector2 to = rock.bounds.size;
                IcicleSpec.NormalizedScale = Mathf.Clamp(Mathf.Max(to.x, to.y) / Mathf.Max(from.x, from.y), 0.25f, 2.5f);
            }
        }

        internal static Item SpawnLoose(DropperSpec spec, Vector3 position, float angle, float health)
        {
            if (spec == null || health <= 0f)
            {
                return null;
            }
            var go = Utils.Create(spec.ItemId, position, angle);
            var item = go != null ? go.GetComponent<Item>() : null;
            if (item == null)
            {
                if (go != null) UnityEngine.Object.Destroy(go);
                return null;
            }
            item.SetCondition(Mathf.Clamp01(health / spec.ExtractedHealth));
            return item;
        }

        internal static string PlayHit(DropperSpec spec, Vector2 point)
        {
            var clip = spec.VanillaPrefab != null ? spec.VanillaPrefab.GetComponent<BuildingEntity>()?.hitSound : null;
            if (clip != null)
            {
                Sound.Play(clip, point);
                return clip.name;
            }
            Sound.Play(spec.BreakSound, point);
            return spec.BreakSound;
        }

        internal static void PlayBreak(DropperSpec spec, SpriteRenderer renderer, Vector2 point)
        {
            if (renderer != null && renderer.sprite != null)
            {
                BuildingEntity.CreateBreakParticle(renderer);
            }
            Sound.Play(spec.BreakSound, point);
            BoomerangNetwork.ReportImpact(point, 0f, spec.BreakSound);
        }

        internal static void DropItemFormLoot(DropperSpec spec, Vector2 point)
        {
            for (int i = 0; i < spec.BreakLootCount; i++)
            {
                var drop = Utils.Create(spec.BreakLootId, point, UnityEngine.Random.Range(0f, 360f));
                if (drop == null) continue;
                if (drop.TryGetComponent<Rigidbody2D>(out var body))
                    body.velocity = new Vector2(UnityEngine.Random.Range(-3f, 3f), UnityEngine.Random.Range(2f, 4f));
            }
        }

        private static void RegisterAllItemsAndPegs()
        {
            using (ItemRegistry.BeginOwnerRegistration("uc.contentpack/a"))
            {
                foreach (var spec in Specs)
                {
                    ByItemId[spec.ItemId] = spec;
                    Sprite icon = spec.ExtractedSprite ?? CreateFallbackConeSprite();

                    bool zh = LocalizedText.IsChinese();
                    string displayName = zh ? spec.FallbackNameZh : spec.FallbackNameEn;
                    string displayDesc = !string.IsNullOrWhiteSpace(spec.ExtractedDesc)
                        ? spec.ExtractedDesc
                        : (zh ? spec.FallbackDescZh : spec.FallbackDescEn);

                    var info = new CustomItemInfo
                    {
                        fullName = displayName,
                        description = displayDesc,
                        category = "custom",          // 标签类型：其他
                        weight = spec.CarryWeight,
                        value = 2,
                        slotRotation = 90f,           // 手持横过来（+90度），尖端朝向玩家面朝方向
                        tags = string.Empty,
                        rec = new Recognition(0),     // 无辨识难度
                        destroyAtZeroCondition = true,
                        decayMinutes = 0f,            // 无腐败
                        scaleWeightWithCondition = false,
                        combineable = false,
                        usable = false,
                        usableOnLimb = false,
                        usableWithLMB = false,
                        onlyHoldInHands = false,      // 可放进容器
                        Icon = icon,
                        SpriteScale = spec.NormalizedScale,
                        InventoryIconScale = 1f,
                        SpawnFrequency = 0,           // 不可从任何箱子开出
                        DropPool = DropPool.None,
                    };

                    info.AddSpawnComponent(typeof(ThrowableStalactiteItem));
                    ItemRegistry.Register(spec.ItemId, info, icon);

                    QueueLocale(spec.ItemId, spec);

                    if (spec.CanStick && !string.IsNullOrEmpty(spec.PegBuildingId))
                    {
                        RegisterPegBuilding(spec, icon, displayName, displayDesc);
                    }
                }
            }
        }

        private static void QueueLocale(string id, DropperSpec spec)
        {
            string zhDesc = !string.IsNullOrWhiteSpace(spec.ExtractedDesc) ? spec.ExtractedDesc : spec.FallbackDescZh;
            string enDesc = !string.IsNullOrWhiteSpace(spec.ExtractedDesc) ? spec.ExtractedDesc : spec.FallbackDescEn;

            AddPendingLocale("zh-CN", id, spec.FallbackNameZh);
            AddPendingLocale("zh-CN", id + "dsc", zhDesc);
            AddPendingLocale("EN", id, spec.FallbackNameEn);
            AddPendingLocale("EN", id + "dsc", enDesc);
        }

        private static void AddPendingLocale(string lang, string key, string val)
        {
            if (!ContentPackLoader.PendingLocales.TryGetValue(lang, out var dict))
            {
                dict = new Dictionary<string, string>(StringComparer.Ordinal);
                ContentPackLoader.PendingLocales[lang] = dict;
            }
            dict[key] = val;
        }

        private static void RegisterPegBuilding(DropperSpec spec, Sprite sprite, string name, string desc)
        {
            var def = new CustomBuildingEntityDefinition
            {
                Name = name,
                Description = desc,
                Sprite = sprite,
                Scale = Vector3.one * spec.NormalizedScale,
                SortingOrder = 4,
                Layer = LayerMask.NameToLayer("Ground"),
                Health = spec.ExtractedHealth,
                CantHit = false,
                RequireGround = false,
                Placement = BuildingPlacementType.Wall,
                RenderReferenceId = "stoneplant",
                ConfigurePrefab = go => ConfigureSolidColliderOnObject(go, spec),
                ConfigureInstance = go =>
                {
                    ConfigureSolidColliderOnObject(go, spec);
                    var controller = go.GetComponent<WedgedStalactiteController>() ?? go.AddComponent<WedgedStalactiteController>();
                    controller.Configure(spec);
                },
            };

            BuildingEntityRegistry.Register(spec.PegBuildingId, def);
        }

        internal static Collider2D ConfigureSolidColliderOnObject(GameObject targetGo, DropperSpec spec)
        {
            if (targetGo == null)
            {
                return null;
            }

            if (spec?.VanillaPrefab != null)
            {
                var vanillaPoly = spec.VanillaPrefab.GetComponentInChildren<PolygonCollider2D>(true);
                if (vanillaPoly != null && vanillaPoly.pathCount > 0)
                {
                    foreach (var oldBox in targetGo.GetComponents<BoxCollider2D>())
                    {
                        oldBox.enabled = false;
                    }

                    var poly = targetGo.GetComponent<PolygonCollider2D>() ?? targetGo.AddComponent<PolygonCollider2D>();
                    poly.enabled = true;
                    poly.isTrigger = false;
                    poly.sharedMaterial = vanillaPoly.sharedMaterial;
                    poly.offset = vanillaPoly.offset;
                    poly.pathCount = vanillaPoly.pathCount;
                    for (int i = 0; i < vanillaPoly.pathCount; i++)
                    {
                        poly.SetPath(i, vanillaPoly.GetPath(i));
                    }
                    return poly;
                }

                var vanillaCircle = spec.VanillaPrefab.GetComponent<CircleCollider2D>();
                if (vanillaCircle != null)
                {
                    foreach (var oldBox in targetGo.GetComponents<BoxCollider2D>()) oldBox.enabled = false;
                    var circle = targetGo.GetComponent<CircleCollider2D>() ?? targetGo.AddComponent<CircleCollider2D>();
                    circle.offset = vanillaCircle.offset;
                    circle.radius = vanillaCircle.radius;
                    circle.sharedMaterial = vanillaCircle.sharedMaterial;
                    return circle;
                }
            }

            var box = targetGo.GetComponent<BoxCollider2D>() ?? targetGo.AddComponent<BoxCollider2D>();
            box.enabled = true;
            box.isTrigger = false;
            var sr = targetGo.GetComponent<SpriteRenderer>();
            if (sr != null && sr.sprite != null)
            {
                Vector2 sz = sr.sprite.bounds.size;
                box.size = new Vector2(Mathf.Max(0.28f, sz.x * 0.75f), Mathf.Max(0.45f, sz.y * 0.85f));
            }
            else
            {
                box.size = new Vector2(0.35f, 0.85f);
            }
            return box;
        }

        /// <summary>
        /// 生成可攀爬、可受击的静态建筑，并保留原版锥体轮廓。
        /// </summary>
        internal static GameObject SpawnWedgedEntity(
            DropperSpec spec,
            Vector3 position,
            float angleDeg,
            Collider2D hostCollider,
            Vector2 tipAnchorWorld,
            float currentHealth)
        {
            if (spec == null || !spec.CanStick || currentHealth <= 0f)
            {
                return null;
            }
            var go = BuildingEntityRegistry.Spawn(spec.PegBuildingId, position, Quaternion.Euler(0f, 0f, angleDeg));
            if (go != null)
            {
                var ctrl = go.GetComponent<WedgedStalactiteController>() ?? go.AddComponent<WedgedStalactiteController>();
                ctrl.InitializeWedged(spec, hostCollider, tipAnchorWorld, currentHealth);
            }
            return go;
        }

        internal static void SyncVanillaDescriptions()
        {
            if (Locale.currentLang?.main == null)
            {
                return;
            }

            foreach (var spec in Specs)
            {
                if (string.IsNullOrEmpty(spec.SourceBuildingId))
                {
                    continue;
                }

                string srcId = spec.SourceBuildingId;
                // 只同步原版描述，名字严格保持各自准确的中文/英文名，防止 icestalactite 把钟乳石名字覆盖成冰锥
                if (Locale.currentLang.main.TryGetValue(srcId + "dsc", out string vDesc) && !string.IsNullOrWhiteSpace(vDesc))
                {
                    Locale.currentLang.main[spec.ItemId + "dsc"] = vDesc;
                    if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(spec.ItemId, out var info))
                    {
                        info.description = vDesc;
                    }
                }
            }
        }

        private static Sprite CreateFallbackConeSprite()
        {
            const int w = 16;
            const int h = 24;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float progress = y / (float)(h - 1);
                int halfWidth = Mathf.Max(1, Mathf.RoundToInt(progress * (w * 0.42f)));
                int cx = w / 2;
                for (int x = cx - halfWidth; x <= cx + halfWidth; x++)
                {
                    if (x >= 0 && x < w)
                    {
                        byte shade = (byte)Mathf.Clamp(115 + (x - cx) * 12, 80, 175);
                        pixels[y * w + x] = new Color32(shade, shade, (byte)(shade + 8), 255);
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 20f);
        }
    }

    /// <summary>
    /// 固定锥体保存剩余血量。拆除支撑后切回原版动态锥体。
    /// </summary>
    internal sealed class WedgedStalactiteController : MonoBehaviour
    {
        internal StalactiteFeature.DropperSpec Spec { get; private set; }
        internal bool IsWedged { get; private set; }

        private BuildingEntity building;
        private Vector2 tipAnchorWorld;
        private bool anchoredToParentPeg;
        private WedgedStalactiteController parentPeg;
        private Vector2 localAnchorOnParent;
        private Vector2Int anchoredWallTile;
        private bool hasWallTile;
        private float nextSupportCheck;
        private Collider2D worldSupport;

        internal BuildingEntity Building => building;

        internal void Configure(StalactiteFeature.DropperSpec spec)
        {
            Spec = spec;
            building = GetComponent<BuildingEntity>();
            if (building != null && spec.VanillaPrefab != null &&
                spec.VanillaPrefab.TryGetComponent<BuildingEntity>(out var native))
            {
                building.hitSound = native.hitSound;
            }
            IsWedged = true;
            gameObject.layer = LayerMask.NameToLayer("Ground");
            gameObject.tag = "Untagged";
            // 从存档或联机重新生成时，位置和方向可以恢复锥尖附近的地形支撑。
            tipAnchorWorld = transform.TransformPoint(Vector3.down * EstimateTip(spec));
            nextSupportCheck = Time.time + 0.35f;
        }

        private static float EstimateTip(StalactiteFeature.DropperSpec spec)
        {
            return spec.ExtractedSprite != null ? spec.ExtractedSprite.bounds.size.y * 0.46f : 0.45f;
        }

        internal void InitializeWedged(
            StalactiteFeature.DropperSpec spec,
            Collider2D hostCollider,
            Vector2 tipAnchor,
            float health)
        {
            Configure(spec);
            tipAnchorWorld = tipAnchor;
            worldSupport = hostCollider;
            if (building != null)
            {
                building.cantHit = false;
                building.indestructible = false;
                building.requireGround = false;
                building.health = Mathf.Min(health, spec.ExtractedHealth);
            }

            parentPeg = hostCollider != null ? hostCollider.GetComponentInParent<WedgedStalactiteController>() : null;
            if (parentPeg != null && parentPeg != this)
            {
                anchoredToParentPeg = true;
                localAnchorOnParent = parentPeg.transform.InverseTransformPoint(tipAnchor);
            }
            else
            {
                anchoredToParentPeg = false;
                var world = WorldGeneration.world;
                if (world != null && world.worldExists)
                {
                    anchoredWallTile = world.WorldToBlockPos(tipAnchor);
                    hasWallTile = anchoredWallTile.x >= 0 && anchoredWallTile.y >= 0 &&
                                  anchoredWallTile.x < world.width && anchoredWallTile.y < world.height &&
                                  world.GetBlock(anchoredWallTile) != 0;
                }
            }
        }

        internal Item Detach()
        {
            if (!IsWedged || NetSync.IsClient || building == null || building.health < 0.5f)
            {
                return null;
            }
            var item = StalactiteFeature.SpawnLoose(Spec, transform.position, transform.eulerAngles.z, building.health);
            if (item != null)
            {
                Retire();
            }
            return item;
        }

        internal void Break()
        {
            if (!IsWedged)
            {
                return;
            }
            StalactiteFeature.PlayBreak(Spec, GetComponent<SpriteRenderer>(), transform.position);
            Retire();
        }

        private void Retire()
        {
            IsWedged = false;
            foreach (var collider in GetComponentsInChildren<Collider2D>())
            {
                collider.enabled = false;
            }
            Destroy(gameObject);
        }

        private void Update()
        {
            if (!IsWedged || NetSync.IsClient || building == null || building.health < 0.5f)
            {
                return;
            }

            if (Time.time < nextSupportCheck)
            {
                return;
            }
            nextSupportCheck = Time.time + 0.06f;

            if (!HasValidSupport())
            {
                BeginNaturalFall();
            }
        }

        private bool HasValidSupport()
        {
            if (anchoredToParentPeg)
            {
                if (parentPeg == null || !parentPeg.IsWedged ||
                    (parentPeg.building != null && parentPeg.building.health <= 0f))
                {
                    return false;
                }

                Vector2 currentWorldAnchor = parentPeg.transform.TransformPoint(localAnchorOnParent);
                return Vector2.Distance(currentWorldAnchor, tipAnchorWorld) <= 0.35f;
            }

            var world = WorldGeneration.world;
            if (hasWallTile && world != null && world.worldExists)
            {
                return world.GetBlock(anchoredWallTile) != 0;
            }

            if (worldSupport != null && worldSupport.isActiveAndEnabled && !worldSupport.CompareTag("BlockGround"))
            {
                return worldSupport.OverlapPoint(tipAnchorWorld);
            }
            foreach (var col in Physics2D.OverlapCircleAll(tipAnchorWorld, 0.12f, LayerMask.GetMask("Ground")))
            {
                if (col != null && !col.isTrigger && !col.transform.IsChildOf(transform) && col.GetComponentInParent<Item>() == null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 墙壁被挖掉或父级钟乳石掉落时触发：
        /// 生成全新的动态原版下坠物（或带坠落伤害判定的实体），按新的钟乳石再次对玩家造成单次伤害+布娃娃。
        /// </summary>
        internal void BeginNaturalFall()
        {
            if (!IsWedged || Spec == null || building == null || building.health < 0.5f)
            {
                return;
            }

            float hp = building.health;
            if (Spec.VanillaPrefab != null)
            {
                GameObject falling = Instantiate(Spec.VanillaPrefab, transform.position, transform.rotation);
                falling.transform.localScale = Vector3.one * Spec.NormalizedScale;
                if (falling.TryGetComponent<BuildingEntity>(out var fallBuilding))
                {
                    fallBuilding.requireGround = false;
                    fallBuilding.health = hp;
                    var watcher = falling.AddComponent<DroppedStalactitePickupWatcher>();
                    watcher.Setup(fallBuilding, Spec);
                    watcher.MarkFallingFromWall();
                }
                Retire();
                return;
            }

            var item = StalactiteFeature.SpawnLoose(Spec, transform.position, transform.eulerAngles.z, hp);
            if (item != null)
            {
                if (item.TryGetComponent<ThrowableStalactiteItem>(out var throwable))
                {
                    throwable.ArmForNaturalFall();
                }
                Retire();
            }
        }
    }

    /// <summary>
    /// 挂在每一个下坠物 Item 上的运行时组件：
    ///   1. 拥有位于 Ground 层的子碰撞体 StalactiteWorldHull，使其在地上有真实碰撞体积、可被攻击破坏、不穿地板；
    ///   2. 从高处坠落砸中玩家时，按原版肢体伤害并进入布娃娃状态；
    ///   3. 拿在手上时横放（+90度），尖端朝向玩家面朝方向；
    ///   4. 蓄力投掷按动量（质量 × 速度）计算插墙（满蓄力 10 米内可稳定刺入），斜向上投掷有 0.15s 尾部擦地保护；
    ///   5. 命中地雷立即引爆；满蓄力命中怪物约 40 伤害，命中炮塔/老旧机械等场景实体约 120 伤害；
    ///   6. 两根飞行中的锥体空中相撞时互相挤开，绝不互相插在对方身上。
    /// </summary>
    public sealed class ThrowableStalactiteItem : MonoBehaviour
    {

        /// <summary>
        /// 插墙动量阈值（重量 0.4u × 速度 6.75f = 2.7f）。
        /// 纯按速度和动量计算，不写死距离。满蓄力投掷初速度约 19~22，飞出 10 米（约 33 世界单位）后速度仍在 8.5 以上，可稳定钉入。
        /// </summary>
        internal const float StickMomentumThreshold = 2.70f;
        internal const float RequiredPenetrationDepth = 0.20f;
        internal const float MinAttackAngleCos = 0.36f;

        /// <summary>出手最初 0.15 秒忽略尾部擦碰脚下地板。</summary>
        private const float LaunchFloorGraceTime = 0.15f;
        private const float WearPerDamage = 0.2f;

        internal const float MinDamageSpeed = 4.2f;
        internal const float FullChargeMonsterDamage = 40.0f;
        internal const float FullChargeStructureDamage = 120.0f;


        private static readonly int TerrainMask = LayerMask.GetMask("Ground", "Default");
        private static readonly int HitTargetMask = LayerMask.GetMask("Body", "Limb", "Descriptor", "Ground", "Default", "Item");

        internal float CurrentHealth => item != null && spec != null ? item.condition * spec.ExtractedHealth : 0f;
        private bool broken;

        private Item item;
        private Rigidbody2D rb;
        private Collider2D itemCollider;
        private GameObject worldHullObject;
        private Collider2D worldHullCollider;
        private StalactiteFeature.DropperSpec spec;

        private bool armedByPlayer;
        private BoomerangFlightSync.HostFlight clientFlight;
        private Body clientFlightOwner;
        private float clientFlightEnds;
        private bool naturalFallArmed;
        private bool dealtFallDamageThisDrop;
        private Body thrower;
        private Body ignoredBody;
        private float ignoreBodyUntil;
        private float armedAt;
        private float windSeed;
        private Vector2 lastVelocity;
        private Vector2 lastSafeWorldPos;
        private bool wasHeldInInventory;
        private float halfLength = 0.45f;
        private readonly HashSet<int> hitTargets = new HashSet<int>();

        private void Awake()
        {
            item = GetComponent<Item>();
            rb = GetComponent<Rigidbody2D>();
            if (item != null) StalactiteFeature.TryGetByItemId(item.id, out spec);
            EnsurePhysicalColliders();
            lastSafeWorldPos = transform.position;
        }

        private void Start()
        {
            EnsurePhysicalColliders();
            lastSafeWorldPos = transform.position;
        }

        /// <summary>
        /// 确保物品既保留 Item 层的拾取碰撞体，又拥有一个 Ground 层的实体碰撞体子物体（StalactiteWorldHull）。
        /// 这样它在地上与玩家有真实碰撞体积、绝不穿透地板、且能被武器攻击命中。
        /// </summary>
        private void EnsurePhysicalColliders()
        {
            int itemLayer = LayerMask.NameToLayer("Item");
            if (itemLayer >= 0 && gameObject.layer != itemLayer)
            {
                gameObject.layer = itemLayer;
            }

            if (spec == null && item != null)
            {
                StalactiteFeature.TryGetByItemId(item.id, out spec);
            }

            bool isLoose = transform.parent == null;
            if (spec != null && isLoose)
            {
                transform.localScale = Vector3.one * spec.NormalizedScale;
            }

            var sr = GetComponent<SpriteRenderer>();
            Vector2 spriteSize = new Vector2(0.35f, 0.85f);
            if (sr != null && sr.sprite != null)
            {
                spriteSize = sr.sprite.bounds.size;
                halfLength = Mathf.Max(0.22f, spriteSize.y * 0.46f * (spec != null ? spec.NormalizedScale : 1f));
            }

            // 1. 根物体上的 Item 碰撞体（绝不销毁，供 PlayerCamera 悬停、拾取和容器管理）
            itemCollider = GetComponent<Collider2D>();
            if (itemCollider == null)
            {
                var box = gameObject.AddComponent<BoxCollider2D>();
                box.size = new Vector2(Mathf.Max(0.25f, spriteSize.x * 0.75f), Mathf.Max(0.42f, spriteSize.y * 0.85f));
                itemCollider = box;
            }
            itemCollider.isTrigger = false;
            if (isLoose)
            {
                itemCollider.enabled = true;
            }

            // 2. 子物体上的 Ground 层实体碰撞体（复刻原版 PolygonCollider2D 碰撞体积，挡人、防穿地、可受击）
            if (worldHullObject == null)
            {
                Transform existing = transform.Find("StalactiteWorldHull");
                if (existing != null)
                {
                    worldHullObject = existing.gameObject;
                }
                else
                {
                    worldHullObject = new GameObject("StalactiteWorldHull");
                    worldHullObject.transform.SetParent(transform, false);
                    worldHullObject.transform.localPosition = Vector3.zero;
                    worldHullObject.transform.localRotation = Quaternion.identity;
                    worldHullObject.transform.localScale = Vector3.one;
                }
            }

            worldHullObject.layer = LayerMask.NameToLayer("Ground");
            if (worldHullCollider == null)
            {
                worldHullCollider = StalactiteFeature.ConfigureSolidColliderOnObject(worldHullObject, spec);
            }

            if (worldHullCollider != null)
            {
                worldHullCollider.isTrigger = false;
                worldHullCollider.enabled = isLoose;
            }

            if (rb != null && isLoose)
            {
                if (spec != null && spec.DropMass > 0f)
                {
                    rb.useAutoMass = false;
                    rb.mass = spec.DropMass;
                }
                rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
                if (rb.gravityScale <= 0.01f)
                {
                    rb.gravityScale = 1f;
                }
            }
        }

        /// <summary>暂时忽略与刚丢出/投出该物品的玩家身体的物理挤压，离开身体后恢复真实碰撞体积。</summary>
        private void SetIgnoreBodyCollision(Body body, float duration)
        {
            if (body == null || worldHullCollider == null)
            {
                return;
            }

            if (ignoredBody != null && ignoredBody != body)
            {
                ToggleBodyCollision(ignoredBody, ignore: false);
            }

            ignoredBody = body;
            ignoreBodyUntil = Time.time + duration;
            ToggleBodyCollision(body, ignore: true);
        }

        private void ToggleBodyCollision(Body body, bool ignore)
        {
            if (body == null || worldHullCollider == null)
            {
                return;
            }

            foreach (var col in body.GetComponentsInChildren<Collider2D>(true))
            {
                if (col != null && col != worldHullCollider && col != itemCollider)
                {
                    Physics2D.IgnoreCollision(worldHullCollider, col, ignore);
                }
            }
        }

        private void Update()
        {
            if (ignoredBody != null && Time.time >= ignoreBodyUntil)
            {
                ToggleBodyCollision(ignoredBody, ignore: false);
                ignoredBody = null;
            }
        }

        private void LateUpdate()
        {
            if (transform.parent != null)
            {
                if (!wasHeldInInventory)
                {
                    wasHeldInInventory = true;
                    armedByPlayer = false;
                    naturalFallArmed = false;
                    dealtFallDamageThisDrop = false;
                    if (worldHullCollider != null)
                    {
                        worldHullCollider.enabled = false;
                    }
                }

                var slot = transform.parent.GetComponent<InventorySlot>();
                if (slot != null && slot.isHand)
                {
                    // 在手上时：完全横过来（+90度），尖端朝向玩家面朝方向
                    transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                    if (slot.body != null)
                    {
                        ignoredBody = slot.body;
                    }
                }
                return;
            }

            // 刚从背包/手里被拖到地上丢弃的那一帧
            if (wasHeldInInventory)
            {
                wasHeldInInventory = false;
                dealtFallDamageThisDrop = false;
                EnsurePhysicalColliders();

                Body dropperBody = ignoredBody != null ? ignoredBody : (PlayerCamera.main != null ? PlayerCamera.main.body : null);
                if (dropperBody != null)
                {
                    SetIgnoreBodyCollision(dropperBody, 0.35f);
                }

                lastSafeWorldPos = rb != null ? rb.position : (Vector2)transform.position;
                if (rb != null)
                {
                    rb.WakeUp();
                }
            }
        }

        /// <summary>当掉落物形态的锥体在地上被玩家近战武器或回旋镖攻击时调用。</summary>
        internal bool TakeDamageInItemForm(float damage, Vector2 hitPoint, Vector2 knockDir)
        {
            if (NetSync.IsClient || !(damage > 0f) || item == null || spec == null ||
                broken || item.condition <= 0f || transform.parent != null)
            {
                return false;
            }

            float before = CurrentHealth;
            float shown = Mathf.Min(before, damage);
            BoomerangItem.ShowDamage(hitPoint, shown);
            if (LoseDurability(shown, hitPoint))
            {
                BoomerangNetwork.ReportImpact(hitPoint, shown, null);
                return true;
            }

            string sound = StalactiteFeature.PlayHit(spec, hitPoint);
            BoomerangNetwork.ReportImpact(hitPoint, shown, sound);
            if (rb != null && rb.simulated && knockDir.sqrMagnitude > 0.01f)
            {
                rb.AddForce(knockDir.normalized * (rb.mass * 1.4f), ForceMode2D.Impulse);
            }
            return true;
        }

        private bool LoseDurability(float wear, Vector2 hitPoint)
        {
            if (!(wear > 0f) || broken || item == null || spec == null) return false;
            float remaining = CurrentHealth - wear;
            item.SetCondition(remaining < 0.5f ? 0f : Mathf.Clamp01(remaining / spec.ExtractedHealth));
            if (item.condition > 0f) return false;

            broken = true;
            armedByPlayer = false;
            if (itemCollider != null) itemCollider.enabled = false;
            if (worldHullCollider != null) worldHullCollider.enabled = false;
            StalactiteFeature.PlayBreak(spec, GetComponent<SpriteRenderer>(), hitPoint);
            StalactiteFeature.DropItemFormLoot(spec, transform.position);
            Destroy(gameObject);
            return true;
        }

        private void FinishDamagingThrow(float damage, Vector2 point, Vector2 normal)
        {
            if (!LoseDurability(damage * WearPerDamage, point)) DeflectAndFall(normal);
        }

        internal void ArmForNaturalFall()
        {
            wasHeldInInventory = false;
            armedByPlayer = false;
            naturalFallArmed = true;
            dealtFallDamageThisDrop = false;
            EnsurePhysicalColliders();
            lastSafeWorldPos = rb != null ? rb.position : (Vector2)transform.position;
        }

        internal void ArmFromPlayerThrow(Body actor, float power, Vector2 launchVelocity)
        {
            wasHeldInInventory = false;
            naturalFallArmed = false;
            dealtFallDamageThisDrop = false;
            EnsurePhysicalColliders();
            SetIgnoreBodyCollision(actor, 0.25f);

            if (NetSync.IsClient || actor == null || item == null)
            {
                return;
            }

            if (spec == null)
            {
                StalactiteFeature.TryGetByItemId(item.id, out spec);
            }

            if (rb != null)
            {
                rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
                Vector2 v = BoostLaunch(launchVelocity, power);
                Vector2 release = DropperThrowTrajectory.ReleasePosition(rb.position, v);
                if (v.sqrMagnitude > 0.25f)
                {
                    rb.position = release;
                    transform.position = release;
                    float tipForwardAngle = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg + 90f;
                    rb.rotation = tipForwardAngle;
                    transform.rotation = Quaternion.Euler(0f, 0f, tipForwardAngle);
                }
                rb.velocity = v;
                rb.angularVelocity = 0f;
                lastVelocity = v;
                lastSafeWorldPos = rb.position;
                windSeed = DropperThrowTrajectory.WindSeed(release);
            }

            armedByPlayer = rb != null && rb.velocity.sqrMagnitude > 0.25f;
            thrower = actor;
            armedAt = Time.fixedTime;
            hitTargets.Clear();
        }

        internal static Vector2 BoostLaunch(Vector2 velocity, float power) => power >= 0.35f && velocity.sqrMagnitude > 0.25f
            ? velocity * Mathf.Lerp(1.08f, 1.38f, (Mathf.Clamp01(power) - 0.35f) / 0.65f) : velocity;

        internal void TrackFlightForClient(BoomerangFlightSync.HostFlight flight)
        {
            if (rb == null) return;
            clientFlight = flight;
            clientFlightOwner = thrower;
            clientFlightEnds = Time.unscaledTime + 4f;
            flight.Start(item, rb.velocity, rb.angularVelocity);
        }

        private void SyncClientFlight(bool changedDirection = false)
        {
            if (clientFlight == null) return;
            if (rb == null || transform.parent != null || rb.IsSleeping() ||
                Time.unscaledTime >= clientFlightEnds)
            {
                EndClientFlight();
                return;
            }
            clientFlight.Tick(item, true, rb.velocity, rb.angularVelocity, changedDirection);
        }

        private void EndClientFlight()
        {
            clientFlight?.End(clientFlightOwner, item);
            clientFlight = null;
            clientFlightOwner = null;
        }

        private void OnDisable() => EndClientFlight();

        private void PreventFloorTunneling()
        {
            if (rb == null || !rb.simulated || transform.parent != null)
            {
                return;
            }

            if (itemCollider != null && !itemCollider.enabled)
            {
                itemCollider.enabled = true;
            }
            if (worldHullCollider != null && !worldHullCollider.enabled)
            {
                worldHullCollider.enabled = true;
            }

            Vector2 currentPos = rb.position;
            Vector2 delta = currentPos - lastSafeWorldPos;
            float dist = delta.magnitude;

            if (!armedByPlayer && dist > 0.001f && dist < 8f)
            {
                RaycastHit2D hit = Physics2D.CircleCast(lastSafeWorldPos, 0.14f, delta / dist, dist, TerrainMask);
                if (hit.collider != null && !hit.collider.isTrigger && !hit.collider.transform.IsChildOf(transform) &&
                    IsSolidTerrainOrStaticPeg(hit.collider))
                {
                    rb.position = hit.point + hit.normal * 0.16f;
                    if (Vector2.Dot(rb.velocity, hit.normal) < 0f)
                    {
                        rb.velocity = Vector2.Reflect(rb.velocity, hit.normal) * 0.25f;
                    }
                    lastSafeWorldPos = rb.position;
                    return;
                }
            }

            Vector2 nextStep = rb.velocity * Time.fixedDeltaTime +
                               Physics2D.gravity * (rb.gravityScale * Time.fixedDeltaTime * Time.fixedDeltaTime);
            if (!armedByPlayer && nextStep.y < -0.001f)
            {
                float downDist = Mathf.Max(-nextStep.y + 0.16f, 0.24f);
                RaycastHit2D floorHit = Physics2D.Raycast(currentPos, Vector2.down, downDist, TerrainMask);
                if (floorHit.collider != null && !floorHit.collider.isTrigger &&
                    !floorHit.collider.transform.IsChildOf(transform) &&
                    IsSolidTerrainOrStaticPeg(floorHit.collider))
                {
                    if (floorHit.distance <= 0.16f && rb.velocity.y < 0f)
                    {
                        rb.position = new Vector2(currentPos.x, floorHit.point.y + 0.16f);
                        rb.velocity = new Vector2(rb.velocity.x * 0.75f, 0f);
                    }
                }
            }

            lastSafeWorldPos = rb.position;
        }

        private Vector2 GetTipWorldPosition(Vector2 centerPos, float angleDeg)
        {
            Vector2 tipDir = Quaternion.Euler(0f, 0f, angleDeg) * Vector3.down;
            return centerPos + tipDir * halfLength;
        }

        private void FixedUpdate()
        {
            SyncClientFlight();
            if (transform.parent != null)
            {
                return;
            }

            if (NetSync.IsClient)
            {
                return;
            }
            PreventFloorTunneling();

            if (rb == null || !rb.simulated)
            {
                return;
            }

            // 落地停稳后重置单次坠落伤害标记，以便下次再从高处掉下来时仍能按新一次下坠伤害玩家
            if (rb.velocity.sqrMagnitude < 0.2f)
            {
                dealtFallDamageThisDrop = false;
                naturalFallArmed = false;
            }

            if (!armedByPlayer || NetSync.IsClient)
            {
                lastVelocity = rb.velocity;
                return;
            }

            Vector2 vel = rb.velocity;
            float speed = vel.magnitude;

            if (Time.fixedTime - armedAt > 0.15f && speed < MinDamageSpeed * 0.7f)
            {
                Disarm();
                return;
            }
            if (Time.fixedTime - armedAt > 5.0f)
            {
                Disarm();
                return;
            }

            // 1. 轻微风阻与气流偏移（只偏移一点点，保住远距离动量）
            if (speed > 2.5f)
            {
                vel = DropperThrowTrajectory.AirborneVelocity(vel, Time.fixedTime - armedAt, Time.fixedDeltaTime, windSeed);
                rb.velocity = vel;
                speed = vel.magnitude;
            }

            lastVelocity = vel;

            // 2. 尖头（局部 -Y）朝向飞行速度方向
            if (speed > 1.5f)
            {
                float targetAngle = Mathf.Atan2(vel.y, vel.x) * Mathf.Rad2Deg + 90f;
                rb.rotation = Mathf.LerpAngle(rb.rotation, targetAngle, Time.fixedDeltaTime * 28f);
                rb.angularVelocity = 0f;
            }

            // 3. 尖端前向探测
            Vector2 flightDir = speed > 0.01f ? (vel / speed) : (Vector2)(Quaternion.Euler(0f, 0f, rb.rotation) * Vector3.down);
            Vector2 tipPos = GetTipWorldPosition(rb.position, rb.rotation);
            float castDist = Mathf.Max(speed * Time.fixedDeltaTime * 1.25f, 0.18f);

            RaycastHit2D[] hits = Physics2D.CircleCastAll(tipPos - flightDir * 0.06f, 0.10f, flightDir, castDist + 0.06f, HitTargetMask);
            foreach (RaycastHit2D hit in hits)
            {
                if (hit.collider == null || hit.collider.transform.IsChildOf(transform) || hit.collider.isTrigger)
                {
                    continue;
                }

                if (TryProcessTipHit(hit.collider, hit.point, hit.normal, flightDir, ImpactSpeed(vel, hit.collider, hit.normal)))
                {
                    return;
                }
            }
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (NetSync.IsClient || collision == null || collision.collider == null)
            {
                return;
            }

            // 两个锥体在空中相撞：互相碰撞挤开
            var otherThrowable = collision.collider.GetComponentInParent<ThrowableStalactiteItem>();
            if (otherThrowable != null && otherThrowable != this && (armedByPlayer || otherThrowable.armedByPlayer))
            {
                MutualMidAirDeflect(otherThrowable, collision);
                return;
            }

            Vector2 pointOfContact = collision.contactCount > 0 ? collision.GetContact(0).point : (Vector2)transform.position;

            // 非投掷状态下（如放在高处被推下、或作为物品从高处竖直掉下）砸到玩家：
            // 造成单次坠落伤害并让玩家进入布娃娃系统！
            if (!armedByPlayer)
            {
                if (!dealtFallDamageThisDrop && lastVelocity.magnitude > 6f && collision.relativeVelocity.magnitude > 6f &&
                    (lastVelocity.y < -0.5f || naturalFallArmed))
                {
                    var limb = ResolveContactLimb(collision.collider, pointOfContact);
                    if (limb != null && limb.body != null && (limb.body != ignoredBody || Time.time >= ignoreBodyUntil))
                    {
                        dealtFallDamageThisDrop = true;
                        naturalFallArmed = false;
                        ApplyNaturalFall(limb, pointOfContact, lastVelocity.magnitude);
                    }
                }
                return;
            }

            Vector2 flightDir = lastVelocity.sqrMagnitude > 0.01f
                ? lastVelocity.normalized
                : (Vector2)(Quaternion.Euler(0f, 0f, rb != null ? rb.rotation : transform.eulerAngles.z) * Vector3.down);

            Vector2 point = GetTipWorldPosition(transform.position, transform.eulerAngles.z);
            Vector2 normal = -flightDir;
            if (collision.contactCount > 0)
            {
                ContactPoint2D cp = collision.GetContact(0);
                point = cp.point;
                normal = cp.normal;
            }

            Vector2 tipPos = GetTipWorldPosition(transform.position, transform.eulerAngles.z);
            bool hitNearTip = Vector2.Dot(point - (Vector2)transform.position, flightDir) >= -0.05f ||
                              Vector2.Distance(point, tipPos) <= halfLength * 0.75f;

            if (!hitNearTip)
            {
                // 出手前 0.15 秒内向上或平抛时，如果尾端擦到脚下地板，豁免这次擦碰并恢复投掷速度，让它正常向上飞出！
                if (Time.fixedTime - armedAt <= LaunchFloorGraceTime && lastVelocity.y >= -1.5f)
                {
                    if (rb != null)
                    {
                        rb.velocity = lastVelocity;
                        rb.angularVelocity = 0f;
                    }
                    return;
                }

                DeflectAndFall(normal);
                return;
            }

            TryProcessTipHit(collision.collider, point, normal, flightDir, ImpactSpeed(lastVelocity, collision.collider, normal));
        }

        private bool TryProcessTipHit(Collider2D col, Vector2 point, Vector2 normal, Vector2 flightDir, float speed)
        {
            if (col == null)
            {
                return false;
            }

            // 1. 两个飞行中的钟乳石对撞：绝不互相插在对方身上，互相碰撞挤开
            var otherThrowable = col.GetComponentInParent<ThrowableStalactiteItem>();
            if (otherThrowable != null && otherThrowable != this)
            {
                MutualMidAirDeflect(otherThrowable, null);
                return true;
            }

            // 2. 优先检查地雷（MineScript）：命中地雷时立即引爆地雷并弹开，绝不插在地雷上装哑弹
            var mine = col.GetComponentInParent<MineScript>();
            if (mine != null)
            {
                BoomerangItem.ArmMine(mine);
                DeflectAndFall(normal);
                return true;
            }

            var limb = ResolveContactLimb(col, point);
            var body = limb != null ? limb.body : null;
            if (body != null && body == thrower && Time.fixedTime - armedAt < 0.14f)
            {
                return false;
            }

            // 3. 命中玩家或人形身体（满蓄力约 40 点伤害，高速命中触发布娃娃失衡）
            if (body != null && speed >= MinDamageSpeed &&
                (!BoomerangNetwork.IsPlayer(body) || BoomerangNetwork.CanAttackPlayer(thrower, body)))
            {
                int key = body.GetInstanceID();
                if (hitTargets.Add(key))
                {
                    bool ragdoll = CalculateMomentum(speed) >= StickMomentumThreshold;
                    float damage = ApplyThrowBodyDamage(limb, point, speed, ragdoll);
                    dealtFallDamageThisDrop = true;
                    FinishDamagingThrow(damage, point, normal);
                    return true;
                }
            }

            // 4. 检查 BuildingEntity：先区分怪物（animal）、正在下落的钟乳石、以及炮塔/老旧机械等可破坏场景物体！
            var building = col.GetComponentInParent<BuildingEntity>();
            if (building != null)
            {
                // 4a. 命中怪物（building.animal == true）：满蓄力约 40 点伤害！
                if (building.animal && !building.cantHit && !building.indestructible && building.health > 0f && speed >= MinDamageSpeed)
                {
                    int key = building.GetInstanceID();
                    if (hitTargets.Add(key))
                    {
                        float dealt = CalculateMonsterDamage(speed);
                        float shown = Mathf.Min(building.health, dealt);
                        building.health -= dealt;
                        building.gameObject.SendMessage("AnimalHit", dealt, SendMessageOptions.DontRequireReceiver);
                        if (building.TryGetComponent<GuardScript>(out var guard))
                        {
                            guard.hurtByPlayer = true;
                        }

                        string sound = building.animal ? "animalhitsweet" : "drop";
                        if (building.hitSound != null)
                        {
                            Sound.Play(building.hitSound, point);
                        }
                        else
                        {
                            Sound.Play(sound, point);
                        }
                        BoomerangItem.ShowDamage(point, shown);
                        BoomerangNetwork.ReportImpact(point, shown, sound);

                        if (building.TryGetComponent<Rigidbody2D>(out var animalRb) && animalRb.bodyType == RigidbodyType2D.Dynamic)
                        {
                            animalRb.AddForceAtPosition(flightDir * (animalRb.mass * 2.2f), point, ForceMode2D.Impulse);
                        }

                        FinishDamagingThrow(shown, point, normal);
                        return true;
                    }
                }

                // 4b. 如果撞上的是正在下落的另一根野生钟乳石（Dynamic StalactiteDropper）：互相挤开
                if (!building.animal && building.TryGetComponent<StalactiteDropper>(out _) &&
                    building.TryGetComponent<Rigidbody2D>(out var fallingRb) && fallingRb.bodyType == RigidbodyType2D.Dynamic)
                {
                    Vector2 pushDir = ((Vector2)building.transform.position - (Vector2)transform.position).normalized;
                    if (pushDir.sqrMagnitude < 0.01f) pushDir = Vector2.right;
                    fallingRb.AddForce(pushDir * 3.5f, ForceMode2D.Impulse);
                    DeflectAndFall(-pushDir);
                    Sound.Play("footstep/Rock/11", point, volume: 0.7f);
                    return true;
                }

                // 4c. 命中炮塔、老旧机械、物资箱等可破坏场景实体（非已插墙的钟乳石、非天花板悬挂钟乳石）：满蓄力约 120 点伤害！
                bool isWedgedPeg = building.GetComponent<WedgedStalactiteController>() != null;
                bool isCeilingDropper = building.GetComponent<StalactiteDropper>() != null;
                if (!building.animal && !isWedgedPeg && !isCeilingDropper &&
                    !building.cantHit && !building.indestructible && building.health > 0f && speed >= MinDamageSpeed)
                {
                    int key = building.GetInstanceID();
                    if (hitTargets.Add(key))
                    {
                        float dealt = CalculateStructureDamage(speed);
                        float shown = Mathf.Min(building.health, dealt);
                        building.health -= dealt;
                        BoomerangItem.NudgeMovable(building, flightDir);

                        string sound = "drop";
                        if (building.hitSound != null)
                        {
                            Sound.Play(building.hitSound, point);
                        }
                        else
                        {
                            Sound.Play(sound, point);
                        }
                        BoomerangItem.ShowDamage(point, shown);
                        BoomerangNetwork.ReportImpact(point, shown, sound);

                        FinishDamagingThrow(shown, point, normal);
                        return true;
                    }
                }
            }

            // 5. 命中静止的墙壁、地面或已经固定在墙上的钟乳石：按动量（质量 × 速度）与刺入深度判定插墙
            if (IsSolidTerrainOrStaticPeg(col))
            {
                float momentum = CalculateMomentum(speed);
                if (spec != null && spec.CanStick &&
                    momentum >= StickMomentumThreshold &&
                    VerifyTipPenetration(col, point, normal, flightDir, out Vector2 deepAnchor))
                {
                    WedgeIntoWall(col, point, flightDir, deepAnchor);
                    return true;
                }

                Sound.Play("footstep/Rock/11", point, volume: 0.55f);
                DeflectAndFall(normal);
                return true;
            }

            return false;
        }

        private float CalculateMomentum(float speed)
        {
            float mass = item != null && item.Stats != null && item.Stats.weight > 0f ? item.Stats.weight : 0.4f;
            return mass * speed;
        }

        internal static float ImpactDamage(float momentum, float fullChargeDamage)
        {
            const float lightImpact = 0.4f * MinDamageSpeed;
            const float fullImpact = 0.4f * 22f;
            float fraction = Mathf.Max(0f, (momentum - lightImpact) / (fullImpact - lightImpact));
            return Mathf.Min(fullChargeDamage * 1.30f, fullChargeDamage * Mathf.Pow(fraction, 0.85f));
        }

        private float CalculateMonsterDamage(float speed) => ImpactDamage(CalculateMomentum(speed), FullChargeMonsterDamage);
        private float CalculateStructureDamage(float speed) => ImpactDamage(CalculateMomentum(speed), FullChargeStructureDamage);

        private static float ImpactSpeed(Vector2 incoming, Collider2D target, Vector2 normal)
        {
            if (incoming.sqrMagnitude < 0.001f)
            {
                return 0f;
            }
            Vector2 relative = incoming - (target.attachedRigidbody != null ? target.attachedRigidbody.velocity : Vector2.zero);
            float closing = normal.sqrMagnitude > 0.01f ? Vector2.Dot(relative, -normal.normalized) : relative.magnitude;
            // 撞击沿表面法线的分量为主；擦碰也保留少量切向动量。
            return Mathf.Max(0f, closing) * 0.85f + incoming.magnitude * 0.15f;
        }

        internal static Limb ResolveContactLimb(Collider2D collider, Vector2 point)
        {
            if (collider == null)
            {
                return null;
            }
            return Body.LimbFromObject(collider.gameObject, point) ??
                collider.GetComponentInParent<Limb>() ??
                collider.GetComponentInParent<Body>()?.GetClosestLimb(point);
        }

        private void ApplyNaturalFall(Limb limb, Vector2 point, float speed)
        {
            var crate = spec?.VanillaPrefab != null ? spec.VanillaPrefab.GetComponent<DamagingCrate>() : null;
            float armor = Mathf.Max(0.1f, limb.GetArmorReduction());
            float effective = speed / armor;
            bool stoneImpact = crate == null || crate.type == 1;
            float skin = effective * (stoneImpact ? 1f : 0.6f);
            float muscle = effective * (stoneImpact ? 0.75f : 1.25f);
            limb.skinHealth -= skin;
            limb.muscleHealth -= muscle;
            limb.bleedAmount += effective * (stoneImpact ? 0.1f : 0.05f);
            if (limb.isHead)
            {
                limb.body.consciousness -= (stoneImpact ? 80f : 100f) / armor;
            }
            if (!stoneImpact && speed > 25f && UnityEngine.Random.value < 0.5f) limb.Dislocate();
            if (!stoneImpact && speed > 45f && UnityEngine.Random.value < 0.5f) limb.BreakBone();
            limb.DamageWearables(stoneImpact ? 0.1f : 0.25f);
            if (limb.body.alive) limb.body.Ragdoll();
            string sound = crate != null ? crate.stalactiteHitSound : "stalactitehit";
            Sound.Play(sound, point, twoDimensional: true);
            BoomerangItem.ShowDamage(point, skin + muscle);
            BoomerangNetwork.ReportImpact(point, skin + muscle, sound);
            BoomerangNetwork.SendHealth(limb.body);
        }

        private float ApplyThrowBodyDamage(Limb limb, Vector2 point, float speed, bool causeRagdoll)
        {
            float raw = CalculateMonsterDamage(speed);
            float damage;
            if (BoomerangNetwork.IsPlayer(limb.body))
            {
                damage = BoomerangNetwork.DamagePlayer(thrower, limb, item, raw);
            }
            else
            {
                damage = raw / Mathf.Max(0.1f, limb.GetArmorReduction());
                limb.skinHealth -= damage;
                limb.muscleHealth -= damage * 0.45f;
                limb.pain += damage * 0.45f;
                limb.bleedAmount += damage * 0.04f;
            }
            if (causeRagdoll && limb.body.alive) limb.body.Ragdoll();
            BoomerangItem.ShowDamage(point, damage);
            Sound.Play("bullethit", point);
            BoomerangNetwork.ReportImpact(point, damage, "bullethit");
            BoomerangNetwork.SendHealth(limb.body);
            return damage;
        }

        private void MutualMidAirDeflect(ThrowableStalactiteItem other, Collision2D collision)
        {
            Vector2 myPos = rb != null ? rb.position : (Vector2)transform.position;
            Vector2 otherPos = other.rb != null ? other.rb.position : (Vector2)other.transform.position;
            Vector2 sep = (myPos - otherPos).normalized;
            if (sep.sqrMagnitude < 0.01f)
            {
                sep = new Vector2(UnityEngine.Random.Range(-1f, 1f), 0.5f).normalized;
            }

            Vector2 side = new Vector2(-sep.y, sep.x);
            float relSpeed = Mathf.Max(4.5f, (lastVelocity - other.lastVelocity).magnitude * 0.35f);

            Disarm();
            other.Disarm();

            if (rb != null)
            {
                rb.velocity = (sep + side * 0.35f).normalized * relSpeed;
                rb.angularVelocity = UnityEngine.Random.Range(160f, 280f) * (UnityEngine.Random.value < 0.5f ? -1f : 1f);
            }

            if (other.rb != null)
            {
                other.rb.velocity = (-sep - side * 0.35f).normalized * relSpeed;
                other.rb.angularVelocity = UnityEngine.Random.Range(160f, 280f) * (UnityEngine.Random.value < 0.5f ? -1f : 1f);
            }

            Vector2 hitPoint = collision != null && collision.contactCount > 0
                ? collision.GetContact(0).point
                : (myPos + otherPos) * 0.5f;
            Sound.Play("footstep/Rock/11", hitPoint, volume: 0.75f);
        }

        private static bool VerifyTipPenetration(
            Collider2D targetCol,
            Vector2 hitPoint,
            Vector2 surfaceNormal,
            Vector2 flightDir,
            out Vector2 deepAnchor)
        {
            deepAnchor = hitPoint;
            if (targetCol == null)
            {
                return false;
            }

            if (surfaceNormal.sqrMagnitude > 0.01f)
            {
                float approachCos = Vector2.Dot(flightDir.normalized, -surfaceNormal.normalized);
                if (approachCos < MinAttackAngleCos)
                {
                    return false;
                }
            }

            Vector2 dir = flightDir.normalized;
            Vector2 midProbe = hitPoint + dir * (RequiredPenetrationDepth * 0.55f);
            deepAnchor = hitPoint + dir * RequiredPenetrationDepth;

            if (targetCol.OverlapPoint(midProbe) && targetCol.OverlapPoint(deepAnchor))
            {
                return true;
            }
            var world = WorldGeneration.world;
            return targetCol.CompareTag("BlockGround") && world != null && world.worldExists &&
                world.GetBlock(midProbe) != 0 && world.GetBlock(deepAnchor) != 0;
        }

        private void DeflectAndFall(Vector2 surfaceNormal)
        {
            Disarm();
            if (rb == null)
            {
                return;
            }

            Vector2 n = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector2.up;
            Vector2 v = lastVelocity;
            rb.velocity = Vector2.Reflect(v, n) * 0.32f;
            rb.angularVelocity = UnityEngine.Random.Range(-140f, 140f);
            SyncClientFlight(changedDirection: true);
        }

        private static bool IsSolidTerrainOrStaticPeg(Collider2D col)
        {
            if (col == null || col.isTrigger)
            {
                return false;
            }
            if (col.GetComponentInParent<Item>() != null || col.GetComponentInParent<Body>() != null)
            {
                return false;
            }

            var wedged = col.GetComponentInParent<WedgedStalactiteController>();
            if (wedged != null)
            {
                return wedged.IsWedged;
            }

            if (col.attachedRigidbody != null && col.attachedRigidbody.bodyType == RigidbodyType2D.Dynamic)
            {
                return false;
            }

            return col.CompareTag("BlockGround") || col.gameObject.layer == LayerMask.NameToLayer("Ground");
        }

        private void WedgeIntoWall(Collider2D hostCollider, Vector2 hitPoint, Vector2 flightDir, Vector2 deepAnchor)
        {
            Disarm();

            if (spec == null)
            {
                return;
            }

            Vector2 dir = flightDir.sqrMagnitude > 0.01f ? flightDir.normalized : Vector2.down;
            float embedAngle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg + 90f;
            float centerPullback = Mathf.Max(0.08f, halfLength - RequiredPenetrationDepth);
            Vector3 spawnPos = (Vector3)(hitPoint - dir * centerPullback);

            if (StalactiteFeature.SpawnWedgedEntity(spec, spawnPos, embedAngle, hostCollider, deepAnchor, CurrentHealth) == null)
            {
                DeflectAndFall(-dir);
                return;
            }

            Sound.Play("footstep/Rock/11", hitPoint, volume: 0.85f);
            if (clientFlight != null && rb != null)
            {
                rb.position = spawnPos;
                rb.rotation = embedAngle;
                EndClientFlight();
            }
            Destroy(gameObject);
        }

        internal void Disarm()
        {
            armedByPlayer = false;
            thrower = null;
            hitTargets.Clear();
        }
    }

    [HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.CheckDamage))]
    internal static class WedgedStalactiteBreakPatch
    {
        private static bool Prefix(BuildingEntity __instance)
        {
            if (NetSync.IsClient || __instance.health >= 0.5f ||
                !__instance.TryGetComponent<WedgedStalactiteController>(out var peg))
            {
                return true;
            }
            peg.Break();
            return false;
        }
    }

    /// <summary>
    /// 原版下坠物在场景中保留物理本体，右键拖取时才转换成背包物品。
    /// </summary>
    internal sealed class DroppedStalactitePickupWatcher : MonoBehaviour
    {
        private BuildingEntity building;
        private StalactiteFeature.DropperSpec spec;
        private bool converted;

        internal void Setup(BuildingEntity target, StalactiteFeature.DropperSpec matched)
        {
            building = target;
            spec = matched;
            if (matched.BreakLootId != "funguschunk") return;

            // The stock skullcrusher already drops one scrap. Supply the payload's missing native loot.
            var drops = new List<ItemDrop>(target.alwaysDrop ?? Array.Empty<ItemDrop>());
            int count = drops.FindAll(drop => drop.id == matched.BreakLootId).Count;
            for (int i = count; i < matched.BreakLootCount; i++)
                drops.Add(new ItemDrop { id = matched.BreakLootId, chance = 1f, conditionMin = 1f, conditionMax = 1f });
            target.alwaysDrop = drops.ToArray();
        }

        internal bool FromPeg { get; private set; }
        internal BuildingEntity Building => building;
        internal bool CanDetach => !converted && building != null && building.health >= 0.5f;

        internal void MarkFallingFromWall() => FromPeg = true;

        internal Item ConvertToItem()
        {
            if (!CanDetach || spec == null || NetSync.IsClient)
            {
                return null;
            }

            var item = StalactiteFeature.SpawnLoose(spec, building.transform.position, building.transform.eulerAngles.z, building.health);
            if (item != null)
            {
                converted = true;
                foreach (var collider in building.GetComponentsInChildren<Collider2D>())
                {
                    collider.enabled = false;
                }
                Destroy(building.gameObject);
            }
            return item;
        }
    }

    [HarmonyPatch(typeof(StalactiteDropper), "Start")]
    internal static class StalactiteDropperAttachPatch
    {
        private static void Postfix(StalactiteDropper __instance)
        {
            var building = __instance.GetComponent<BuildingEntity>();
            var spec = StalactiteFeature.ResolveForBuilding(building);
            if (spec == null)
            {
                return;
            }
            if (!__instance.TryGetComponent<DroppedStalactitePickupWatcher>(out var watcher))
            {
                watcher = __instance.gameObject.AddComponent<DroppedStalactitePickupWatcher>();
                watcher.Setup(building, spec);
            }
            if (watcher.FromPeg && !NetSync.IsClient)
            {
                __instance.Drop();
            }
        }
    }

    [HarmonyPatch(typeof(StalactiteDropper), "OnCollisionEnter2D")]
    internal static class SalvageStalactiteLandingPatch
    {
        private static bool Prefix(StalactiteDropper __instance, Collision2D collision)
        {
            // 冰锥与菌盖的原版落地自毁会把血量直接赋零。保留可拾取的本体，真实攻击仍正常破坏。
            return NetSync.IsClient || (__instance.behaviour != 1 && __instance.behaviour != 2) ||
                !__instance.TryGetComponent<DroppedStalactitePickupWatcher>(out var watcher) || !watcher.CanDetach ||
                !__instance.TryGetComponent<Rigidbody2D>(out var body) || body.bodyType != RigidbodyType2D.Dynamic ||
                collision.collider.gameObject.layer != LayerMask.NameToLayer("Ground") ||
                !collision.collider.CompareTag("BlockGround");
        }
    }

    /// <summary>
    /// 让完全处于掉落物形态（地上 Item）的锥体也能被玩家的近战攻击或工具挥击打中、扣血并打碎。
    /// </summary>
    [HarmonyPatch(typeof(Body), nameof(Body.Attack))]
    internal static class DroppedStalactiteMeleeAttackPatch
    {
        private static readonly FieldInfo BonusStrength = AccessTools.Field(typeof(Body), "bonusStrength");
        private static readonly int TargetMask = LayerMask.GetMask("Item", "Ground", "Descriptor");

        [HarmonyPrefix]
        private static void Prefix(Body __instance, out bool __state)
        {
            __state = !NetSync.IsClient && __instance.conscious && __instance.attackCooldown <= 0f;
        }

        [HarmonyPostfix]
        private static void Postfix(Body __instance, AttackInfo atk, bool __state, bool __runOriginal, ref bool __result)
        {
            if (!__state || !__runOriginal || __result || __instance.attackCooldown <= 0f || atk == null ||
                !(atk.structuralDamage > 0f) ||
                __instance.limbs == null || __instance.limbs.Length < 2 || __instance.limbs[1] == null ||
                __instance.slots == null || __instance.handSlot < 0 || __instance.handSlot >= __instance.slots.Length ||
                __instance.slots[__instance.handSlot] == null)
            {
                return;
            }

            Vector2 origin = __instance.limbs[1].transform.position;
            Vector2 aim = ((Vector2)__instance.targetLookPos - origin).normalized;
            if (aim.sqrMagnitude < 0.01f)
            {
                return;
            }

            float strength = 1f;
            if (atk.physicalSwing)
            {
                int slot = __instance.handSlot;
                float bonus = BonusStrength?.GetValue(__instance) is float value ? value : 0f;
                strength = __instance.slots[slot].armPowerMult * (1f + bonus * 0.166f) *
                    (slot == 1 ? 0.75f : 1f) * (1f + __instance.skills.STRFrom10 * 0.0334f);
            }
            if (atk.unarmed && !__instance.GetAttackingLimb().prostheticInfo.hasProsthetic)
            {
                strength *= __instance.clawDamageCurve.Evaluate(__instance.clawHealth);
            }

            var hits = Physics2D.CircleCastAll(origin, 0.30f, aim, atk.distance, TargetMask);
            foreach (RaycastHit2D hit in hits)
            {
                if (hit.collider == null)
                {
                    continue;
                }

                var throwable = hit.collider.GetComponentInParent<ThrowableStalactiteItem>();
                if (throwable != null && throwable.TakeDamageInItemForm(atk.structuralDamage * strength, hit.point, aim))
                {
                    __result = true;
                    return;
                }
                if (!hit.collider.isTrigger && (hit.collider.CompareTag("BlockGround") ||
                    hit.collider.GetComponentInParent<BuildingEntity>() != null))
                {
                    return;
                }
            }
        }
    }
}
