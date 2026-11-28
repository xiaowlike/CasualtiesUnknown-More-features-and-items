using System.Collections.Generic;
using CUCoreLib.Registries;
using CUCoreLib.Data;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 心形吊坠。
    ///
    /// 两件事：
    ///   1. 胸部 15% 减伤 —— 走原版护甲通道：wearableArmor = 0.17，
    ///      原版公式是"伤害 ÷ (1 + 护甲和)"，1/1.17 ≈ 0.855，也就是 14.5% 减伤；
    ///   2. 戴着时韧性 +2，脱下来还回去。
    ///
    /// 韧性那 2 点是直接改 <c>body.skills.RES</c>（游戏没有"临时加成"字段），而 skills 会跟着存档一起存，
    /// 所以要处理"存档时正好戴着它"这件事：
    ///   存档前把加的那 2 点扣掉、存完再补回来（<see cref="HeartPendantSavePatch"/>）。
    ///   这样存档里永远是**基础值**，读档后组件按"刚穿上"重新加一次，不会越读档越高。
    /// </summary>
    public sealed class HeartPendantItem : MonoBehaviour, ICustomItemSetup
    {
        public const string Id = "uca_heart_pendant";

        /// <summary>临时韧性等级。</summary>
        internal const int ResilienceBonus = 2;

        private SpriteRenderer wornRenderer;
        private SpriteRenderer itemRenderer;
        private bool originalRenderingOff;

        /// <summary>场上所有活着的吊坠，存档补丁要用它找"谁正戴着"。</summary>
        private static readonly List<HeartPendantItem> Active = new List<HeartPendantItem>();

        private Item _item;
        private Skills _grantedSkills;
        private int _suspensions;
        private float _nextCheck;

        /// <summary>注册前调用：JSON 已经写好了部位，这里只兜底，防止漏填导致穿不上。</summary>
        public void OnSetup(CustomItemInfo info)
        {
            info.wearable = true;
            if (string.IsNullOrWhiteSpace(info.wearSlotId))
            {
                info.wearSlotId = "neck";
            }

            if (string.IsNullOrWhiteSpace(info.desiredWearLimb))
            {
                info.desiredWearLimb = "UpTorso";
            }
        }

        private void Awake()
        {
            _item = GetComponent<Item>();
            if (!Active.Contains(this))
            {
                Active.Add(this);
            }
        }

        private void OnDestroy()
        {
            Active.Remove(this);
            ClearWornVisual();

            RemoveBonus();
        }

        private void Update()
        {
            if (Time.time < _nextCheck)
            {
                return;
            }

            _nextCheck = Time.time + 0.5f;
            Skills current = TryGetWearer(out Body body) ? body.skills : null;
            if (_grantedSkills == current)
            {
                return;
            }

            RemoveBonus();
            if (current != null)
            {
                _grantedSkills = current;
                ChangeResilience(current, ResilienceBonus);
                Plugin.Log?.LogInfo($"[吊坠] 戴上后韧性 {current.RES - ResilienceBonus} → {current.RES}");
            }
        }

        private void LateUpdate()
        {
            if (!TryGetWearer(out Body body) || !_item.transform.parent.TryGetComponent<SpriteRenderer>(out var torso) ||
                torso.sprite == null || !ItemRegistry.TryGetCustomInfo(_item, out var info) || info.WornSprite == null)
            {
                ClearWornVisual();
                return;
            }

            if (wornRenderer == null)
            {
                var visual = new GameObject("uca_heart_pendant_worn", typeof(SpriteRenderer));
                wornRenderer = visual.GetComponent<SpriteRenderer>();
                itemRenderer = _item.GetComponent<SpriteRenderer>();
                originalRenderingOff = itemRenderer != null && itemRenderer.forceRenderingOff;
            }

            ApplyWornPlacement(body, torso, info.WornSprite, wornRenderer);
            if (itemRenderer != null) itemRenderer.forceRenderingOff = true;
        }

        internal static void ApplyWornPlacement(Body body, SpriteRenderer torso, Sprite sprite, SpriteRenderer worn)
        {
            var anchor = torso.transform;
            if (worn.transform.parent != anchor) worn.transform.SetParent(anchor, false);
            Vector2 torsoSize = torso.sprite.bounds.size;
            Vector2 torsoCenter = torso.sprite.bounds.center;
            float forward = body.isRight == (anchor.lossyScale.x >= 0f) ? 1f : -1f;
            float scale = torsoSize.y * 0.82f / sprite.bounds.size.y;
            float neckY = torso.sprite.bounds.max.y - torsoSize.y * 0.045f;
            worn.transform.localPosition = new Vector3(
                torsoCenter.x + forward * torsoSize.x * 0.32f,
                neckY - sprite.bounds.max.y * scale, 0f);
            worn.transform.localRotation = Quaternion.identity;
            worn.transform.localScale = new Vector3(forward * scale, scale, 1f);

            worn.sprite = sprite;
            worn.sortingLayerID = torso.sortingLayerID;
            worn.sortingOrder = torso.sortingOrder + 12;
            worn.sharedMaterial = torso.sharedMaterial;
            worn.color = torso.color;
        }

        private void OnDisable() => ClearWornVisual();

        private void ClearWornVisual()
        {
            if (itemRenderer != null) itemRenderer.forceRenderingOff = originalRenderingOff;
            itemRenderer = null;
            if (wornRenderer == null) return;
            wornRenderer.gameObject.SetActive(false);
            Destroy(wornRenderer.gameObject);
            wornRenderer = null;
        }

        private void RemoveBonus()
        {
            if (_grantedSkills != null && _suspensions == 0)
            {
                ChangeResilience(_grantedSkills, -ResilienceBonus);
                Plugin.Log?.LogInfo($"[吊坠] 取下后韧性 {_grantedSkills.RES + ResilienceBonus} → {_grantedSkills.RES}");
            }

            _grantedSkills = null;
            _suspensions = 0;
        }

        /// <summary>只有直接穿在肢体上的吊坠才会修正到颈口并提供韧性加成。</summary>
        private bool TryGetWearer(out Body body)
        {
            body = null;

            if (_item == null)
            {
                _item = GetComponent<Item>();
            }

            if (_item == null || _item.Stats == null || _item.transform.parent == null)
            {
                return false;
            }

            Limb parentLimb = _item.transform.parent.GetComponent<Limb>();
            if (parentLimb == null || parentLimb.body == null)
            {
                return false;
            }

            var torso = PendantWearSync.ConfirmWornSeat(parentLimb.body, _item);
            if (torso == null)
            {
                return false;
            }

            Item worn = torso.body.GetWearableBySlotID(_item.Stats.wearSlotId, torso);
            if (worn != _item)
            {
                return false;
            }

            body = torso.body;
            return true;
        }

        private static void ChangeResilience(Skills skills, int delta)
        {
            skills.RES += delta;
            skills.UpdateExpBoundaries();
        }

        internal static void SuspendBonuses(Skills only = null)
        {
            foreach (var pendant in Active)
            {
                if (pendant == null || pendant._grantedSkills == null ||
                    (only != null && pendant._grantedSkills != only))
                {
                    continue;
                }

                if (pendant._suspensions++ == 0)
                {
                    ChangeResilience(pendant._grantedSkills, -ResilienceBonus);
                }
            }
        }

        internal static void ResumeBonuses(Skills only = null)
        {
            foreach (var pendant in Active)
            {
                if (pendant == null || pendant._suspensions == 0 ||
                    (only != null && pendant._grantedSkills != only))
                {
                    continue;
                }

                if (--pendant._suspensions == 0)
                {
                    ChangeResilience(pendant._grantedSkills, ResilienceBonus);
                }
            }
        }
    }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveGame))]
    internal static class HeartPendantSavePatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            HeartPendantItem.SuspendBonuses();
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            HeartPendantItem.ResumeBonuses();
        }
    }

    // 升级按基础韧性算。临时等级参与技能效果，经验仍按原来的门槛结算。
    [HarmonyPatch(typeof(Skills), nameof(Skills.AddExp))]
    internal static class HeartPendantExperiencePatch
    {
        [HarmonyPrefix]
        private static void Prefix(Skills __instance, int stat)
        {
            if (stat == 1)
            {
                HeartPendantItem.SuspendBonuses(__instance);
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(Skills __instance, int stat)
        {
            if (stat == 1)
            {
                HeartPendantItem.ResumeBonuses(__instance);
            }
        }
    }

    /// <summary>
    /// 去掉工具提示里自动生成的「减伤性能：17%」那一行。
    ///
    /// 原版 PlayerCamera.ItemHoverDescription 在 wearableArmor > 0 时会追加
    /// 「减伤性能：{护甲×100}%」。吊坠的防护已经写在描述里（护甲：0.17），
    /// 再挂一行 17% 会和「胸部伤害 -15%」互相打架，所以只对这件物品过滤掉。
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.ItemHoverDescription))]
    internal static class PendantTooltipPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Item item, ref (string, string) __result)
        {
            // 元组是 (名字, 描述)，要过滤的是描述
            if (item == null || item.id != HeartPendantItem.Id || string.IsNullOrEmpty(__result.Item2))
            {
                return;
            }

            string label = Locale.GetOther("itemwearableprotection");
            if (string.IsNullOrEmpty(label))
            {
                return;
            }

            var kept = new List<string>();
            foreach (string line in __result.Item2.Split('\n'))
            {
                if (!line.Contains(label))
                {
                    kept.Add(line);
                }
            }

            __result.Item2 = string.Join("\n", kept);
        }
    }
}
