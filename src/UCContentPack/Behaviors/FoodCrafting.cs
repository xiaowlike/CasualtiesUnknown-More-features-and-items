using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CUCoreLib.Networking;
using HarmonyLib;

namespace UCContentPack.Behaviors
{
    internal static class FoodCrafting
    {
        internal const string DoughId = "ucb_dough_mush";
        internal const string FlatbreadId = "ucb_griddle_flatbread";
        internal const string AnyLiquid = "uc_any_liquid";

        private static FieldInfo exclusiveClaim;

        internal static void InstallTogether()
        {
            var commitType = MultiplayerApi.ResolveKrokMpType("Together.CraftCommit");
            if (commitType == null)
            {
                return;
            }

            var commit = AccessTools.Method(commitType, "Commit");
            var tryClick = AccessTools.Method(commitType, "TryClick");
            var fillLiquid = AccessTools.Method(commitType, "FillLiquid");
            exclusiveClaim = fillLiquid == null ? null : AccessTools.Field(fillLiquid.GetParameters()[2].ParameterType, "exclusive");
            if (commit == null || tryClick == null || exclusiveClaim == null)
            {
                Plugin.Log?.LogWarning("[面团与烙饼] 当前 Together 版本的配方接口不兼容。");
                return;
            }

            var harmony = new Harmony(Plugin.Guid + ".food-crafting");
            harmony.Patch(commit, transpiler: Hook(nameof(CheckTogetherLevel)));
            harmony.Patch(tryClick, prefix: Hook(nameof(RequireTogetherLevel)));
            harmony.Patch(fillLiquid, prefix: Hook(nameof(ReserveLiquidContainer)));
        }

        private static HarmonyMethod Hook(string method) => new HarmonyMethod(typeof(FoodCrafting), method);

        internal static bool IsAnyLiquid(RecipeItem item) => item.isLiquid && !item.specific && item.quality?.id == AnyLiquid;

        internal static void InjectLocale()
        {
            if (Locale.currentLang?.other != null)
            {
                Locale.currentLang.other["cq" + AnyLiquid] = LocalizedText.IsChinese() ? "液体" : "liquid";
            }
        }

        private static bool HasLevel(Recipe recipe, Body body)
        {
            string result = recipe?.result?.id;
            return (result != DoughId && result != FlatbreadId && result != InsectRepellent.Id) ||
                (body?.skills != null && body.skills.INT >= recipe.INT);
        }

        internal static bool RequireLevel(Recipe recipe, PlayerCamera camera)
        {
            if (HasLevel(recipe, camera != null ? camera.body : null))
            {
                return true;
            }

            if (camera != null)
            {
                camera.PlayUISound(PlayerCamera.UISoundType.Deny);
                camera.DoAlert(LocalizedText.IsChinese()
                    ? $"需要 {recipe.INT} 级智力才能制作。"
                    : $"Requires Intelligence {recipe.INT} to craft.");
            }

            return false;
        }

        private static bool RequireTogetherLevel(PlayerCamera __0)
        {
            var recipes = Recipes.recipes;
            return __0 == null || recipes == null || __0.selectedRecipe < 0 || __0.selectedRecipe >= recipes.Count ||
                RequireLevel(recipes[__0.selectedRecipe], __0);
        }

        private static bool ReserveLiquidContainer(RecipeItem __0, object __2)
        {
            if (!IsAnyLiquid(__0))
            {
                return true;
            }

            // 混合液体会消耗多个组分，等待房主回执期间保留整只容器。
            exclusiveClaim.SetValue(__2, true);
            return false;
        }

        private static List<Item> ValidateMatchedLevel(List<Item> matched, Recipe recipe, Body body)
        {
            return HasLevel(recipe, body) ? matched : null;
        }

