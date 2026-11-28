using System.Collections.Generic;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    internal static class BagUiScale
    {
        internal const float Scale = 1.8f;
        private static readonly HashSet<string> BagIds = new HashSet<string>
        {
            "ucb_foodbag",
            "ucb_waistbag",
        };

        internal static bool IsBag(Item item)
        {
            return item != null && BagIds.Contains(item.id);
        }

        internal static bool IsBagResult(Recipe recipe)
        {
            return recipe?.result != null && BagIds.Contains(recipe.result.id);
        }

        internal static void ScaleImage(Image image, float multiplier, float pixelSize, float maxSize)
        {
            if (image == null || image.sprite == null || image.sprite.texture == null)
            {
                return;
            }

            image.rectTransform.sizeDelta = PlayerCamera.ImageSizeDelta(image.sprite.texture, pixelSize, maxSize) * multiplier;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "RefreshRecipeList")]
    internal static class BagRecipeListIconPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerCamera __instance)
        {
            var rows = Traverse.Create(__instance).Field("recipeObjects").GetValue<List<GameObject>>();
            if (rows == null)
            {
                return;
            }

            foreach (GameObject row in rows)
            {
                if (row == null || row.transform.childCount <= 2)
                {
                    continue;
                }

                var icon = row.transform.GetChild(2).GetComponent<Image>();
                if (icon == null || icon.sprite == null)
                {
                    continue;
                }

                if (Recipes.recipes == null)
                {
                    continue;
                }

                foreach (Recipe recipe in Recipes.recipes)
                {
                    if (BagUiScale.IsBagResult(recipe) && recipe.resultSprite.Item1 == icon.sprite)
                    {
                        BagUiScale.ScaleImage(icon, BagUiScale.Scale, 3f, 42f);
                        break;
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "RefreshCurrentlySelectedRecipe")]
    internal static class BagSelectedRecipeIconPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerCamera __instance)
        {
            if (Recipes.recipes == null || __instance.selectedRecipe < 0 ||
                __instance.selectedRecipe >= Recipes.recipes.Count)
            {
                return;
            }

            Recipe recipe = Recipes.recipes[__instance.selectedRecipe];
            if (!BagUiScale.IsBagResult(recipe))
            {
                return;
            }

            if (__instance.craftingPanel != null && __instance.craftingPanel.transform.childCount > 6)
            {
                BagUiScale.ScaleImage(
                    __instance.craftingPanel.transform.GetChild(6).GetComponent<Image>(), BagUiScale.Scale, 12f, 150f);
            }

            var previews = Traverse.Create(__instance).Field("recipeItemPreviewObjects").GetValue<List<GameObject>>();
            if (previews == null)
            {
                return;
            }

            List<Item> ingredients = recipe.GetItemsForRecipeThorough();
            int previewIndex = 0;
            for (int ingredientIndex = 0;
                 ingredientIndex < recipe.items.Count && ingredientIndex < ingredients.Count;
                 ingredientIndex++)
            {
                Item ingredient = ingredients[ingredientIndex];
                if (ingredient == null)
                {
                    continue;
                }

                while (previewIndex < previews.Count && previews[previewIndex] == null)
                {
                    previewIndex++;
                }

                if (previewIndex >= previews.Count)
                {
                    break;
                }

                GameObject preview = previews[previewIndex++];
                if (BagUiScale.IsBag(ingredient) && preview.transform.childCount > 0)
                {
                    BagUiScale.ScaleImage(preview.transform.GetChild(0).GetComponent<Image>(), BagUiScale.Scale, 4f, 20f);
                }
            }
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "UpdateContainerInfoText")]
    internal static class BagContainerTitleIconPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerCamera __instance)
        {
            Item item = __instance.currentContainer != null ? __instance.currentContainer.GetComponent<Item>() : null;
            Image icon = __instance.containerIcon;
            if (!BagUiScale.IsBag(item) || icon == null)
            {
                return;
            }

            if (ItemRegistry.TryGetIcon(item.id, out Sprite inventorySprite) && inventorySprite != null)
            {
                icon.sprite = inventorySprite;
            }
            BagUiScale.ScaleImage(icon, BagUiScale.Scale, 4f, 36f);
        }
    }
}
