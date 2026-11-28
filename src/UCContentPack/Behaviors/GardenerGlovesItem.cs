using System;
using System.Collections;
using System.Collections.Generic;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 园丁手套：
    /// 1. 穿戴在原生 "hands" 槽位（HandF 挂点），无护甲、无保温、不腐败、受击不扣耐久；
    /// 2. 在未配置正式 wornSprite 前，运行时借用原版 latexgloves 的穿戴贴图并染成深绿色（双手同步绘制），
    ///    后续在 JSON 中填入 wornSprite 后自动切换；
    /// 3. 采集白名单植物时，按植物基础掉落配置表逐种类独立判定额外掉落（0~3 个）；
    ///    单次采集只要产生至少 1 种额外掉落，统一扣除 1 点耐久（总 72 点），归零直接销毁；
    /// 4. 额外掉落物生成 0.5 秒后触发一次 0.2 秒的金色像素描边闪烁（无真实光源），并支持多人联机同步。
    /// </summary>
    public sealed class GardenerGlovesItem : MonoBehaviour, ICustomItemSetup
    {
        public const string Id = "uca_gardener_gloves";
        internal const int MaxDurabilityPoints = 72;

        // 沙丘（charType == 2）视角下，同一件物品显示为「屠夫手套」，效果切换为肉/动物/尸体。
        internal const int DuneCharType = 2;
        internal const string ButcherNameZh = "屠夫手套";
        internal const string ButcherNameEn = "Butcher's Gloves";
        internal const string ButcherDescZh = "你终于可以放心的剃下这些骨头上的所有肉丝了。";
        internal const string ButcherDescEn = "Now you can strip every last shred of flesh from these bones.";

        // 本地玩家是否为沙丘。用于纯客户端显示层；效果层始终以穿戴者 body.charType 为准。
        internal static bool LocalIsDune =>
            PlayerCamera.main != null && PlayerCamera.main.body != null &&
            PlayerCamera.main.body.charType == DuneCharType;

        // 借用原版乳胶手套外观时的染色：普通角色=深绿（园丁），沙丘=红色（屠夫）
        private static readonly Color FallbackLatexTint = new Color(0.18f, 0.46f, 0.24f, 1f);
        private static readonly Color ButcherLatexTint = new Color(0.72f, 0.16f, 0.14f, 1f);

        private static bool _latexTemplateLoaded;
        private static WearableSpriteSwap _latexSwap;
        private static Sprite _latexBaseSprite;

        private Item _item;
        private SpriteRenderer _itemRenderer;
        private bool _originalRenderingOff;
        private SpriteRenderer _wornFrontRenderer;
        private SpriteRenderer _wornBackRenderer;

        public void OnSetup(CustomItemInfo info)
        {
            info.wearable = true;
            info.wearSlotId = "hands";
            info.desiredWearLimb = "HandF";
            info.wearableArmor = 0f;
            info.wearableIsolation = 0f;
            info.wearableHitDurabilityLossMultiplier = 0f;
            info.decayMinutes = 0f;
            info.decayInfo = 0;
            info.destroyAtZeroCondition = true;
            if (info.wearableVisualOffset == 0)
            {
                info.wearableVisualOffset = 4;
            }
        }

        private void Awake()
        {
            _item = GetComponent<Item>();
        }

        private void OnDisable()
        {
            ClearWornVisual();
        }

        private void OnDestroy()
        {
            ClearWornVisual();
            if (PlayerCamera.main != null && _item != null && _item.condition <= 0f)
            {
                PlayerCamera.main.UpdateWearables();
            }
        }

        private void LateUpdate()
        {
            if (!TryGetWearer(out Body body, out Limb handF))
            {
                ClearWornVisual();
                return;
            }

            if (_itemRenderer == null)
            {
                _itemRenderer = _item.GetComponent<SpriteRenderer>();
                _originalRenderingOff = _itemRenderer != null && _itemRenderer.forceRenderingOff;
            }

            Sprite wornSprite = null;
            float customScale = 1f;
            Vector2 localOffset = Vector2.zero;
            Color tint = Color.white;

            if (ItemRegistry.TryGetCustomInfo(_item, out var info) && info.WornSprite != null)
            {
                wornSprite = info.WornSprite;
                localOffset = info.WornSpriteOffset;
            }
            else if (TryGetLatexFallbackSprite(body.charType, out wornSprite, out customScale))
            {
                tint = body.charType == DuneCharType ? ButcherLatexTint : FallbackLatexTint;
            }
            else if (_itemRenderer != null && _itemRenderer.sprite != null)
            {
                wornSprite = _itemRenderer.sprite;
                customScale = 0.65f;
            }

            if (wornSprite == null)
            {
                ClearWornVisual();
                return;
            }

            int orderOffset = _item.Stats != null ? _item.Stats.wearableVisualOffset : 4;
            UpdateHandVisual(ref _wornFrontRenderer, "uca_gardener_gloves_worn_f", handF, wornSprite, customScale, localOffset, tint, orderOffset);

            Limb handB = body.LimbByName("HandB");
            if (handB != null && !handB.dismembered)
            {
                UpdateHandVisual(ref _wornBackRenderer, "uca_gardener_gloves_worn_b", handB, wornSprite, customScale, localOffset, tint, orderOffset);
            }
            else
            {
                DestroyRenderer(ref _wornBackRenderer);
            }

            if (_itemRenderer != null)
            {
                _itemRenderer.forceRenderingOff = true;
            }
        }

        private bool TryGetWearer(out Body body, out Limb handF)
        {
            body = null;
            handF = null;

            if (_item == null)
            {
                _item = GetComponent<Item>();
            }

            if (_item == null || _item.Stats == null || _item.transform.parent == null)
            {
                return false;
            }

            Limb parentLimb = _item.transform.parent.GetComponent<Limb>();
            if (parentLimb == null || parentLimb.body == null || parentLimb.dismembered)
            {
                return false;
            }

            if (parentLimb.name != _item.Stats.desiredWearLimb)
            {
                return false;
            }

            Item worn = parentLimb.body.GetWearableBySlotID(_item.Stats.wearSlotId, parentLimb);
            if (worn != _item)
            {
                return false;
            }

            body = parentLimb.body;
            handF = parentLimb;
            return true;
        }

        private static bool TryGetLatexFallbackSprite(int charType, out Sprite sprite, out float scale)
        {
            sprite = null;
            scale = 1f;

            if (!_latexTemplateLoaded)
            {
                _latexTemplateLoaded = true;
                var prefab = Resources.Load<GameObject>("latexgloves");
                if (prefab != null)
                {
                    _latexSwap = prefab.GetComponent<WearableSpriteSwap>();
                    var sr = prefab.GetComponent<SpriteRenderer>();
                    if (sr != null)
                    {
                        _latexBaseSprite = sr.sprite;
                    }
                }
            }

            if (_latexSwap != null)
            {
                if (_latexSwap.sprites != null && charType >= 0 && charType < _latexSwap.sprites.Count && _latexSwap.sprites[charType] != null)
                {
                    sprite = _latexSwap.sprites[charType];
                }

                if (_latexSwap.customScale != null && charType >= 0 && charType < _latexSwap.customScale.Count && _latexSwap.customScale[charType] != 0f)
                {
                    scale = _latexSwap.customScale[charType];
                }
            }

            if (sprite == null)
            {
                sprite = _latexBaseSprite;
            }

            return sprite != null;
        }

        private static void UpdateHandVisual(
            ref SpriteRenderer target,
            string objectName,
            Limb limb,
            Sprite sprite,
            float scale,
            Vector2 localOffset,
            Color tint,
            int orderOffset)
        {
            if (limb == null || !limb.TryGetComponent<SpriteRenderer>(out var limbSr))
            {
                DestroyRenderer(ref target);
                return;
            }

            if (target == null)
            {
                var go = new GameObject(objectName, typeof(SpriteRenderer));
                target = go.GetComponent<SpriteRenderer>();
            }

            if (target.transform.parent != limb.transform)
            {
                target.transform.SetParent(limb.transform, false);
            }

            target.transform.localPosition = new Vector3(localOffset.x, localOffset.y, 0f);
            target.transform.localRotation = Quaternion.identity;
            target.transform.localScale = Vector3.one * scale;
            target.sprite = sprite;
            target.sortingLayerID = limbSr.sortingLayerID;
            target.sortingOrder = limbSr.sortingOrder + orderOffset;
            target.sharedMaterial = limbSr.sharedMaterial;
            target.color = limbSr.color * tint;
            target.enabled = limbSr.enabled;
        }

        private void ClearWornVisual()
        {
            if (_itemRenderer != null)
            {
                _itemRenderer.forceRenderingOff = _originalRenderingOff;
            }

            _itemRenderer = null;
            DestroyRenderer(ref _wornFrontRenderer);
            DestroyRenderer(ref _wornBackRenderer);
        }

        private static void DestroyRenderer(ref SpriteRenderer sr)
        {
            if (sr == null)
            {
                return;
            }

            sr.gameObject.SetActive(false);
            Destroy(sr.gameObject);
            sr = null;
        }

        internal static int GetRemainingPoints(Item item)
        {
            if (item == null || item.condition <= 0f)
            {
                return 0;
            }

            return Mathf.Clamp(Mathf.RoundToInt(item.condition * MaxDurabilityPoints), 1, MaxDurabilityPoints);
        }
    }

    internal static class GardenerGlovesFeature
    {
        private const string GoldFlashChannel = "uca_gardener_flash_v1";

        // 已核准的植物 BuildingEntity.id 白名单（18 项，逐条对照反编译与语言表）。
        // 白名单负责覆盖已确认的植物；另有 HasPlantDropSignature() 按掉落物特征兜底，
        // 让未来新增、尚未点名的植物也能自动响应，二者取并集。
        private static readonly HashSet<string> PlantBuildingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // —— 有植物掉落、已确认可采集 ——
            "glowplant",        // 发光草：发光果、植物纤维
            "hydreed",          // 水芦：水芦果/藤/莓、安眠尾、纤维绳
            "stoneplant",       // 石生花：闭合石果
            "drybush",          // 枯灌木：干燥植物纤维
            "brownshroom",      // 棕蘑菇：棕菌盖
            "glowshroom",       // 辐光菇：颗粒菇组织块
            "bananaplant",      // 香蕉草：植物纤维
            "mushroomtree",     // 蘑菇树：颗粒菇组织块
            "cactus",           // 仙人掌：仙人掌肉
            "sandrose",         // 沙玫瑰：发光玫瑰荚、植物纤维
            "pop",              // 炮果草：炮果、炮果皮、紫辛药、干燥植物纤维
            "geotree",          // 地菱树：地生果、植物纤维
            "ceilingrye",       // 垂麦：黑麦粒
            "bouncecap",        // 弹力菇：颗粒菇组织块
            "fungalibungali",   // 辐菌丛：颗粒菇组织块、菌盖
            "mushroomplatform", // 蘑菇平台：颗粒菇组织块
            "frigiant",         // 寒霜草：寒霜果
            "heatfern",         // 热蕨：热蕨孢囊
        };

        // 掉落物若带这些 crafting quality，视为植物产物（非植物产物如水晶/金属/肉类均不带）
        private static readonly HashSet<string> PlantDropQualities =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "foliage", "produce", "fruit" };

        // 屠夫模式的场景物体：动物（animal 标记）与尸体。二者破坏时掉落肉块，走同一条 CheckDamage 路径。
        // 肉块本身是地面掉落物 Item、不可被攻击破坏，因此它是"额外掉落的结果"而非触发源。
        private static readonly HashSet<string> CorpseBuildingIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "corpse", "animalcorpse" };

        // 明确的产肉怪物/实体 id（补齐 animal 标记可能缺失的情况）。
        // 对应：巨型蜱虫/雪行者/棘背兽/沙行兽→动物肉块；幸存者→黄色肉块；铅灌丛/脓血袋→胶质肉块。
        private static readonly HashSet<string> MeatSourceBuildingIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cavetick", "overgrowntick",      // 巨型蜱虫
                "snowstrider",                    // 雪行者
                "thornbackyoung", "thornbackelder", // 棘背兽
                "wallbiter",                      // 沙行兽/沙漠追猎者
                "shadecrawler",                   // 暗影爬行者
                "corpse",                         // 幸存者尸体 → 黄色肉块
                "leadbush", "pussack",            // 铅灌丛/脓血袋 → 胶质肉块
            };

        // 屠夫模式掉落物特征：带 meat quality 或 sawianmeat tag 的肉块。
        private static readonly HashSet<string> MeatDropQualities =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "meat", "sawianmeat" };

        internal sealed class BaseDropDef
        {
            public string Id;
            public float ConditionMin;
            public float ConditionMax;
        }

        private static Action<Vector3, string, float, float, bool> _spawnDrop;
        private static bool _installed;

        [ThreadStatic] internal static Body CurrentAttacker;
        [ThreadStatic] internal static BuildingEntity CurrentNetworkTarget;
        internal static int SuppressSeatingDepth;
        internal static List<Item> SpawnCaptureBuffer;

        internal static void Install()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;

            try
            {
                var dropHooks = typeof(CustomInstantiate).Assembly.GetType("CUCoreLib.Patches.BuildingEntityDropPoolPatches");
                var spawn = AccessTools.Method(dropHooks, "SpawnSingleDrop");
                if (spawn != null)
                {
                    _spawnDrop = (Action<Vector3, string, float, float, bool>)spawn.CreateDelegate(
                        typeof(Action<Vector3, string, float, float, bool>));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[园丁手套] 绑定 CUCoreLib 掉落生成接口失败，将使用原生 Utils.Create 兜底：" + ex.Message);
            }

            try
            {
                var combat = MultiplayerApi.ResolveKrokMpType("Together.Body_Attack_MultiplayerPatch");
                var damage = combat == null ? null : AccessTools.Method(combat, "DamageBuilding",
                    new[] { typeof(Body), typeof(AttackInfo), typeof(BuildingEntity), typeof(float), typeof(bool), typeof(Vector2) });
                if (damage != null)
                {
                    new Harmony(Plugin.Guid + ".harvest").Patch(damage,
                        prefix: new HarmonyMethod(typeof(GardenerGlovesNetworkAttack), nameof(GardenerGlovesNetworkAttack.Prefix)),
                        finalizer: new HarmonyMethod(typeof(GardenerGlovesNetworkAttack), nameof(GardenerGlovesNetworkAttack.Finalizer)));
                }
                MultiplayerApi.RegisterClientHandler(GoldFlashChannel, HandleGoldFlashBroadcast);
                Plugin.Log?.LogInfo("[园丁手套] 采集时运与联机同步已注册。");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[园丁手套] 联机通道注册失败（不影响单机）：" + ex.Message);
            }
        }

        internal static bool IsPlantBuilding(BuildingEntity building)
        {
            if (building == null || string.IsNullOrWhiteSpace(building.id))
            {
                return false;
            }

            if (building.animal || building.metallic || building.indestructible)
            {
                return false;
            }

            string id = building.id.Trim();
            if (PlantBuildingIds.Contains(id))
            {
                return true;
            }

            // 兜底：未被点名，但掉落表里含植物特征产物（foliage / produce / fruit）的也算植物。
            // 水晶碎片、金属、胶质肉块等均无这些标签，不会误判。
            return HasDropSignature(building.itemsDropOnDestroy, PlantDropQualities) ||
                   HasDropSignature(building.alwaysDrop, PlantDropQualities);
        }

        /// <summary>屠夫模式的触发源：动物与尸体（它们破坏时掉落肉块）。</summary>
        internal static bool IsButcherTarget(BuildingEntity building)
        {
            if (building == null || string.IsNullOrWhiteSpace(building.id))
            {
                return false;
            }

            if (building.metallic || building.indestructible)
            {
                return false;
            }

            string id = building.id.Trim();
            if (building.animal || CorpseBuildingIds.Contains(id) || MeatSourceBuildingIds.Contains(id))
            {
                return true;
            }

            // 兜底：掉落表里含肉块特征（meat / sawianmeat）的也算屠夫目标。
            return HasDropSignature(building.itemsDropOnDestroy, MeatDropQualities) ||
                   HasDropSignature(building.alwaysDrop, MeatDropQualities);
        }

        /// <summary>按给定特征集合判断掉落表里是否含有对应产物。</summary>
        private static bool HasDropSignature(ItemDrop[] drops, HashSet<string> signatures)
        {
            if (drops == null || drops.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < drops.Length; i++)
            {
                ItemDrop entry = drops[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.id))
                {
                    continue;
                }

                ItemInfo info = Item.GetItem(entry.id.Trim());
                if (info == null)
                {
                    continue;
                }

                string tags = info.tags;
                if (!string.IsNullOrEmpty(tags))
                {
                    string[] parts = tags.Split(',');
                    for (int t = 0; t < parts.Length; t++)
                    {
                        if (signatures.Contains(parts[t].Trim()))
                        {
                            return true;
                        }
                    }
                }

                if (info.qualities != null)
                {
                    for (int q = 0; q < info.qualities.Count; q++)
                    {
                        CraftingQuality quality = info.qualities[q];
                        if (quality != null && signatures.Contains(quality.id))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        internal static bool TryGetWornGloves(Body body, out Item gloves)
        {
            gloves = null;
            if (body == null)
            {
                return false;
            }

            Limb handF = body.LimbByName("HandF");
            if (handF == null || handF.dismembered)
            {
                return false;
            }

            Item worn = body.GetWearableBySlotID("hands", handF);
            if (worn == null || !string.Equals(worn.id, GardenerGlovesItem.Id, StringComparison.Ordinal) || worn.condition <= 0f)
            {
                return false;
            }

            gloves = worn;
            return true;
        }

        internal static void OnHarvestDestroyed(BuildingEntity building, Body attacker)
        {
            if (NetSync.IsClient || building == null || attacker == null || !TryGetWornGloves(attacker, out Item gloves))
                return;

            bool butcher = attacker.charType == GardenerGlovesItem.DuneCharType;
            if (!(butcher ? IsButcherTarget(building) : IsPlantBuilding(building))) return;

            var drops = CollectUniqueBaseDrops(building);
            if (drops.Count > 0)
                ExecuteBonusHarvest(attacker, gloves, building.transform.position, drops, butcher);
        }

        private static List<BaseDropDef> CollectUniqueBaseDrops(BuildingEntity building)
        {
            var result = new List<BaseDropDef>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            AppendDrops(building.itemsDropOnDestroy, seen, result);
            AppendDrops(building.alwaysDrop, seen, result);

            // 部分实体（怪物/箱子）走 guaranteedDropAmount + itemCategoriesToAdd 的随机类别池。
            // 这里不照搬原版的"取一个随机物品"，而是把池里所有物品都作为基础掉落种类参与判定，
            // 让这些来源也能吃到手套加成；每个 id 只记一次，用满耐久。
            if (building.guaranteedDropAmount > 0 && building.itemCategoriesToAdd != null &&
                ItemLootPool.pool != null)
            {
                for (int c = 0; c < building.itemCategoriesToAdd.Length; c++)
                {
                    string category = building.itemCategoriesToAdd[c];
                    if (string.IsNullOrWhiteSpace(category) || !ItemLootPool.pool.TryGetValue(category, out var ids) || ids == null)
                    {
                        continue;
                    }

                    for (int i = 0; i < ids.Count; i++)
                    {
                        string itemId = ids[i];
                        if (string.IsNullOrWhiteSpace(itemId) || !seen.Add(itemId.Trim()))
                        {
                            continue;
                        }

                        result.Add(new BaseDropDef
                        {
                            Id = itemId.Trim(),
                            ConditionMin = 1f,
                            ConditionMax = 1f,
                        });
                    }
                }
            }

            return result;
        }

        private static void AppendDrops(ItemDrop[] source, HashSet<string> seen, List<BaseDropDef> dest)
        {
            if (source == null || source.Length == 0)
            {
                return;
            }

            for (int i = 0; i < source.Length; i++)
            {
                ItemDrop entry = source[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.id))
                {
                    continue;
                }

                string itemId = entry.id.Trim();
                if (!seen.Add(itemId))
                {
                    continue;
                }

                float minCond = entry.conditionMax > 0f ? entry.conditionMin : 1f;
                float maxCond = entry.conditionMax > 0f ? entry.conditionMax : 1f;
                dest.Add(new BaseDropDef
                {
                    Id = itemId,
                    ConditionMin = minCond,
                    ConditionMax = maxCond,
                });
            }
        }

        private static void ExecuteBonusHarvest(Body harvester, Item gloves, Vector3 position, List<BaseDropDef> baseDrops, bool butcher)
        {
            bool anyTriggered = false;
            bool nearPlayer = Vector2.Distance(position, harvester.transform.position) < 8f;

            for (int i = 0; i < baseDrops.Count; i++)
            {
                BaseDropDef drop = baseDrops[i];
                int bonusCount = RollBonusDropCount(butcher);
                if (bonusCount <= 0)
                {
                    continue;
                }

                for (int n = 0; n < bonusCount; n++)
                {
                    Item spawned = SpawnBonusItem(position, drop, nearPlayer);
                    if (spawned != null)
                    {
                        anyTriggered = true;
                        AttachGoldFlashAndSync(spawned);
                    }
                }
            }

            // 无论触发了几种或几个额外掉落，单次采集最多扣除 1 点耐久；未触发则不扣
            if (anyTriggered)
            {
                ConsumeOneDurabilityPoint(harvester, gloves);
            }
        }

        /// <summary>
        /// 精确万分位互斥概率判定（总和严格 100.00%）：
        /// 园丁：0 个 73.67% | 1 个 25.00% | 2 个 1.25% | 3 个 0.08%
        /// 屠夫（各项×2，其余项为补数）：0 个 47.34% | 1 个 50.00% | 2 个 2.50% | 3 个 0.16%
        /// </summary>
        internal static int RollBonusDropCount(bool butcher)
        {
            int roll = UnityEngine.Random.Range(0, 10000);
            if (butcher)
            {
                if (roll < 16)   // 0.16%
                {
                    return 3;
                }

                if (roll < 266)  // 2.50% (16 + 250)
                {
                    return 2;
                }

                if (roll < 5266) // 50.00% (266 + 5000)
                {
                    return 1;
                }

                return 0;        // 47.34%
            }

            if (roll < 8)
            {
                return 3;
            }

            if (roll < 133)
            {
                return 2;
            }

            if (roll < 2633)
            {
                return 1;
            }

            return 0;
        }

        private static Item SpawnBonusItem(Vector3 position, BaseDropDef drop, bool nearPlayer)
        {
            if (_spawnDrop != null)
            {
                var captured = new List<Item>(1);
                SpawnCaptureBuffer = captured;
                try
                {
                    _spawnDrop(position, drop.Id, drop.ConditionMin, drop.ConditionMax, nearPlayer);
                }
                finally
                {
                    SpawnCaptureBuffer = null;
                }

                if (captured.Count > 0 && captured[0] != null)
                {
                    return captured[0];
                }
            }

            GameObject go = Utils.Create(drop.Id, position, UnityEngine.Random.Range(0f, 360f));
            if (go == null)
            {
                return null;
            }

            if (go.TryGetComponent<Rigidbody2D>(out var rb))
            {
                rb.velocity = new Vector2(UnityEngine.Random.Range(-7f, 7f), UnityEngine.Random.Range(-7f, 7f));
            }

            if (go.TryGetComponent<Item>(out var item))
            {
                item.SetCondition(UnityEngine.Random.Range(drop.ConditionMin, drop.ConditionMax));
            }

            if (nearPlayer)
            {
                go.AddComponent<FreshItemDrop>();
            }

            return item;
        }

        private static void ConsumeOneDurabilityPoint(Body harvester, Item gloves)
        {
            if (gloves == null)
            {
                return;
            }

            int currentPoints = GardenerGlovesItem.GetRemainingPoints(gloves);
            int nextPoints = Mathf.Max(0, currentPoints - 1);
            float newCondition = nextPoints <= 0
                ? 0f
                : (float)nextPoints / GardenerGlovesItem.MaxDurabilityPoints;

            gloves.SetCondition(newCondition);
            NetSync.PublishItemState(gloves);

            if (Plugin.Verbose != null && Plugin.Verbose.Value)
            {
                Plugin.Log?.LogInfo($"[园丁手套] 触发额外掉落，耐久 {currentPoints} -> {nextPoints}/{GardenerGlovesItem.MaxDurabilityPoints}");
            }

            if (nextPoints <= 0 && PlayerCamera.main != null && harvester == PlayerCamera.main.body)
            {
                PlayerCamera.main.UpdateWearables();
            }
        }

        private static void AttachGoldFlashAndSync(Item spawned)
        {
            if (spawned == null)
            {
                return;
            }

            GardenerLuckyFlash.Attach(spawned, 0.5f);

            if (NetSync.IsHost && Plugin.Instance != null)
            {
                Plugin.Instance.StartCoroutine(BroadcastFlashWhenSynced(spawned));
            }
        }

        private static IEnumerator BroadcastFlashWhenSynced(Item item)
        {
            float start = Time.unscaledTime;
            while (NetSync.IsHost && item != null && Time.unscaledTime - start < 1.5f)
            {
                if (NetSync.TryGetItemId(item, out ushort netId))
                {
                    float remainingDelay = Mathf.Max(0f, 0.5f - (Time.unscaledTime - start));
                    MultiplayerApi.Broadcast(GoldFlashChannel, new JObject
                    {
                        ["item"] = (int)netId,
                        ["delay"] = remainingDelay,
                    });
                    yield break;
                }

                yield return null;
            }
        }

        private static void HandleGoldFlashBroadcast(JToken token)
        {
            if (!NetSync.IsClient || token == null || Plugin.Instance == null)
            {
                return;
            }

            ushort netId = token.Value<ushort?>("item") ?? 0;
            if (netId == 0)
            {
                return;
            }

            float delay = Mathf.Clamp(token.Value<float?>("delay") ?? 0.5f, 0f, 1f);
            Plugin.Instance.StartCoroutine(WaitAndAttachClientFlash(netId, delay));
        }

        private static IEnumerator WaitAndAttachClientFlash(ushort netId, float delay)
        {
            float start = Time.unscaledTime;
            var world = WorldGeneration.world;
            while (NetSync.IsClient && world == WorldGeneration.world && Time.unscaledTime - start < 1.5f)
            {
                if (NetSync.TryGetNetworkItem(netId, out Item item) && item != null)
                {
                    GardenerLuckyFlash.Attach(item, Mathf.Max(0f, delay - (Time.unscaledTime - start)));
                    yield break;
                }

                yield return null;
            }
        }

    }

    /// <summary>
    /// 额外掉落物的金色描边闪烁：
    /// 生成 0.5 秒后点亮 0.2 秒的纯视觉金色物品描边（复用原版 Special/ItemOutline，无真实光源）。
    /// </summary>
    internal sealed class GardenerLuckyFlash : MonoBehaviour
    {
        private const float FlashDuration = 0.2f;
        internal static readonly Color GoldOutlineColor = new Color(1f, 0.84f, 0.16f, 1f);

        private float _delayRemaining = 0.5f;
        private float _flashRemaining = FlashDuration;
        private bool _flashing;

        private Item _item;
        private SpriteRenderer _itemSr;
        private SpriteRenderer _goldOutline;
        private SpriteRenderer _vanillaOutline;
        private bool _vanillaOutlineWasEnabled;

        internal static void Attach(Item item, float delay)
        {
            if (item == null)
            {
                return;
            }

            var comp = item.GetComponent<GardenerLuckyFlash>();
            if (comp == null)
            {
                comp = item.gameObject.AddComponent<GardenerLuckyFlash>();
            }

            comp._delayRemaining = Mathf.Max(0f, delay);
            comp._flashRemaining = FlashDuration;

            // 把原版 FreshItemDrop 悬浮粒子的白色改为与金色描边相同的颜色。
            // 只改颜色；粒子的创建、淡出与停止时机完全交给原版 FreshItemDrop。
            GardenerGoldFloatParticles.Ensure(item.gameObject);
        }

        private void Awake()
        {
            _item = GetComponent<Item>();
            _itemSr = GetComponent<SpriteRenderer>();
        }

        private void Update()
        {
            if (_itemSr == null || _itemSr.sprite == null)
            {
                Destroy(this);
                return;
            }

            if (!_flashing)
            {
                _delayRemaining -= Time.deltaTime;
                if (_delayRemaining > 0f)
                {
                    return;
                }

                // 若 0.5 秒内已被装进背包容器则跳过显示
                if (_item != null && _item.ParentContainer() != null)
                {
                    Destroy(this);
                    return;
                }

                BeginFlash();
                return;
            }

            _flashRemaining -= Time.deltaTime;
            if (_flashRemaining <= 0f || (_item != null && _item.ParentContainer() != null))
            {
                Destroy(this);
                return;
            }

            if (_goldOutline != null)
            {
                _goldOutline.sprite = _itemSr.sprite;
                _goldOutline.sortingLayerID = _itemSr.sortingLayerID;
                _goldOutline.sortingOrder = _itemSr.sortingOrder - 1;
                float fade = Mathf.Clamp01(_flashRemaining / 0.05f);
                _goldOutline.color = new Color(GoldOutlineColor.r, GoldOutlineColor.g, GoldOutlineColor.b, fade);
            }
        }

        private void BeginFlash()
        {
            _flashing = true;

            Transform existing = transform.Find("Outline");
            if (existing != null && existing.TryGetComponent<SpriteRenderer>(out var existingSr))
            {
                _vanillaOutline = existingSr;
                _vanillaOutlineWasEnabled = existingSr.enabled;
                existingSr.enabled = false;
            }

            var go = new GameObject("GardenerGoldOutline", typeof(SpriteRenderer));
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one * 1.15f;

            _goldOutline = go.GetComponent<SpriteRenderer>();
            _goldOutline.sprite = _itemSr.sprite;
            _goldOutline.sortingLayerID = _itemSr.sortingLayerID;
            _goldOutline.sortingOrder = _itemSr.sortingOrder - 1;

            Material outlineMat = Resources.Load<Material>("Special/ItemOutline");
            if (outlineMat != null)
            {
                _goldOutline.material = outlineMat;
            }

            _goldOutline.color = GoldOutlineColor;
        }

        private void OnDestroy()
        {
            if (_goldOutline != null)
            {
                Destroy(_goldOutline.gameObject);
                _goldOutline = null;
            }

            if (_vanillaOutline != null)
            {
                _vanillaOutline.enabled = _vanillaOutlineWasEnabled;
                _vanillaOutline = null;
            }
        }
    }

    /// <summary>
    /// 把园丁手套额外掉落物在悬浮期间放出的白色粒子改成与金色描边相同的颜色。
    /// 只改颜色：粒子的创建（FreshItemDrop.Start）、淡出与停止（FreshItemDrop.Update）
    /// 全部交给原版逻辑，10 秒悬浮结束后描边与粒子照常消失，行为与未加持时一致。
    /// </summary>
    internal sealed class GardenerGoldFloatParticles : MonoBehaviour
    {
        private const float FindWindow = 2f;
        private bool _applied;
        private float _deadline;

        internal static void Ensure(GameObject go)
        {
            if (go == null || go.GetComponent<GardenerGoldFloatParticles>() != null)
            {
                return;
            }

            go.AddComponent<GardenerGoldFloatParticles>();
        }

        private void Awake()
        {
            _deadline = Time.time + FindWindow;
        }

        private void Update()
        {
            if (_applied)
            {
                Destroy(this);
                return;
            }

            // FreshItemDrop.Start() 在若干帧后才创建粒子，这里等到它出现再改色。
            ParticleSystem ps = GetComponentInChildren<ParticleSystem>(true);
            if (ps == null)
            {
                if (Time.time > _deadline)
                {
                    Destroy(this);
                }
                return;
            }

            Apply(ps);
            _applied = true;
            Destroy(this);
        }

        private static void Apply(ParticleSystem ps)
        {
            Color gold = GardenerLuckyFlash.GoldOutlineColor;

            // colorOverLifetime 决定粒子最终颜色：若为渐变且启用，保留原 alpha 淡出、把颜色换为金色；
            // 其它情况（含未启用）直接把 startColor 设为金色。二者只动其一，避免重复染色导致颜色偏暗。
            ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
            if (col.enabled && col.color.mode == ParticleSystemGradientMode.Gradient)
            {
                // 保留原 gradient 的 alphaKeys（淡出节奏不变），只把颜色关键帧换成金色。
                Gradient gradient = col.color.gradient;
                GradientColorKey[] colorKeys = gradient.colorKeys;
                for (int i = 0; i < colorKeys.Length; i++)
                {
                    colorKeys[i].color = gold;
                }

                gradient.colorKeys = colorKeys;
                col.color = gradient;
            }
            else
            {
                ParticleSystem.MainModule main = ps.main;
                main.startColor = gold;
            }
        }
    }

    // Together validates remote hits and calls DamageBuilding before replaying the attack animation.
    internal static class GardenerGlovesNetworkAttack
    {
        internal static void Prefix(Body __0, BuildingEntity __2, out (Body Attacker, BuildingEntity Target) __state)
        {
            __state = (GardenerGlovesFeature.CurrentAttacker, GardenerGlovesFeature.CurrentNetworkTarget);
            if (!NetSync.IsHost) return;
            GardenerGlovesFeature.CurrentAttacker = __0;
            GardenerGlovesFeature.CurrentNetworkTarget = __2;
        }

        internal static void Finalizer((Body Attacker, BuildingEntity Target) __state)
        {
            GardenerGlovesFeature.CurrentAttacker = __state.Attacker;
            GardenerGlovesFeature.CurrentNetworkTarget = __state.Target;
        }
    }

    [HarmonyPatch(typeof(Body), nameof(Body.Attack))]
    internal static class GardenerGlovesAttackPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Body __instance, out Body __state)
        {
            __state = GardenerGlovesFeature.CurrentAttacker;
            GardenerGlovesFeature.CurrentAttacker = __instance;
        }

        [HarmonyFinalizer]
        private static void Finalizer(Body __state)
        {
            GardenerGlovesFeature.CurrentAttacker = __state;
        }
    }

    [HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.CheckSeating))]
    internal static class GardenerGlovesSeatingSuppressPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            GardenerGlovesFeature.SuppressSeatingDepth++;
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            GardenerGlovesFeature.SuppressSeatingDepth = Mathf.Max(0, GardenerGlovesFeature.SuppressSeatingDepth - 1);
        }
    }

    [HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.CheckDamage))]
    internal static class GardenerGlovesHarvestPatch
    {
        [HarmonyPrefix]
        private static void Prefix(BuildingEntity __instance, bool ___didDestroyRoutine, out bool __state)
        {
            var target = GardenerGlovesFeature.CurrentNetworkTarget;
            __state = !NetSync.IsClient && (target == null || target == __instance) &&
                !___didDestroyRoutine && !__instance.indestructible && __instance.health < 0.5f;
        }

        [HarmonyPostfix]
        private static void Postfix(BuildingEntity __instance, bool __state)
        {
            if (!__state || GardenerGlovesFeature.SuppressSeatingDepth > 0)
            {
                return;
            }

            Body attacker = GardenerGlovesFeature.CurrentAttacker;
            if (attacker == null)
            {
                return;
            }

            GardenerGlovesFeature.OnHarvestDestroyed(__instance, attacker);
        }
    }

    [HarmonyPatch(typeof(Item), "Awake")]
    internal static class GardenerGlovesSpawnCapturePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Item __instance)
        {
            if (GardenerGlovesFeature.SpawnCaptureBuffer != null && __instance != null)
            {
                GardenerGlovesFeature.SpawnCaptureBuffer.Add(__instance);
            }
        }
    }

    /// <summary>
    /// 物品名在所有 UI 位置（物品栏格子、手持文本、悬浮标题）统一改名：
    /// 沙丘本地视角下这同一件手套显示为「屠夫手套」，其它角色保持「园丁手套」。
    /// 只替换名字子串，保留原版的收藏标记/潮湿前缀/耐久百分比后缀；不改 id、贴图、实际数据。
    /// </summary>
    [HarmonyPatch(typeof(Item), "get_fullName")]
    internal static class GardenerGlovesDisplayNamePatch
    {
        private static void Postfix(Item __instance, ref string __result)
        {
            if (__instance == null || !string.Equals(__instance.id, GardenerGlovesItem.Id, StringComparison.Ordinal) ||
                !GardenerGlovesItem.LocalIsDune || string.IsNullOrEmpty(__result))
            {
                return;
            }

            // 识别失败时游戏内部用的是未知物品名，替换无意义且会与描述不一致，直接跳过。
            if (__instance.Stats != null && !__instance.Stats.rec.recognizable)
            {
                return;
            }

            string garden = LocalizedText.IsChinese() ? "园丁手套" : "Gardener's Gloves";
            string butcher = LocalizedText.IsChinese() ? GardenerGlovesItem.ButcherNameZh : GardenerGlovesItem.ButcherNameEn;
            __result = __result.Replace(garden, butcher);
        }
    }

    /// <summary>
    /// 同一件手套在沙丘视角下的悬浮描述改为屠夫文案，其它角色保持原文。
    /// 只改悬浮提示文本，不改物品 id / 贴图 / 实际数据；判定用本地玩家角色，做到各主机各看各的。
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.ItemHoverDescription))]
    internal static class GardenerGlovesNamePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Item item, ref (string, string) __result)
        {
            if (item == null || !string.Equals(item.id, GardenerGlovesItem.Id, StringComparison.Ordinal) ||
                !GardenerGlovesItem.LocalIsDune)
            {
                return;
            }

            // 识别失败时原版已把名字和描述都换成"未知物品"，这里不能再塞屠夫描述，
            // 否则就出现"看不到名字却能看到描述"的不一致。
            if (item.Stats == null || !item.Stats.rec.recognizable)
            {
                return;
            }

            // 只替换描述的第一段（物品 JSON 里的 desc），保留原版随后追加的重量/穿戴部位/交易价值等行。
            string gardenDesc = item.Stats.description;
            string butcherDesc = LocalizedText.IsChinese() ? GardenerGlovesItem.ButcherDescZh : GardenerGlovesItem.ButcherDescEn;
            string result = __result.Item2;
            if (string.IsNullOrEmpty(result))
            {
                return;
            }

            if (!string.IsNullOrEmpty(gardenDesc) && result.StartsWith(gardenDesc, StringComparison.Ordinal))
            {
                __result.Item2 = butcherDesc + result.Substring(gardenDesc.Length);
            }
            else
            {
                // 兜底：原版在描述后追加 \n\n，用第一个双换行切出描述主体，其余原样保留。
                int split = result.IndexOf("\n\n", StringComparison.Ordinal);
                __result.Item2 = split >= 0 ? butcherDesc + result.Substring(split) : butcherDesc;
            }
        }
    }
}
