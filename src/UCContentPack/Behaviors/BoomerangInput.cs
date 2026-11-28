using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(PlayerCamera), "Update")]
    internal static class BoomerangInput
    {
        private static readonly int InteractLayers = LayerMask.GetMask("Item", "Body", "Limb", "Ground", "Descriptor");

        [HarmonyPrefix]
        private static void Prefix(PlayerCamera __instance, out bool __state)
        {
            __state = Input.GetMouseButtonDown(1) && !UiBlocksThrow(__instance) &&
                HeldBoomerang(__instance.body) && !PointerTargetsInteraction(__instance.body);
        }

        [HarmonyPostfix]
        private static void Postfix(PlayerCamera __instance, bool __state)
        {
            // 原版先处理同一帧的右键，包括新打开的界面、世界交互和拖动。
            if (__state && !UiBlocksThrow(__instance) && HeldBoomerang(__instance.body))
            {
                __instance.body.ThrowItem(1f);
            }
        }

        private static bool HeldBoomerang(Body body)
        {
            if (body == null || !body.conscious || body.slots == null || body.handSlot < 0 || body.handSlot >= body.slots.Length)
            {
                return false;
            }
            var item = body.GetItem(body.handSlot);
            return item != null && item.TryGetComponent<BoomerangItem>(out _);
        }

        private static bool UiBlocksThrow(PlayerCamera camera)
        {
            var world = WorldGeneration.world;
            return world == null || !world.worldExists || world.cutsceneActive || PauseHandler.paused ||
                camera.radialOpen || camera.dragItem != null || camera.blockItemUsage ||
                IsOpen(camera.woundView) || IsOpen(camera.containerMenu) || IsOpen(camera.tradeMenu) ||
                IsOpen(camera.craftingPanel) || IsOpen(camera.itemCustomizer) ||
                (MinigameBase.main != null && MinigameBase.main.currentMinigame != null) ||
                LiquidTransfer.instance != null || (ConsoleScript.instance != null && ConsoleScript.instance.active);
        }

        private static bool IsOpen(GameObject panel) => panel != null && panel.activeInHierarchy;

        private static bool PointerTargetsInteraction(Body body)
        {
            if (EventSystem.current != null && UIUtil.IsPointerOverUIElement())
            {
                return true;
            }
            var camera = Camera.main;
            return camera == null || WorldTargetBlocksThrow(body, camera.ScreenToWorldPoint(Input.mousePosition));
        }

        private static bool WorldTargetBlocksThrow(Body actor, Vector2 point)
        {
            foreach (var collider in Physics2D.OverlapPointAll(point, InteractLayers))
            {
                if (collider.GetComponentInParent<Item>() != null || collider.GetComponentInParent<Body>() != null ||
                    collider.GetComponentInParent<Limb>() != null)
                {
                    return true;
                }
                var usable = collider.GetComponentInParent<UsableObject>();
                if (usable != null && Vector2.Distance(actor.transform.position, usable.transform.position) < 10f * usable.rangeMultiplier)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
