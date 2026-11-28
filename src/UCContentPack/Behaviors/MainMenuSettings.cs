using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    internal sealed class MainMenuSettings : MonoBehaviour
    {
        private Toggle autoSpawn;
        private TextMeshProUGUI switchText;
        private bool chinese;

        internal static MainMenuSettings Create(PreRunScript menu)
        {
            var root = new GameObject("UC Content Pack Settings", typeof(RectTransform));
            var rect = (RectTransform)root.transform;
            rect.SetParent(menu.mainCanvas.transform, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;

            var settings = root.AddComponent<MainMenuSettings>();
            TMP_Text style = menu.loadButton != null ? menu.loadButton.GetComponentInChildren<TMP_Text>(true) : null;
            settings.Build(style != null ? style : menu.versionText);
            root.SetActive(false);
            return settings;
        }

        private void Build(TMP_Text style)
        {
            chinese = LocalizedText.IsChinese();
            var backdrop = FieldEquipmentUi.Rect(transform, "Settings backdrop", Vector2.zero, Vector2.zero, Vector2.zero);
            backdrop.anchorMax = Vector2.one;
            backdrop.offsetMin = backdrop.offsetMax = Vector2.zero;
            var overlay = backdrop.gameObject.AddComponent<Image>();
            overlay.color = new Color32(0, 0, 0, 174);
            var dismiss = backdrop.gameObject.AddComponent<Button>();
            dismiss.targetGraphic = overlay;
            dismiss.transition = Selectable.Transition.None;
            dismiss.navigation = new Navigation { mode = Navigation.Mode.None };
            dismiss.onClick.AddListener(Close);

            var size = new Vector2(550f, 280f);
            var panel = FieldEquipmentUi.Rect(transform, "Settings panel", size, Vector2.one * 0.5f, Vector2.zero);
            // Block clicks on the window frame as well as its interior.
            panel.gameObject.AddComponent<Image>().color = Color.clear;
            PixelFrame.Build(panel, size.x, size.y);
            FieldEquipmentUi.Text(panel, style, chinese ? "模组设置" : "Mod Settings",
                new Vector2(440f, 54f), new Vector2(0f, 87f), 36f);
            var version = FieldEquipmentUi.Text(panel, style, (chinese ? "版本 " : "Version ") + Plugin.PublicVersion,
                new Vector2(440f, 28f), new Vector2(0f, 48f), 21f);
            version.color = new Color32(184, 184, 184, 255);

            var label = FieldEquipmentUi.Text(panel, style, chinese ? "EXP测试箱" : "EXP Test Crate",
                new Vector2(305f, 50f), new Vector2(-88f, 8f), 29f);
            label.alignment = TextAlignmentOptions.MidlineLeft;
            var description = FieldEquipmentUi.Text(panel, style,
                chinese ? "开局时在维生舱生成补给箱" : "Spawn in the lifepod at the start of a run",
                new Vector2(320f, 36f), new Vector2(-79f, -25f), 20f);
            description.alignment = TextAlignmentOptions.MidlineLeft;
            description.color = new Color32(184, 184, 184, 255);

            var switchSize = new Vector2(132f, 58f);
            var switchRect = FieldEquipmentUi.Rect(panel, "EXP test crate toggle", switchSize, Vector2.one * 0.5f, new Vector2(170f, -1f));
            autoSpawn = switchRect.gameObject.AddComponent<Toggle>();
            autoSpawn.targetGraphic = PixelFrame.Build(switchRect, switchSize.x, switchSize.y);
            switchText = FieldEquipmentUi.Text(switchRect, style, string.Empty, switchSize, Vector2.zero, 27f);
            autoSpawn.onValueChanged.AddListener(SetAutoSpawn);

            var close = FieldEquipmentUi.Button(panel, null, style, chinese ? "返回" : "Back",
                new Vector2(134f, 48f), new Vector2(0f, -89f));
            close.onClick.AddListener(Close);
            autoSpawn.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnDown = close };
            close.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = autoSpawn };
        }

        internal void Open()
        {
            transform.SetAsLastSibling();
            gameObject.SetActive(true);
            bool enabled = Plugin.AutoSpawnExpBox.Value;
            autoSpawn.SetIsOnWithoutNotify(enabled);
            UpdateSwitchText(enabled);
            autoSpawn.Select();
        }

        private void SetAutoSpawn(bool enabled)
        {
            Plugin.AutoSpawnExpBox.Value = enabled;
            UpdateSwitchText(enabled);
        }

        private void UpdateSwitchText(bool enabled)
        {
            switchText.text = enabled ? (chinese ? "开启" : "On") : (chinese ? "关闭" : "Off");
            switchText.color = enabled ? new Color32(204, 226, 155, 255) : new Color32(230, 230, 230, 255);
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) Close();
        }

        private void Close()
        {
            var events = EventSystem.current;
            if (events != null && events.currentSelectedGameObject != null &&
                events.currentSelectedGameObject.transform.IsChildOf(transform))
                events.SetSelectedGameObject(null);
            gameObject.SetActive(false);
        }
    }
}
