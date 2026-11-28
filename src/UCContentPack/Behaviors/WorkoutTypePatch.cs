using System.Collections.Generic;
using HarmonyLib;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 只做一件事：记下"哪个身体正在做第几种锻炼"。
    ///
    /// 为什么需要它：原版锻炼类型只有 0/1/2，哑铃用 3 和 4 这两个不存在的值走原版流程。
    /// 联机模组会把类型原样转发给所有机器，所以每台机器都能看到同样的数字；
    /// 但游戏本身不会把类型存下来，所以这里自己记一份。
    ///
    /// 这个补丁只读不写，永远返回 true，不改变任何原有行为，不会和联机模组打架。
    /// 优先级设成最高，保证它一定先执行。
    /// </summary>
    [HarmonyPatch(typeof(Body), "DoWorkout")]
    internal static class WorkoutTypePatch
    {
        /// <summary>身体 → 锻炼类型（只记录哑铃相关的两种）。</summary>
        internal static readonly Dictionary<Body, int> DumbbellWorkouts = new Dictionary<Body, int>();

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Record(Body __instance, Body.WorkoutType type)
        {
            if (__instance == null)
            {
                return;
            }

            int value = (int)type;
            if (value == DumbbellWorkoutDriver.TypeStandalone || value == DumbbellWorkoutDriver.TypeCombo)
            {
                DumbbellWorkouts[__instance] = value;
            }
            else
            {
                DumbbellWorkouts.Remove(__instance);
            }
        }
    }

    /// <summary>
    /// 哑铃不能叼在嘴里（头部槽位）。
    /// 不用物品自带的"只能手持"标记，因为那会连带禁掉背包和背部槽位；
    /// 这里只拦"放进头部槽位"这一种情况，其余照常。
    /// </summary>
    [HarmonyPatch(typeof(Body), "PickUpItem")]
    internal static class DumbbellNoMouthPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Body __instance, Item item, int slot)
        {
            if (item == null || item.id != Behaviors.DumbbellItem.Id)
            {
                return true;
            }

            if (__instance == null || __instance.slots == null ||
                slot < 0 || slot >= __instance.slots.Length)
            {
                return true;
            }

            var target = __instance.slots[slot];
            if (target != null && target.limb != null && target.limb.isHead)
            {
                return false;
            }

            return true;
        }
    }
}
