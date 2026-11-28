using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    internal sealed class ToolTetherLengthHud : MonoBehaviour
    {
        private const float HoldSeconds = 0.5f;
        private const float FadeSeconds = 0.23f;
        private const float WarningSeconds = 0.19f;
        private static readonly Color Warning = new Color32(255, 54, 49, 255);
        private GameObject _canvas;
        private CanvasGroup _alpha;
        private TMP_Text _length;
        private readonly Graphic[] _marks = new Graphic[6];
        private float _fadeStart;
        private float _warningUntil;

        internal static void Show(PlayerCamera camera, float meters, bool blocked = false)
        {
            var hud = camera.GetComponent<ToolTetherLengthHud>() ??
                camera.gameObject.AddComponent<ToolTetherLengthHud>();
            if (hud._canvas == null) hud.Build(camera);
            hud._length.text = meters.ToString("0.#", CultureInfo.InvariantCulture) + "m";
            hud._canvas.SetActive(true);
            hud._alpha.alpha = 1f;
            hud._fadeStart = Time.unscaledTime + HoldSeconds;
            hud._warningUntil = blocked ? Time.unscaledTime + WarningSeconds : 0f;
            hud.Tint(blocked ? Warning : Color.white);
        }

        private void Build(PlayerCamera camera)
        {
            _canvas = new GameObject("UC Tether Length", typeof(RectTransform), typeof(Canvas));
            var canvas = _canvas.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 110;
            canvas.pixelPerfect = true;
            var scaler = _canvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;
            var root = FieldEquipmentUi.Rect(_canvas.transform, "Length", new Vector2(104f, 40f),
                Vector2.one * 0.5f, new Vector2(0f, -116f));
            _alpha = root.gameObject.AddComponent<CanvasGroup>();
            _alpha.blocksRaycasts = false;
            _alpha.interactable = false;
            var style = camera.weightText != null ? camera.weightText : camera.alertText;
            _length = FieldEquipmentUi.Text(root, style, "", new Vector2(76f, 32f), Vector2.zero, 23f);
            for (int row = -1; row <= 1; ++row)
            {
                float y = 19f + row * 8f;
                _marks[(row + 1) * 2] = PixelFrame.AddBox(root, "Left dash", 1f, y, 12f, 2f, Color.white, false);
                _marks[(row + 1) * 2 + 1] = PixelFrame.AddBox(root, "Right dash", 91f, y, 12f, 2f, Color.white, false);
            }
        }

        private void Tint(Color color)
        {
            _length.color = color;
            foreach (Graphic mark in _marks) mark.color = color;
        }

        private void LateUpdate()
        {
            if (_canvas == null || !_canvas.activeSelf) return;
            if (_warningUntil > 0f && Time.unscaledTime >= _warningUntil)
            {
                _warningUntil = 0f;
                Tint(Color.white);
            }
            _alpha.alpha = Mathf.Clamp01(1f - (Time.unscaledTime - _fadeStart) / FadeSeconds);
            if (_alpha.alpha <= 0f) _canvas.SetActive(false);
        }

        private void OnDisable()
        {
            if (_canvas != null) _canvas.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_canvas != null) Destroy(_canvas);
        }
    }
}
