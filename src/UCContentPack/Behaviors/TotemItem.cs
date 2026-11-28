using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 不死图腾? —— A 侧物品。
    ///
    /// 规则（用户 2026-11-24 定稿）：
    ///   · 只在主手 / 副手 / 嘴部槽位生效；
    ///   · 角色因失能（昏迷）或肢体被吃/被截肢而被迫丢下它时触发；
    ///   · 自己主动丢、睡觉前放下、抑郁自杀前腾手、断骨/脱臼松手 —— 都不触发；
    ///   · 触发后一次性消耗，给身体挂一层"额外生命"（见 TotemShield）。
    ///
    /// 为什么不用 Harmony 改 InventorySlot：
    ///   原版手部槽位带 dropWhenUnconscious，失能时自己会把东西丢出来；
    ///   我们只需要在物品离手的那一帧判断"为什么离手"，就能把几种情况分开。
    ///   这样 B 侧要拦"黏手"时也不用跟我们抢同一个补丁。
    /// </summary>
    public sealed class TotemItem : MonoBehaviour
    {
        private Item item;

        /// <summary>上一次被放在哪个槽位。只有从槽位里掉出来才算"脱手"。</summary>
        private InventorySlot lastSlot;

        private Body lastBody;

        /// <summary>true = 这件物品当前处于"可能触发"的状态（刚被人拿着）。</summary>
        private bool armed;

        /// <summary>失能后还拿在手上的持续时间。原版槽位没松手时用来兜底。</summary>
        private float unconsciousTime;

        private void Start()
        {
            item = GetComponent<Item>();
            TotemSound.Preload();
        }

        private void Update()
        {
            if (item == null)
            {
                return;
            }

            Transform parent = transform.parent;

            if (parent != null)
            {
                InventorySlot slot = parent.GetComponent<InventorySlot>();
                if (slot != null)
                {
                    // 被角色拿在某个槽位里：记住它，等它掉出来。
                    lastSlot = slot;
                    lastBody = slot.body;
                    armed = true;

                    TickHeld(slot);
                }
                else
                {
                    // 被装进箱子/背包容器：不算拿在手上，清掉待触发状态。
                    armed = false;
                    lastSlot = null;
                    lastBody = null;
                    unconsciousTime = 0f;
                }

                return;
            }

            // 已经在世界上了，而且不是从槽位里掉出来的（比如刚刷出来）——不管。
            if (!armed)
            {
                return;
            }

            armed = false;

            InventorySlot slotRef = lastSlot;
            Body bodyRef = lastBody;
            lastSlot = null;
            lastBody = null;

            TryTrigger(slotRef, bodyRef);
        }

        /// <summary>
        /// 拿在手上时的兜底：
        /// 原版手部槽位一般会自己松手，但嘴部槽位不一定；这里等 0.25 秒还拿着就替它松手。
        /// 只对"活着 + 没睡觉 + 意识没了"生效，正常站立时永远不动。
        /// </summary>
        private void TickHeld(InventorySlot slot)
        {
            Body body = slot.body;
            Limb limb = slot.limb;
            if (body == null || limb == null)
            {
                unconsciousTime = 0f;
                return;
            }

            if (!slot.isHand && !limb.isHead)
            {
                unconsciousTime = 0f;
                return;
            }

            if (!body.alive || body.sleeping || body.conscious || InCutscene())
            {
                unconsciousTime = 0f;
                return;
            }

            unconsciousTime += Time.deltaTime;
            if (unconsciousTime >= 0.25f)
            {
                unconsciousTime = 0f;
                body.DropItem(slot.slot);
            }
        }

        private static bool InCutscene()
        {
            WorldGeneration world = WorldGeneration.world;
            return world != null && world.cutsceneActive;
        }

        private void TryTrigger(InventorySlot slot, Body body)
        {
            if (slot == null || body == null)
            {
                return;
            }

            // 剧情过场（换层黑屏、结局）里不触发。
            if (InCutscene())
            {
                return;
            }

            // 真死不算复活。
            if (!body.alive)
            {
                return;
            }

            // 睡觉（包括精力耗尽被强制睡着）不算失能。
            if (body.sleeping)
            {
                return;
            }

            Limb limb = slot.limb;
            if (limb == null)
            {
                return;
            }

            // 只在主手、副手、嘴部（头部槽位）生效。
            if (!slot.isHand && !limb.isHead)
            {
                return;
            }

            bool limbLost = limb.dismembered;   // 被长老吃掉 / 自己截肢 / 队友截肢
            bool knockedOut = !body.conscious;  // 昏迷：疼痛休克、血压过低、缺氧、被打晕……

            // 清醒着主动丢、睡觉前放下、抑郁自杀前腾手、断骨/脱臼松手：
            // 这几种 limbLost 和 knockedOut 都是 false，直接不触发。
            if (!limbLost && !knockedOut)
            {
                return;
            }

            Plugin.Log?.LogInfo($"[不死图腾] 触发：{Describe(slot, body, limbLost)}");

            TotemShield.Apply(body);
            Destroy(gameObject);
        }

        private static string Describe(InventorySlot slot, Body body, bool limbLost)
        {
            // 嘴部槽位在游戏里可能也被标成 isHand，先判 isHead，日志才不会把嘴部写成副手。
            string where = slot.limb != null && slot.limb.isHead
                ? "嘴部"
                : (slot.isHand ? (slot.isMainHand ? "主手" : "副手") : "其他槽位");
            string why = limbLost
                ? "肢体断离"
                : $"失能（意识 {body.consciousness:0}）";
            return $"{where} · {why}";
        }
    }
}
