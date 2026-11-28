using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using CUCoreLib.Networking;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 「烤肉」——一条配方，三种产出。
    ///
    /// 游戏里一条配方只能有一个结果，而"放什么肉就该出什么烤肉"要按材料决定。
    /// 所以这里做两件事：
    ///   1. 给三种生肉挂一个 <c>roastable</c> 品质，让配方只认它们
    ///      （不然 <c>meat</c> 品质会把肉排、巨大肉块也算进来，烤出来没法交代）；
    ///   2. 单机和联机都按游戏实际匹配到的生肉决定产物。
    ///
    /// 匹配顺序完全交给原版 <c>GetItemsForRecipe()</c>，这里不自己排序、不自己找物品。
    /// </summary>
    internal static class RoastRecipe
    {
        /// <summary>配方挂在哪个物品上（就是制作列表里那一行的名字和图标）。</summary>
        internal const string ResultId = "uca_roast_meat";

        /// <summary>生肉专用品质 id。界面上的名字在 <see cref="InjectLocale"/> 里写。</summary>
        internal const string QualityId = "rawmeat";

        private const string QualityNameZh = "生肉";
        private const string QualityNameEn = "Raw Meat";

        /// <summary>生肉 id → 烤熟后的 id。加新肉时在这里补一行，品质会自动挂上去。</summary>
        private static readonly Dictionary<string, string> Cooked = new Dictionary<string, string>
        {
            { "blobflesh", "uca_roast_blobflesh" },
            { "animalflesh", "uca_roast_animalflesh" },
            { "experimentflesh", "uca_roast_experimentflesh" },
        };

        internal static void Install()
        {
            TagRawMeats();

            var commitType = MultiplayerApi.ResolveKrokMpType("Together.CraftCommit");
            if (commitType == null)
            {
                return;
            }

            var commit = AccessTools.Method(commitType, "Commit");
            if (commit == null)
            {
                Plugin.Log?.LogWarning("[烤肉] 当前 Together 版本未找到联机制作入口。");
                return;
            }

            new Harmony(Plugin.Guid + ".roast-result").Patch(commit,
                transpiler: new HarmonyMethod(typeof(RoastRecipe), nameof(ResolveTogetherResult)));
        }

        private static IEnumerable<CodeInstruction> ResolveTogetherResult(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var commitType = MultiplayerApi.ResolveKrokMpType("Together.CraftCommit");
            var liftIngredients = AccessTools.Method(commitType, "LiftIngredients");
            var resultField = AccessTools.Field(typeof(Recipe), nameof(Recipe.result));
            var resultLoads = code.Where(instruction => instruction.LoadsField(resultField)).ToList();
            int lift = liftIngredients == null ? -1 : code.FindIndex(instruction => instruction.Calls(liftIngredients));

            // Together 传给 LiftIngredients 的第一个参数就是房主验证过的配方材料列表。
            if (resultLoads.Count != 1 || lift < 2 || lift >= code.IndexOf(resultLoads[0]) ||
                (code[lift - 2].opcode != OpCodes.Ldloc_S && code[lift - 2].opcode != OpCodes.Ldloc) ||
                code[lift - 1].opcode != OpCodes.Ldarg_3)
            {
                Plugin.Log?.LogWarning("[烤肉] 当前 Together 版本的材料匹配代码不兼容。");
                return code;
            }

            var resultLoad = resultLoads[0];
            var matchedLoad = code[lift - 2];
            var resolve = AccessTools.Method(typeof(RoastRecipe), nameof(ResolveCraftResult));
            int resultIndex = code.IndexOf(resultLoad);
            resultLoad.opcode = matchedLoad.opcode;
            resultLoad.operand = matchedLoad.operand;
            code.Insert(resultIndex + 1, new CodeInstruction(OpCodes.Call, resolve));
            return code;
        }

        /// <summary>
        /// 给生肉加品质。加完原版物品详情里会多一行「生肉 (1)」，这是有意的：
        /// 玩家能一眼看出这块肉能烤，配方也不会对着肉排（熟的）亮绿灯。
        ///
        /// 注意：原版每次生成世界都会重建 <c>Item.GlobalItems</c>（<c>WorldGeneration</c> 里调
        /// <c>Item.SetupItems()</c>），所以这里必须可重复调用 —— 由 <see cref="RoastQualityPatch"/>
        /// 挂在 SetupItems 之后，每次重建都补一遍。
        /// </summary>
        /// <returns>三块生肉是不是都已经挂上品质。</returns>
        internal static bool TagRawMeats()
        {
            if (Item.GlobalItems == null)
            {
                return false;
            }

            bool allTagged = true;

            foreach (string id in Cooked.Keys)
            {
                if (!Item.GlobalItems.TryGetValue(id, out ItemInfo info) || info == null)
                {
                    allTagged = false;
                    continue;
                }

                if (info.qualities == null)
                {
                    info.qualities = new List<CraftingQuality>();
                }

                // 热重载会再跑一遍，别叠出一堆同名品质
                if (info.qualities.Any(q => q != null && q.id == QualityId))
                {
                    continue;
                }

                info.qualities.Add(new CraftingQuality(QualityId, 1f));
                Plugin.Log?.LogDebug($"[烤肉] 已给 {id} 加上「{QualityId}」品质");
            }

            return allTagged;
        }

        /// <summary>品质名要写进语言表，否则物品详情里会显示 "cqroastable"。
        /// 和物品名一样，只在语言表就绪时灌一次；运行中切语言需要重启。</summary>
        internal static void InjectLocale()
        {
            var lang = Locale.currentLang;
            if (lang?.other == null)
            {
                return;
            }

            bool chinese = LocalizedText.IsChinese();
            lang.other["cq" + QualityId] = chinese ? QualityNameZh : QualityNameEn;
            Plugin.Log?.LogInfo($"[烤肉] 品质名已写入语言表：cq{QualityId} = {lang.other["cq" + QualityId]}");
        }

        /// <summary>按匹配到的生肉生成对应烤肉。返回 false 表示"这次没做成"，只放个拒绝音。</summary>
        internal static bool Craft(Recipe recipe)
        {
            var cam = PlayerCamera.main;
            var body = cam != null ? cam.body : null;
            if (body == null || recipe == null)
            {
                return false;
            }

            // 原版匹配：背包 + 身边 10 单位内的物品，按游戏自己的顺序挑
            List<Item> matched = recipe.GetItemsForRecipe();
            if (matched == null)
            {
                Plugin.Log?.LogWarning("[烤肉] 材料没凑齐：需要一块生肉 + 一个热源（火堆/火把），且都在身边 10 单位内");
                cam.PlayUISound(PlayerCamera.UISoundType.Deny);
                return false;
            }

            RecipeResult result = ResolveCraftResult(recipe, matched);
            if (result == recipe.result)
            {
                Plugin.Log?.LogWarning("[烤肉] 配方没有匹配到可烤的生肉。");
                cam.PlayUISound(PlayerCamera.UISoundType.Deny);
                return false;
            }

            // 消耗材料：顺序、耐久扣除都走原版 UseItem
            for (int i = 0; i < matched.Count && i < recipe.items.Count; i++)
            {
                recipe.items[i].UseItem(matched[i]);
            }

            result.SpawnResult(recipe.INT);

            Sound.Play("combine", body.transform.position);

            if (!recipe.hasMadeBefore)
            {
                recipe.hasMadeBefore = true;
                body.happiness += 1f;
                body.skills.AddExp(2, 10f);
            }

            cam.PlayUISound(PlayerCamera.UISoundType.Click);
            Plugin.Log?.LogInfo($"[烤肉] 已制作 {result.id}");
            return true;
        }

        private static RecipeResult ResolveCraftResult(Recipe recipe, List<Item> matched)
        {
            RecipeResult original = recipe.result;
            if (original?.id != ResultId)
            {
                return original;
            }

            string rawId = MatchedRawMeatId(recipe, matched);
            if (rawId == null || !Cooked.TryGetValue(rawId, out string cookedId))
            {
                return original;
            }

            return new RecipeResult
            {
                id = cookedId,
                amount = Mathf.Max(1, original.amount),
                resultCondition = original.resultCondition,
                isLiquid = false,
                dontDrainResultLiquid = original.dontDrainResultLiquid,
            };
        }

        /// <summary>找出配方里"生肉"那一格实际匹配到的是哪块肉。</summary>
        private static string MatchedRawMeatId(Recipe recipe, List<Item> matched)
        {
            for (int i = 0; i < recipe.items.Count && i < matched.Count; i++)
            {
                RecipeItem ing = recipe.items[i];
                if (ing == null || ing.specific || ing.quality == null || ing.quality.id != QualityId)
                {
                    continue;
                }

                if (matched[i] != null)
                {
                    return matched[i].id;
                }
            }

            return null;
        }
    }

    /// <summary>只拦「烤肉」这一条配方，别的配方原样走原版逻辑。</summary>
    [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
    internal static class RoastRecipeTryMakePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Recipe __instance)
        {
            if (__instance?.result == null || __instance.result.id != RoastRecipe.ResultId)
            {
                return true;
            }

            RoastRecipe.Craft(__instance);
            return false;
        }
    }

    /// <summary>
    /// 原版物品表每次重建后补一遍「生肉」品质。
    /// <c>WorldGeneration</c> 在生成世界时会调 <c>Item.SetupItems()</c>，
    /// 它会把 <c>Item.GlobalItems</c> 整个换新 —— 插件 Awake 时加的品质那时还没对象可加。
    /// </summary>
    [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
    internal static class RoastQualityPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            RoastRecipe.TagRawMeats();
        }
    }
}
