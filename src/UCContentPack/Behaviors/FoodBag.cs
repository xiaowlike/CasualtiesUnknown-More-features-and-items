using System;
using System.Collections.Generic;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 食物保鲜袋。
    ///
    /// 两种袋子的容量、耐久和腐坏条件由各自的物品 JSON 定义，容器逻辑由原版处理。
    ///
    /// 这个类只做两件原版做不到的事：
    ///   1. 限制只能装食物（原版 tagRestriction 只能按 tag 白名单，食物没有统一 tag）
    ///   2. 减慢袋内食物的腐坏，并在取出后恢复原速。
    ///
    /// 判定"是不是食物"用 id 白名单 + tag 兜底：原版 42 种可直接吃的、
    /// 5 种农作物食材可放，另有 10 种明确禁用（纤维、菌块、血囊等）。
    /// </summary>
    internal static class FoodBag
    {
        /// <summary>物品 id。改这个要同步改 JSON 文件名和贴图名。</summary>
        public const string Id = "ucb_foodbag";

        /// <summary>腰挂版保鲜袋（可穿戴，独立栏位）的物品 id。</summary>
        public const string WaistId = "ucb_waistbag";

        /// <summary>这个 id 是不是我们的保鲜袋（手拿版或腰挂版）。</summary>
        internal static bool IsFoodBagId(string id)
        {
            return string.Equals(id, Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, WaistId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 保鲜倍数：放进袋子里的食物，保质期是外面的 3.3 倍。
        /// 玩家要的语义是"总耐久 ×3.3、剩余耐久 ×3.3"，也就是腐坏速度降到 1/3.3。
        /// </summary>
        internal const float PreserveFactor = 3.3f;

        /// <summary>袋内腐坏速度倍率（= 1 / 3.3 ≈ 0.303）。</summary>
        internal const float BagDecayMultiplier = 1f / PreserveFactor;

        /// <summary>注册生成袋子和查询保鲜状态的调试命令。</summary>
        internal static void RegisterConsoleCommands()
        {
            try
            {
                ConsoleCommandRegistry.Register("foodbag", "给自己一个食物保鲜袋（调试用）。", delegate
                {
                    var cam = PlayerCamera.main;
                    var body = cam != null ? cam.body : null;
                    if (body == null)
                    {
                        return;
                    }

                    var go = Utils.Create(Id, body.transform.position, 1f);
                    var item = go != null ? go.GetComponent<Item>() : null;
                    if (item == null)
                    {
                        Plugin.Log?.LogWarning("[保鲜袋] 生成失败。");
                        return;
                    }

                    var cont = item.GetComponent<Container>();
                    Plugin.Log?.LogInfo(cont != null
                        ? $"[保鲜袋] 生成成功，容器容量 {cont.maxWeight}u，负重倍率 {cont.encumberanceMult}"
                        : "[保鲜袋] ⚠ 生成的物品没有 Container 组件");

                    body.AutoPickUpItem(item);
                });

                ConsoleCommandRegistry.Register("waistbag", "给自己一个保鲜腰包（调试用）。", delegate
                {
                    var cam = PlayerCamera.main;
                    var body = cam != null ? cam.body : null;
                    if (body == null)
                    {
                        return;
                    }

                    var go = Utils.Create(WaistId, body.transform.position, 1f);
                    var item = go != null ? go.GetComponent<Item>() : null;
                    if (item == null)
                    {
                        Plugin.Log?.LogWarning("[保鲜腰包] 生成失败。");
                        return;
                    }

                    Plugin.Log?.LogInfo("[保鲜腰包] 生成成功。");
                    body.AutoPickUpItem(item);
                });

                ConsoleCommandRegistry.Register("foodbagdump", "列出保鲜袋里的食物及其腐坏状态（调试用）。", delegate
                {
                    try
                    {
                        var cam = PlayerCamera.main;
                        var body = cam != null ? cam.body : null;
                        if (body == null)
                        {
                            return;
                        }

                        // 在身上找我们的袋子
                        Item bag = null;
                        foreach (var it in body.GetComponentsInChildren<Item>(true))
                        {
                            if (it != null && IsFoodBagId(it.id))
                            {
                                bag = it;
                                break;
                            }
                        }

                        if (bag == null)
                        {
                            Plugin.Log?.LogInfo("[保鲜袋] 身上没有找到保鲜袋。");
                            return;
                        }

                        Plugin.Log?.LogInfo($"[保鲜袋] 袋内物品 {bag.transform.childCount} 件，"
                            + $"袋内倍率 {BagDecayMultiplier:0.###}（保鲜 ×{PreserveFactor}）");

                        foreach (Transform child in bag.transform)
                        {
                            var it = child != null ? child.GetComponent<Item>() : null;
                            if (it == null)
                            {
                                continue;
                            }

                            bool inBag = IsInFoodBag(it);
                            var span = it.TimeUntilDecayed();
                            Plugin.Log?.LogInfo(
                                $"[保鲜袋]   {it.id} | 食物={IsFood(it)} | 在袋内={inBag}"
                                + $" | condition={it.condition:0.###}"
                                + $" | decayMultiplier={it.decayMultiplier:0.###}"
                                + $" | 剩余={span.TotalMinutes:0.#} 分钟");
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log?.LogWarning("[保鲜袋] dump 失败：" + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[保鲜袋] 注册调试命令失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 原版所有可食用物品的 id。
        /// 从 Item.cs 里 useAction 调用了 body.Eat 的条目提取，共 42 个。
        /// 用 id 白名单而不是 decayMinutes —— 衣服、背包、手电也有 decayMinutes，
        /// 但它们的 decayInfo 非 0，不能当食物。
        /// </summary>
        private static readonly HashSet<string> VanillaFood = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "animalflesh", "banana", "blobflesh", "bloodsac", "bread", "browncap",
            "bucketofchicken", "burger", "cactusflesh", "cake", "candybar", "cereal",
            "chips", "chocolatebar", "cookies", "dogfood", "dryfoliage", "experimentflesh",
            "exposedcore", "fleshchunk", "foliage", "foliagemeal", "frigiantfruit",
            "funguschunk", "geofruit", "hardcandy", "heatfernsponge", "helluce",
            "internalorgans", "mushpear", "nutrientbar", "pancake", "paprikash",
            "pemmican", "pizzaslice", "popcorn", "popfruit", "redfoliage",
            "spicevineleaf", "steak", "stonefruitopen", "venomgland",
        };

        /// <summary>
        /// 农作物与食材：本身不能直接吃（没有 Eat 动作），但会腐坏、要保鲜的东西。
        /// 这类不是"食物"，靠 useAction 提取会漏掉，所以单独列。
        /// </summary>
        private static readonly HashSet<string> Crops = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ryebulb",          // 垂麦球囊
            "ryeflour",         // 垂麦粉
            "aquapple",         // 水芦果
            "mushtail",         // 安眠尾
            "bulbskin",         // 炮果皮
        };

        /// <summary>
        /// 虽然能吃，但明确不许放进袋子的东西。
        /// 纤维类、菌块、血囊这些是"当食物吃"的素材，玩家不希望它们占保鲜空间。
        /// </summary>
        private static readonly HashSet<string> BannedFood = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "foliage",          // 植物纤维
            "redfoliage",       // 赤色纤维
            "dryfoliage",       // 干燥植物纤维
            "funguschunk",      // 菌类块
            "bloodsac",         // 血囊
            "stonefruitclosed", // 闭合石果（打开后的「石果」可以放）
            "musharm",          // 水芦藤
            "glowplantfruit",   // 发光果
            "bunchunk",         // 凝血菇块
            "roselight",        // 发光玫瑰
        };

        /// <summary>这个物品是不是食物。</summary>
        internal static bool IsFood(Item item)
        {
            if (item == null || item.Stats == null)
            {
                return false;
            }

            if (BannedFood.Contains(item.id))
            {
                return false;
            }

            if (VanillaFood.Contains(item.id) || Crops.Contains(item.id))
            {
                return true;
            }

            // 自定义食物（比如 A 侧的烤肉）靠标签兜底
            try
            {
                var tags = item.Stats.GetTags();
                if (tags != null)
                {
                    for (int i = 0; i < tags.Length; i++)
                    {
                        var t = tags[i];
                        if (string.Equals(t, "meat", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(t, "fruit", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(t, "food", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // 读不到标签就当不是食物
            }

            return false;
        }

        /// <summary>
        /// 物品是不是装在我们这个袋子里。
        ///
        /// 沿父链逐级向上找，而不是只看直接父节点：原版 LoadItem 是把物品
        /// SetParent 到容器自己身上，但背包套袋子、或者别的 mod 加了一层
        /// 中间节点时，直接父节点就不一定是袋子了。多走几层没有代价。
        /// </summary>
        internal static bool IsInFoodBag(Item item)
        {
            try
            {
                if (item == null)
                {
                    return false;
                }

                Transform t = item.transform.parent;
                for (int depth = 0; t != null && depth < 8; depth++, t = t.parent)
                {
                    var bag = t.GetComponent<Item>();
                    if (bag == null || !IsFoodBagId(bag.id))
                    {
                        continue;
                    }

                    // 确认这层确实是"装东西的容器"，而不是别的同名物品
                    if (t.GetComponent<Container>() != null)
                    {
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 袋内食物保鲜。
    ///
    /// 语义（玩家要求）：进袋子后总耐久和剩余耐久都 ×3.3，出袋子 ÷3.3。
    /// 实现上就是让 HandleDecay 里的速度倍率从 1 变成 1/3.3，
    /// 这样 condition 掉得慢 3.3 倍，面板上的"还有多久腐坏"也自动变长 3.3 倍
    /// （TimeUntilDecayed 内部同样乘了 decayMultiplier）。
    ///
    /// ⚠ 历史教训：早先写成 `*= 0.3` / `/= 0.3` 的**相对**运算。
    /// decayMultiplier 是持久字段，只要后缀少跑一次就再也还原不回来，
    /// 累积下去逼近 0 → 食物永久停止腐坏，而且写进存档。
    ///
    /// 现在一律用**绝对赋值**（幂等）：
    ///   袋内 → decayMultiplier = 1/3.3
    ///   袋外 → decayMultiplier = 1
    /// 无论跑多少次、中途存档读档，结果都一样，不存在累积误差。
    ///
    /// 只接管食物，并且只改「原版值 1 / 我们的 0.303 / 旧版留下的 0」这三种值，
    /// 不会误伤手电、提灯这类合法把 decayMultiplier 设为 0 的物品。
    /// </summary>
    [HarmonyPatch(typeof(Item), "HandleDecay")]
    internal static class FoodBagDecayPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Item __instance)
        {
            try
            {
                if (__instance == null || !FoodBag.IsFood(__instance))
                {
                    return;
                }

                float target = FoodBag.IsInFoodBag(__instance)
                    ? FoodBag.BagDecayMultiplier
                    : 1f;

                float cur = __instance.decayMultiplier;
                if (Mathf.Abs(cur - target) < 0.0001f)
                {
                    return;
                }

                // 只接管这三种：原版 1、我们的 0.303、旧版补丁留下的损坏值 0
                if (Mathf.Abs(cur - 1f) < 0.0001f
                    || Mathf.Abs(cur - FoodBag.BagDecayMultiplier) < 0.0001f
                    || cur <= 0.0001f)
                {
                    __instance.decayMultiplier = target;
                }
            }
            catch
            {
                // 出异常就按原版速度走，绝不改坏物品
            }
        }
    }

    /// <summary>
    /// 在物品详情里显示保鲜倍率。
    ///
    /// 原版 <c>PlayerCamera.ItemHoverDescription</c> 只在**按住 Shift**（或开了
    /// alwaysExpandDescriptions）时才拼出耐久时间、容量、可穿戴这些细节，
    /// 所以我们把这一行也放进同一个条件里，松开 Shift 就看不到，和原版信息层级一致。
    ///
    /// 颜色用 <c>#7fe8c9</c>（薄荷青）：比原版腐坏时间的 <c>#a2dec2</c> 更亮一点，
    /// 既和"保鲜"的语义对得上，又不会和上面那行可穿戴的 <c>#91d1ff</c> 混在一起。
    /// 图标复用 <c>index=5</c>（原版用来标腐坏时间的那一个）。
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), "ItemHoverDescription")]
    internal static class FoodBagDescPatch
    {
        private const string DecayMarker = "<color=#a2dec2><sprite index=5 tint=1>";
        private const string PreserveLine = "<color=#7fe8c9><sprite index=5 tint=1>保鲜：袋内食物保质期 ×3.3倍</color>";

        [HarmonyPostfix]
        private static void Postfix(Item item, ref (string, string) __result)
        {
            if (item == null || !FoodBag.IsFoodBagId(item.id) || string.IsNullOrEmpty(__result.Item2))
            {
                return;
            }

            string description = __result.Item2;
            int decayStart = description.IndexOf(DecayMarker, StringComparison.Ordinal);
            if (decayStart < 0)
            {
                return;
            }

            int decayEnd = description.IndexOf('\n', decayStart);
            __result.Item2 = decayEnd < 0
                ? description + "\n" + PreserveLine
                : description.Insert(decayEnd + 1, PreserveLine + "\n");
        }
    }

    /// <summary>只允许装食物。</summary>
    [HarmonyPatch(typeof(Container), "CanHoldItem")]
    internal static class FoodBagHoldPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Container __instance, Item item, ref bool __result)
        {
            try
            {
                var bag = __instance != null ? __instance.GetComponent<Item>() : null;
                if (bag == null || !FoodBag.IsFoodBagId(bag.id))
                {
                    return true;   // 不是保鲜袋，走原版
                }

                // 不是食物直接拒绝
                if (!FoodBag.IsFood(item))
                {
                    __result = false;
                    return false;
                }

                // 是食物：放行，让原版继续做容量和单件重量检查
                return true;
            }
            catch
            {
                return true;
            }
        }
    }
}