        private static IEnumerable<CodeInstruction> CheckTogetherLevel(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var craftPatch = MultiplayerApi.ResolveKrokMpType("Together.PlayerCamera_TryCraft_MultiplayerPatch");
            var match = AccessTools.Method(craftPatch, "CheckIfTheseItemsAreEnoughForTheRecipe");
            var bodyGetter = AccessTools.PropertyGetter(MultiplayerApi.ResolveKrokMpType("Together.NetBody"), "body");
            int matchIndex = match == null ? -1 : code.FindIndex(instruction => instruction.Calls(match));
            if (matchIndex < 0 || bodyGetter == null)
            {
                Plugin.Log?.LogWarning("[面团与烙饼] 当前 Together 版本无法验证房主制作等级。");
                return code;
            }

            // 验证失败时沿用原有的材料不满足分支，先于生成物品和消耗材料。
            code.InsertRange(matchIndex + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Callvirt, bodyGetter),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FoodCrafting), nameof(ValidateMatchedLevel))),
            });
            return code;
        }
    }

    [HarmonyPatch(typeof(Recipes), nameof(Recipes.SetUpRecipes))]
    internal static class VanillaBakingRecipePatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix()
        {
            foreach (Recipe recipe in Recipes.recipes)
            {
                string result = recipe.result?.id;
                if (result == "burger")
                {
                    int breadIndex = recipe.items.FindIndex(ingredient =>
                        ingredient != null && !ingredient.isLiquid && ingredient.specificId == "bread");
                    if (breadIndex >= 0 && breadIndex < recipe.items.Count - 1)
                    {
                        var breadIngredient = recipe.items[breadIndex];
                        recipe.items.RemoveAt(breadIndex);
                        recipe.items.Add(breadIngredient);
                    }
                    continue;
                }

                if (result != "bread" && result != "pancake")
                {
                    continue;
                }

                int flour = recipe.items.FindIndex(ingredient =>
                    ingredient != null && !ingredient.specific && !ingredient.isLiquid && ingredient.quality?.id == "flour");
                if (flour < 0)
                {
                    continue;
                }

                bool bread = result == "bread";
                var staple = new RecipeItem(0.2f)
                {
                    specific = true,
                    specificId = bread ? FoodCrafting.DoughId : FoodCrafting.FlatbreadId,
                };

                if (bread)
                {
                    recipe.items[flour] = staple;
                    continue;
                }

                recipe.items[flour] = new RecipeItem(0f)
                {
                    quality = new CraftingQuality("cutting", 1f),
                    destroyItem = false,
                };
                int sap = recipe.items.FindIndex(ingredient => ingredient != null && ingredient.isLiquid && ingredient.specificId == "sap");
                recipe.items.Insert(sap >= 0 ? sap : flour + 1, staple);
            }
        }
    }

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
    internal static class FoodCraftLevelPatch
    {
        private static bool Prefix(Recipe __instance)
        {
            return FoodCrafting.RequireLevel(__instance, PlayerCamera.main);
        }
    }

    [HarmonyPatch(typeof(RecipeItem), nameof(RecipeItem.GetMatchingItem))]
    internal static class AnyLiquidMatchPatch
    {
        private static bool Prefix(RecipeItem __instance, List<Item> __0, List<Item> __1, ref Item __result)
        {
            if (!FoodCrafting.IsAnyLiquid(__instance))
            {
                return true;
            }

            __result = __0.FirstOrDefault(item => item != null && !item.favourited && !__1.Contains(item) &&
                item.TryGetComponent<WaterContainerItem>(out var bottle) && bottle.stack != null &&
                bottle.CurrentTotal >= __instance.minimumCondition);
            return false;
        }
    }

    [HarmonyPatch(typeof(RecipeItem), nameof(RecipeItem.UseItem))]
    internal static class AnyLiquidUsePatch
    {
        private static bool Prefix(RecipeItem __instance, Item __0)
        {
            if (!FoodCrafting.IsAnyLiquid(__instance))
            {
                return true;
            }

            if (__0 != null && __0.TryGetComponent<WaterContainerItem>(out var bottle) && bottle.stack != null)
            {
                bottle.Drain(bottle.CalculateDrain(__instance.minimumCondition));
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "IngredientTextForRecipe")]
    internal static class AnyLiquidTextPatch
    {
        private static void Postfix(Recipe __0, ref string __result)
        {
            var ingredient = __0.items.FirstOrDefault(FoodCrafting.IsAnyLiquid);
            if (ingredient == null)
            {
                return;
            }

            string name = ingredient.quality.LocaleName;
            string amount = ingredient.quality.amount.ToString("0.#");
            string template = Locale.GetOther("craftliquidquality").Replace("<2>", name);
            __result = __result.Replace(template.Replace("<1>", amount), template.Replace("<1>", amount + "mL"));
        }
    }
}
