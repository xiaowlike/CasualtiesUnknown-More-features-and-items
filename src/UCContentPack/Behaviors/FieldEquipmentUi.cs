using System.Collections.Generic;
using CUCoreLib.Registries;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    internal static class FieldEquipmentUi
    {
        internal static RectTransform Rect(Transform parent, string name, Vector2 size, Vector2 anchor, Vector2 pos)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            Place(rect, size, anchor, pos);
            return rect;
        }

        internal static void Place(RectTransform rect, Vector2 size, Vector2 anchor, Vector2 pos)
        {
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = pos;
            rect.sizeDelta = size;
            rect.localScale = Vector3.one;
        }

        internal static TextMeshProUGUI Text(Transform parent, TMP_Text style, string text, Vector2 size,
            Vector2 position, float fontSize)
        {
            var label = Rect(parent, "Text", size, Vector2.one * 0.5f, position).gameObject.AddComponent<TextMeshProUGUI>();
            if (style != null && style.font != null) label.font = style.font;
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
            label.enableWordWrapping = false;
            return label;
        }

        internal static Image Icon(Transform parent, Vector2 size, Vector2 position)
        {
            var icon = Rect(parent, "Item icon", size, Vector2.one * 0.5f, position).gameObject.AddComponent<Image>();
            icon.raycastTarget = false;
            icon.preserveAspect = true;
            return icon;
        }

        internal static void SetIcon(Image image, string item)
        {
            image.sprite = item != null && ItemRegistry.TryGetIcon(item, out var icon) ? icon : null;
            image.enabled = image.sprite != null;
        }

        internal static Button Button(Transform parent, Button template, TMP_Text style, string label,
            Vector2 size, Vector2 position)
        {
            Button result;
            if (template != null)
            {
                result = Object.Instantiate(template, parent, false);
                Place((RectTransform)result.transform, size, Vector2.one * 0.5f, position);
                result.onClick = new Button.ButtonClickedEvent();
                foreach (EventTrigger trigger in result.GetComponentsInChildren<EventTrigger>(true))
                    trigger.enabled = false;
                if (label != null)
                {
                    var text = result.GetComponentInChildren<TMP_Text>(true);
                    if (text != null) text.text = label;
                    else Text(result.transform, style, label, size, Vector2.zero, 19f);
                }
                result.gameObject.SetActive(true);
            }
            else
            {
                result = Rect(parent, "Button", size, Vector2.one * 0.5f, position).gameObject.AddComponent<Button>();
                result.targetGraphic = PixelFrame.Build(result.transform, size.x, size.y);
                Text(result.transform, style, label ?? "√", size, Vector2.zero, 19f);
            }
            return result;
        }
    }

    internal sealed class BatteryTransferPanel : MonoBehaviour
    {
        private Item _clip;
        private PlayerCamera _camera;
        private RectTransform _root;
        private Button _confirm;
        private readonly Image[] _icons = new Image[2];
        private readonly TMP_Text[] _labels = new TMP_Text[2];
        private bool _visible;
        private int _nextDrag;
        private int _pendingDrag;
        private ushort _pendingBattery;
        private float _dragDeadline;

        internal static void Open(PlayerCamera camera, Item clip)
        {
            var panel = camera.GetComponent<BatteryTransferPanel>() ?? camera.gameObject.AddComponent<BatteryTransferPanel>();
            if (panel._clip == clip && panel._visible)
            {
                panel._visible = false;
                return;
            }
            panel._clip = clip;
            panel._camera = camera;
            panel._visible = true;
        }

        private void Update()
        {
            bool show = _visible && _camera != null && _camera.radialOpen &&
                _clip != null && BatteryTransferClip.MainHand(_camera.body) == _clip && _camera.weightText != null;
            if (!show)
            {
                if (_root != null) _root.gameObject.SetActive(false);
                if (_camera == null || !_camera.radialOpen || BatteryTransferClip.MainHand(_camera.body) != _clip)
                    _visible = false;
                return;
            }
            if (_root == null) Build();
            _root.gameObject.SetActive(true);
            FinishNetworkDrag();
            bool locked = BatteryTransferClip.PanelLocked(_clip);
            for (int i = 0; i < _icons.Length; i++)
            {
                var battery = BatteryTransferClip.PanelCell(_clip, i);
                FieldEquipmentUi.SetIcon(_icons[i], battery?.Id);
                float capacity = BatteryTransferClip.Capacity(battery?.Id);
                _labels[i].text = battery != null
                    ? $"{battery.Charge * capacity:0.#}/{capacity:0}"
                    : (i == 0 ? "供电" : "接收");
            }
            _confirm.gameObject.SetActive(!locked);
            _confirm.interactable = BatteryTransferClip.CanStart(_clip);
        }

        private void Build()
        {
            _root = FieldEquipmentUi.Rect(_camera.weightText.rectTransform, "UC Battery Slots", new Vector2(216, 74),
                new Vector2(0.5f, 1f), new Vector2(0f, 40f));
            for (int i = 0; i < _icons.Length; i++)
            {
                Vector2 position = new Vector2(i == 0 ? -54 : 24, 0);
                var rect = FieldEquipmentUi.Rect(_root, "Battery Slot", new Vector2(65, 65), Vector2.one * 0.5f, position);
                PixelFrame.Build(rect, 65f, 65f);
                var drop = rect.gameObject.AddComponent<BatteryTransferDropTarget>();
                drop.Panel = this;
                drop.Index = i;
                _icons[i] = FieldEquipmentUi.Icon(rect, new Vector2(39, 39), new Vector2(0, 7));
                _labels[i] = FieldEquipmentUi.Text(rect, _camera.weightText, "", new Vector2(64, 17), new Vector2(0, -22), 13f);
            }

            _confirm = FieldEquipmentUi.Button(_root, _camera.combineButton, _camera.weightText, null,
                new Vector2(38, 38), new Vector2(79, 0));
            _confirm.onClick.AddListener(() =>
            {
                if (BatteryTransferClip.Request(_camera.body, _clip, "start")) _visible = false;
            });
        }

        internal void Insert(int slot, Item item)
        {
            if (BatteryTransferClip.Capacity(item?.id) <= 0f)
            {
                _camera.DoAlert("这里只能放入小型、中型或大型电池。");
                return;
            }
            if (BatteryTransferClip.PanelLocked(_clip) || BatteryTransferClip.PanelCell(_clip, slot) != null)
            {
                _camera.DoAlert("请先取出格子里的电池。");
                return;
            }
            BatteryTransferClip.Request(_camera.body, _clip, "load", slot, item);
        }

        internal Item ForDrag(int slot)
        {
            if (!_visible || _clip == null || _camera == null ||
                BatteryTransferClip.MainHand(_camera.body) != _clip || BatteryTransferClip.PanelCell(_clip, slot) == null)
                return null;
            if (!NetSync.IsClient) return _clip.GetComponent<BatteryTransferClip>()?.Extract(_camera.body, slot);

            int drag = ++_nextDrag;
            _pendingBattery = 0;
            _pendingDrag = BatteryTransferClip.Request(_camera.body, _clip, "drag", slot, drag: drag) ? drag : 0;
            _dragDeadline = Time.unscaledTime + 3f;
            return null;
        }

        internal bool WaitingForDrag => _pendingDrag != 0 && Time.unscaledTime <= _dragDeadline;

        internal void SyncDrag(ushort clip, int drag, ushort battery)
        {
            if (!WaitingForDrag || drag != _pendingDrag || !NetSync.TryGetItemId(_clip, out ushort current) ||
                clip != current) return;
            _pendingBattery = battery;
            if (battery == 0) _pendingDrag = 0;
        }

        private void FinishNetworkDrag()
        {
            if (!WaitingForDrag || !Input.GetKey(KeyBinds.GetBind("iteminteract")))
            {
                _pendingDrag = 0;
                return;
            }
            if (_camera.dragItem != null || !NetSync.TryGetNetworkItem(_pendingBattery, out var item) ||
                _camera.dragImage == null) return;
            var sprite = item.GetComponent<SpriteRenderer>()?.sprite;
            if (sprite == null) return;
            _pendingDrag = 0;
            _camera.dragItem = item;
            var image = _camera.dragImage;
            image.enabled = true;
            image.sprite = sprite;
            image.transform.localScale = Vector2.one * 1.75f;
            image.rectTransform.sizeDelta = PlayerCamera.ImageSizeDelta(sprite.texture, 5f, 128f);
        }
    }

    internal sealed class BatteryTransferDropTarget : MonoBehaviour
    {
        internal BatteryTransferPanel Panel;
        internal int Index;
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPickupFromUI")]
    internal static class BatteryTransferPickupPatch
    {
        private static bool Prefix(PlayerCamera __instance, List<RaycastResult> __0)
        {
            if (__instance.dragItem != null || __0 == null) return true;
            foreach (RaycastResult hit in __0)
            {
                var target = hit.gameObject != null ? hit.gameObject.GetComponentInParent<BatteryTransferDropTarget>() : null;
                if (target == null) continue;
                Item cell = target.Panel.ForDrag(target.Index);
                if (cell != null) __instance.dragItem = cell;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPerformRadialAction")]
    internal static class BatteryTransferUseTarget
    {
        private static bool Prefix(PlayerCamera __instance, RaycastResult hit, ref bool __result)
        {
            Item item = __instance.dragItem;
            if (item == null || item.id != BatteryTransferClip.Id || hit.gameObject == null ||
                !hit.gameObject.CompareTag("RadialCenter") || __instance.radialMenu == null ||
                __instance.radialMenu.localScale.x <= PlayerCamera.inventoryUseLeniency || __instance.radialCircle == null ||
                Vector2.Distance(Input.mousePosition, __instance.radialCircle.transform.position) / PlayerCamera.uiScale >=
                    __instance.radialCircle.rectTransform.sizeDelta.x * 0.5f) return true;
            if (!__instance.blockItemUsage) BatteryTransferClip.Use(__instance, item);
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPickupFromWorld")]
    internal static class BatteryTransferWorldDragPatch
    {
        private static bool Prefix(PlayerCamera __instance) =>
            __instance.GetComponent<BatteryTransferPanel>()?.WaitingForDrag != true;
    }

    [HarmonyPatch(typeof(PlayerCamera), "TryPerformUIActions")]
    internal static class BatteryTransferDropPatch
    {
        private static bool Prefix(PlayerCamera __instance, List<RaycastResult> uiCasts, ref bool __result)
        {
            if (__instance.dragItem == null || uiCasts == null) return true;
            foreach (RaycastResult hit in uiCasts)
            {
                var target = hit.gameObject != null ? hit.gameObject.GetComponentInParent<BatteryTransferDropTarget>() : null;
                if (target == null) continue;
                target.Panel.Insert(target.Index, __instance.dragItem);
                __result = true;
                return false;
            }
            return true;
        }
    }
}
