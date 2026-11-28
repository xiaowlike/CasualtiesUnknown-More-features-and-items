using System.Collections.Generic;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class InsectRepellent
    {
        internal const string Id = "ucb_insect_repellent";
        private const string ChineseName = "驱虫剂";
        private const string EnglishName = "Insect Repellent";
        private const string ChineseDescription = "由生化流体、消毒剂和洞穴材料调制，可装入喷瓶。";
        private const string EnglishDescription = "A liquid prepared from biochem, disinfectant, and cave materials for use in a spray bottle.";

        internal static void Register()
        {
            using (LiquidRegistry.BeginOwnerRegistration(Plugin.Guid))
            {
                LiquidRegistry.Register(Id, new CustomLiquidInfo
                {
                    name = EnglishName,
                    description = EnglishDescription,
                    color = new Color32(205, 190, 112, 255),
                    valuePerLiter = 20f,
                    unobtainable = true,
                });
            }

            // The vanilla liquid recipe path puts the result into a matching container or a crafting bottle.
            using (RecipeRegistry.BeginOwnerRegistration(Plugin.Guid))
            {
                RecipeRegistry.Register(new Recipe
                {
                    INT = 6,
                    category = Recipes.RecipeCategory.Utilities,
                    result = new RecipeResult { id = Id, isLiquid = true, amount = 1, resultCondition = 50f },
                    items = new List<RecipeItem>
                    {
                        new RecipeItem(10f) { specific = true, specificId = "biochem", isLiquid = true, destroyItem = false },
                        new RecipeItem(15f) { specific = true, specificId = "disinfectant", isLiquid = true, destroyItem = false },
                        new RecipeItem(0f) { specific = true, specificId = "venomgland", destroyItem = true },
                        new RecipeItem(0f) { specific = true, specificId = "browncap", destroyItem = true },
                        new RecipeItem(0f) { quality = new CraftingQuality("hammering", 0.1f), destroyItem = false },
                    },
                });
            }
        }

        internal static void InjectLocale()
        {
            var other = Locale.currentLang?.other;
            if (other == null) return;

            bool chinese = LocalizedText.IsChinese();
            other[Id] = chinese ? ChineseName : EnglishName;
            other[Id + "dsc"] = chinese ? ChineseDescription : EnglishDescription;
        }

        [HarmonyPatch(typeof(Locale), nameof(Locale.LoadLanguage))]
        private static class LocalePatch
        {
            [HarmonyPostfix]
            [HarmonyPriority(Priority.Last)]
            private static void Postfix() => InjectLocale();
        }
    }
}
