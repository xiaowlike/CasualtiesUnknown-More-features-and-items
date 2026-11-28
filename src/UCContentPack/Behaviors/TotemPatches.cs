using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// ESC 菜单里的自爆按钮走的是 <see cref="PlayerCamera.StartSelfDestruct"/>。
    /// 原版一旦启动就必死（协程里 4 秒后把脑组织和意识清零），没有取消接口。
    ///
    /// 所以这里在"按下按钮"的那一刻拦一道：手里/嘴里有图腾就先消耗图腾，
    /// 然后直接拦掉整个自爆流程（return false），人活下来。
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), "StartSelfDestruct")]
    internal static class TotemSelfDestructPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerCamera __instance)
        {
            var body = __instance != null ? __instance.body : null;
            if (body == null)
            {
                return true;
            }

            if (NetSync.IsClient && TotemDriverB.FindTotemSlot(body) >= 0)
            {
                if (!NetSync.RequestTotemForSelfDestruct())
                {
                    __instance.DoAlert("图腾请求未送达房主");
                }
                return false;
            }

            if (TotemDriverB.TryTrigger(body, "自爆按钮"))
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// 睡觉（TakeANap）会先把手里的东西放下。TakeANap 内部是同步调用三次 DropItem，
    /// 所以这里用一个开关把这段时间标出来，让"不撒手"的补丁放行判断能识别。
    /// </summary>
    [HarmonyPatch(typeof(Body), "TakeANap")]
    internal static class TotemNapPatch
    {
        internal static bool InNap;

        [HarmonyPrefix]
        private static void Before()
        {
            InNap = true;
        }

        // 用 Finalizer 而不是 Postfix：方法中途抛异常时也要把开关关掉，
        // 否则会一直停留在"正在睡觉"，导致图腾永远不许放下
        [HarmonyFinalizer]
        private static void Finally()
        {
            InNap = false;
        }
    }

    /// <summary>
    /// "永远不会撒手" —— 真正的强制脱手走的是这条路径。
    ///
    /// InventorySlot.Update() 里有：
    ///     if (dropWhenUnconscious &amp;&amp; limb &amp;&amp; !canPickUp) body.DropItem(slot);
    /// 而 canPickUp 要求"人清醒 + 肢体还有力气（totalForce ≥ 0.1）+ 头部没脱臼/没毁容"。
    /// 所以昏迷、手臂废掉、脑震荡导致头部没力气时，槽位会变红并且每帧把东西扔出去。
    ///
    /// 这里只拦"槽位自己都不可用"的情况，玩家清醒时正常的换手/拖动（canPickUp 为真）照旧放行。
    /// </summary>
    [HarmonyPatch(typeof(Body), "DropItem")]
    [HarmonyPatch(new[] { typeof(int) })]
    internal static class TotemNeverDropSlotPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Body __instance, int slot)
        {
            if (__instance == null || __instance.slots == null)
            {
                return true;
            }

            if (slot < 0 || slot >= __instance.slots.Length)
            {
                return true;
            }

            var target = __instance.slots[slot];
            if (target == null)
            {
                return true;
            }

            var item = __instance.GetItem(slot);
            if (item == null || item.id != TotemItemB.Id)
            {
                return true;
            }

            // 睡觉时不许把手里的图腾放下
            if (TotemNapPatch.InNap)
            {
                return false;
            }

            // 槽位不可用 = 系统在强制脱手，不是玩家在操作
            if (!target.canPickUp)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// 捡起来的那一刻就判定。
    ///
    /// 为什么需要：手部槽位在脑震荡 / 昏迷 / 手臂废掉时 canPickUp = false，
    /// 捡起的东西根本进不了手（FirstEmptySlot 会跳过这些槽位），只能落到背包里。
    /// 而"必须拿在手上才触发"的判定此时永远不成立 —— 于是"先中招、后捡图腾"就永远不触发。
    ///
    /// 这里在 PickUpItem 之后补一刀：只要是"从地上或容器里抓起来"（不是在身上的槽位之间挪动），
    /// 且当前已经满足触发条件，就立刻结算。
    /// </summary>
    [HarmonyPatch(typeof(Body), "PickUpItem")]
    internal static class TotemPickupPatch
    {
        [HarmonyPrefix]
        private static void Before(Body __instance, Item item, out bool __state)
        {
            __state = __instance != null && item != null && __instance.HoldingItem(item);
        }

        [HarmonyPostfix]
        private static void After(Body __instance, Item item, int slot, bool __state)
        {
            if (__state || __instance == null || item == null || item.id != TotemItemB.Id)
            {
                return;
            }

            // 只有放进"手"或"嘴"才算持有。
            // Body.PickUpItem 对所有槽位都会调用（上/中/下背部、腰包……），
            // 不判槽位类型的话，把图腾塞进背包槽也会触发 —— 这不符合"必须手持"的设计。
            // （塞进袋子没事，是因为那走的是 Container.LoadItem，不经过这里。）
            if (__instance.slots == null || slot < 0 || slot >= __instance.slots.Length ||
                __instance.GetItem(slot) != item)
            {
                return;
            }

            var target = __instance.slots[slot];
            bool handOrMouth = target != null &&
                               (target.isHand || (target.limb != null && target.limb.isHead));
            if (!handOrMouth)
            {
                return;
            }

            // 只有房主（或单机）在拾取瞬间结算。客机不判定 ——
            // 否则一个图腾会被客机和房主各消耗一次（物品销毁不跨机同步）。
            if (!TotemDriverB.IsAuthority())
            {
                return;
            }

            string reason = TotemDriverB.EvaluateFor(__instance);
            if (reason != null)
            {
                TotemDriverB.TryTriggerItem(__instance, item, reason);
            }
        }
    }

    /// <summary>
    /// 兜底：有些地方直接调 DropItem(Item)，不经过槽位下标。
    /// 人不清醒时同样不许撒手。
    /// </summary>
    [HarmonyPatch(typeof(Body), "DropItem")]
    [HarmonyPatch(new[] { typeof(Item) })]
    internal static class TotemNeverDropPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Body __instance, Item item)
        {
            if (__instance == null || item == null || item.id != TotemItemB.Id)
            {
                return true;
            }

            // 人是清醒的就放行：那是玩家自己在操作
            if (__instance.conscious)
            {
                return true;
            }

            return false;
        }
    }
}
