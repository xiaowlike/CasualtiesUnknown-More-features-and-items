using HarmonyLib;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(InvButton), nameof(InvButton.UpdateGraphic))]
    internal static class ContainerFoodIconPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(InvButton __instance)
        {
            var camera = PlayerCamera.main;
            if (__instance.itemImg == null) return;
            if (__instance.isBody)
            {
                if (__instance.GetItem()?.id == SprayBottle.Id)
                {
                    __instance.itemImg.rectTransform.sizeDelta *= 1.8f;
                    if (__instance.waterFill != null && __instance.waterFill.enabled)
                        __instance.waterFill.rectTransform.sizeDelta *= 1.8f;
                }
                return;
            }
            if (__instance.refItem == null ||
                camera == null || camera.contPopulate == null || __instance.transform.parent != camera.contPopulate.transform)
            {
                return;
            }

            var icon = __instance.itemImg.rectTransform;
            switch (__instance.refItem.id)
            {
                case "uca_roast_blobflesh":
                    // 截图中两块肉的可见图案分别是 69px 和 32px。
                    icon.sizeDelta *= 0.46f;
                    break;
                case FoodCrafting.DoughId:
                    icon.sizeDelta *= 0.8f;
                    break;
                case SprayBottle.Id:
                    icon.sizeDelta *= 1.8f;
                    break;
            }
        }
    }
}
