using System.Collections.Generic;
using CUCoreLib.Data;
using HarmonyLib;
using CUCoreLib.Networking;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 信号定位器：定位"还活着、还没认识"的商人。
    ///
    /// 一次用掉半格电（物品 condition 就是电量，1 = 满），满电用两次；不到 50% 用不了。
    /// 用出去先"滴"一声，本层有目标就开始 15 秒指向；没有目标就只响一声。
    /// </summary>
    public sealed class SignalLocatorItem : MonoBehaviour, ICustomItemSetup
    {
        public const string Id = "uca_signal_locator";

        /// <summary>每次消耗的电量（0~1）。</summary>
        internal const float ChargePerUse = 0.5f;

        public void OnSetup(CustomItemInfo info)
        {
            info.usable = true;
            info.usableOnLimb = false;
            info.useAction = Use;
        }

        private static void Use(Body body, Item item)
        {
            if (body == null || item == null)
            {
                return;
            }

            if (item.battery == null || !item.battery.hasCharge || item.condition < ChargePerUse)
            {
                return;
            }

            item.condition -= ChargePerUse;
            Sound.Play("beep", body.transform.position, twoDimensional: true, volume: 1f);

            TraderScript target = SignalLocatorTracker.FindNearestUnmet(body.transform.position);
            if (target == null)
            {
                Plugin.Log?.LogInfo("[定位器] 本层没有未认识的商人，只响了一声。");
                return;
            }

            Plugin.Log?.LogInfo(
                $"[定位器] 锁定 {SignalLocatorTracker.NameOf(target)}，" +
                $"距离 {SignalLocatorTracker.MetersTo(target.transform.position, body.transform.position):0} M");
            SignalLocatorTracker.Begin(target, true);
        }
    }

    /// <summary>
    /// 指向状态与绘制。挂在相机上，不依赖物品还在不在手里。
    ///
    /// 时序：0~15 秒一直显示 → 15~16 秒渐隐 → 之后按住 Shift 显示、松开隐藏。
    /// 结束条件：商人死亡、对象消失（含被复活消耗）、已经认识、换层找不到、重新定位。
    /// </summary>
    internal sealed class SignalLocatorTracker : MonoBehaviour
    {
        private const float FullShowSeconds = 15f;
        private const float FadeSeconds = 1f;
        private const string Channel = "uca_locator_target";

        private static readonly string[] Names = { "Exp", "Milky", "Dune" };

        private static SignalLocatorTracker _instance;
        private static TraderScript _target;
        private static float _startTime = float.NegativeInfinity;

        private static bool _installed;

        private Canvas _labelCanvas;
        private TextMeshProUGUI _label;
        private Rect _iconRect;
        private Rect _arrowRect;
        private float _arrowAngle;
        private Color _indicatorColor;

        internal static void Install()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;
            MultiplayerApi.RegisterClientHandler(Channel, OnNetworkTarget);
            MultiplayerApi.RegisterServerHandler(Channel, OnServerTarget);
        }

        /// <summary>开始指向。<paramref name="broadcast"/> = 这次是本机主动用的，需要发给别人。</summary>
        internal static void Begin(TraderScript trader, bool broadcast)
        {
            if (trader == null)
            {
                return;
            }

            _target = trader;
            _startTime = Time.time;
            EnsureInstance();

            if (broadcast)
            {
                var packet = new JObject
                {
                    ["type"] = trader.character,
                    ["x"] = trader.transform.position.x,
                    ["y"] = trader.transform.position.y,
                };

                if (NetSync.IsHost)
                {
                    MultiplayerApi.Broadcast(Channel, packet, true);
                }
                else if (MultiplayerApi.IsRunning)
                {
                    MultiplayerApi.SendToServer(Channel, packet);
                }
            }
        }

        /// <summary>客机发来的：房主转给所有人（含自己）。</summary>
        private static JToken OnServerTarget(JToken packet)
        {
            if (packet == null)
            {
                return null;
            }

            ApplyPacket(packet);
            MultiplayerApi.Broadcast(Channel, packet, true);
            return null;
        }

        /// <summary>房主广播过来的：本机按同一个目标开始计时。</summary>
        private static void OnNetworkTarget(JToken packet)
        {
            if (packet == null)
            {
                return;
            }

            ApplyPacket(packet);
        }

        private static void ApplyPacket(JToken packet)
        {
            var point = new Vector2(packet.Value<float>("x"), packet.Value<float>("y"));
            TraderScript trader = FindNear(point, packet.Value<int>("type"));
            if (trader != null)
            {
                Begin(trader, false);
            }
        }

        internal static TraderScript FindNearestUnmet(Vector3 from)
        {
            TraderScript best = null;
            float bestDistance = float.MaxValue;

            foreach (TraderScript trader in FindObjectsOfType<TraderScript>())
            {
                if (!IsValidTarget(trader))
                {
                    continue;
                }

                float distance = Vector2.Distance(trader.transform.position, from);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = trader;
                }
            }

            return best;
        }

        private static TraderScript FindNear(Vector2 point, int character)
        {
            TraderScript best = null;
            float bestDistance = 4f;

            foreach (TraderScript trader in FindObjectsOfType<TraderScript>())
            {
                if (!IsValidTarget(trader) || trader.character != character)
                {
                    continue;
                }

                float distance = Vector2.Distance(trader.transform.position, point);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = trader;
                }
            }

            return best;
        }

        private static bool IsValidTarget(TraderScript trader)
        {
            if (trader == null || trader.gameObject == null || !trader.gameObject.activeInHierarchy)
            {
                return false;
            }

            if (trader.startedConvo)
            {
                return false;
            }

            // 建筑上的商人身上没有 Body，只有独立商人才有；有 Body 就看它死没死
            Body own = trader.GetComponent<Body>();
            return own == null || own.alive;
        }

        internal static string NameOf(TraderScript trader)
        {
            if (trader == null || trader.character < 0 || trader.character >= Names.Length)
            {
                return "?";
            }

            return Names[trader.character];
        }

        internal static float MetersTo(Vector3 a, Vector3 b)
        {
            return Vector2.Distance(a, b) * 0.3f;
        }

        private static void EnsureInstance()
        {
            if (_instance != null)
            {
                return;
            }

            var cam = PlayerCamera.main;
            if (cam == null)
            {
                return;
            }

            _instance = cam.gameObject.GetComponent<SignalLocatorTracker>()
                        ?? cam.gameObject.AddComponent<SignalLocatorTracker>();
        }

        private void Update()
        {
            if (_target == null)
            {
                return;
            }

            if (!IsValidTarget(_target))
            {
                Plugin.Log?.LogInfo("[定位器] 目标失效，停止指向。");
                _target = null;
            }
        }

        private void LateUpdate()
        {
            var player = PlayerCamera.main;
            if (_target == null || player == null || player.body == null)
            {
                HideLabel();
                return;
            }

            float elapsed = Time.time - _startTime;
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            float alpha;
            if (elapsed < FullShowSeconds)
            {
                alpha = 1f;
            }
            else if (elapsed < FullShowSeconds + FadeSeconds)
            {
                alpha = 1f - (elapsed - FullShowSeconds) / FadeSeconds;
            }
            else
            {
                alpha = shift ? 1f : 0f;
            }

            if (alpha <= 0.01f || !UpdateIndicator(player, alpha))
            {
                HideLabel();
            }
        }

        private void OnDisable() => HideLabel();

        private void HideLabel()
        {
            if (_label != null)
            {
                _label.enabled = false;
            }
        }

        private void OnDestroy()
        {
            if (_labelCanvas != null)
            {
                Destroy(_labelCanvas.gameObject);
            }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || _target == null || _label == null ||
                !_label.isActiveAndEnabled)
            {
                return;
            }

            DrawSprite(_iconRect, HeadSprite(_target.character, 0), _indicatorColor);
            DrawSprite(_iconRect, HeadSprite(_target.character, 1), _indicatorColor);

            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            GUIUtility.RotateAroundPivot(_arrowAngle, _arrowRect.center);
            GUI.color = _indicatorColor;
            GUI.DrawTexture(_arrowRect, ArrowTexture(), ScaleMode.StretchToFill, true);
            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
        }

        private static Texture2D _arrow;

        private static float UIScale()
        {
            return Mathf.Max(1f, Screen.height / 1080f);
        }

        /// <summary>箭头贴图：一个矮胖的实心三角，和联机那个箭头一个路数。</summary>
        private static Texture2D ArrowTexture()
        {
            if (_arrow != null)
            {
                return _arrow;
            }

            const int w = 32;
            const int h = 24;
            _arrow = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                // 从左往右收成一个三角
                float t = Mathf.Abs(y - (h - 1) * 0.5f) / ((h - 1) * 0.5f);
                int reach = Mathf.RoundToInt(w * (1f - t * 0.85f));
                for (int x = 0; x < w; x++)
                {
                    bool inside = x < reach;
                    pixels[y * w + x] = inside
                        ? new Color32(255, 255, 255, 255)
                        : new Color32(0, 0, 0, 0);
                }
            }

            _arrow.SetPixels32(pixels);
            _arrow.filterMode = FilterMode.Point;
            _arrow.Apply();
            return _arrow;
        }

        private static Sprite HeadSprite(int character, int layer)
        {
            try
            {
                var view = WoundView.view;
                if (view == null || view.headCharSprites == null || view.headCharSprites.Length < 6)
                {
                    return null;
                }

                int index = Mathf.Clamp(character, 0, 2) * 2 + Mathf.Clamp(layer, 0, 1);
                return view.headCharSprites[index];
            }
            catch
            {
                return null;
            }
        }

        private static void DrawSprite(Rect rect, Sprite sprite, Color color)
        {
            if (sprite == null || sprite.texture == null)
            {
                return;
            }

            Rect tr = sprite.textureRect;
            Texture2D tex = sprite.texture;
            if (tex.width < 1 || tex.height < 1 || tr.width < 1f || tr.height < 1f)
            {
                return;
            }

            var uv = new Rect(tr.x / tex.width, tr.y / tex.height, tr.width / tex.width, tr.height / tex.height);
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTextureWithTexCoords(rect, tex, uv);
            GUI.color = prev;
        }

        private void CreateLabel(PlayerCamera player)
        {
            var defaultFont = TMP_Settings.defaultFontAsset;
            TMP_FontAsset font = defaultFont;
            if (font == null || font.name != "Retro Gaming SDF")
            {
                foreach (var asset in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (asset.name == "Retro Gaming SDF")
                    {
                        font = asset;
                        break;
                    }
                }
            }
            if ((font == null || font.name != "Retro Gaming SDF") && player.traderNameText != null)
            {
                var gameFont = player.traderNameText.font;
                if (gameFont != null)
                {
                    font = gameFont;
                }
            }

            var overlay = new GameObject("UC Signal Locator Overlay", typeof(RectTransform), typeof(Canvas));
            _labelCanvas = overlay.GetComponent<Canvas>();
            _labelCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _labelCanvas.sortingOrder = 1000;

            var textObject = new GameObject("Locator Label", typeof(RectTransform));
            textObject.transform.SetParent(overlay.transform, false);
            _label = textObject.AddComponent<TextMeshProUGUI>();
            _label.font = font;
            _label.raycastTarget = false;
            _label.richText = false;
            _label.enableWordWrapping = false;
            _label.alignment = TextAlignmentOptions.Center;
            var rect = _label.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
        }

        /// <summary>用游戏字体测量标签，再按标签尺寸定位头像和箭头。</summary>
        private bool UpdateIndicator(PlayerCamera player, float alpha)
        {
            var cam = Camera.main;
            if (cam == null)
            {
                return false;
            }

            Vector3 world = _target.transform.position;
            Vector3 screenPoint = cam.WorldToScreenPoint(world);

            // 目标在镜头里就不画（和联机一致）
            if (screenPoint.z > 0f &&
                screenPoint.x > 0f && screenPoint.x < Screen.width &&
                screenPoint.y > 0f && screenPoint.y < Screen.height)
            {
                return false;
            }

            var half = new Vector2(Screen.width, Screen.height) * 0.5f;
            var flat = new Vector2(screenPoint.x, Screen.height - screenPoint.y);
            Vector2 direction = flat - half;
            if (screenPoint.z < 0f)
            {
                direction = -direction;
            }

            if (direction.sqrMagnitude < 0.001f)
            {
                direction = Vector2.up;
            }

            direction.Normalize();

            float scale = UIScale();
            Color color = new Color(1f, 0.92f, 0.55f, alpha);

            Vector2 anchor = half * (Vector2.one + direction * 0.6f);

            float meters = MetersTo(world, player.body.transform.position);
            string text = $"{NameOf(_target)} ( {Mathf.Floor(meters)} M )";

            if (_label == null)
            {
                CreateLabel(player);
            }
            _label.fontSize = Mathf.RoundToInt(20f * scale);
            _label.color = color;
            _label.text = text;
            Vector2 size = _label.GetPreferredValues(text);
            size = new Vector2(Mathf.Ceil(size.x), Mathf.Ceil(size.y));
            _label.rectTransform.anchoredPosition = new Vector2(anchor.x, -anchor.y);
            _label.rectTransform.sizeDelta = size;
            _label.enabled = true;
            var labelRect = new Rect(anchor.x - size.x * 0.5f, anchor.y - size.y * 0.5f, size.x, size.y);

            // 名字下面挂角色头像
            Rect tag = labelRect;
            _iconRect = default;
            if (HeadSprite(_target.character, 0) != null)
            {
                float iconSize = Mathf.Max(size.y * 1.4f, 24f * scale);
                _iconRect = new Rect(
                    labelRect.x + (labelRect.width - iconSize) * 0.5f,
                    labelRect.yMax + 2f * scale,
                    iconSize,
                    iconSize);

                tag = Rect.MinMaxRect(
                    Mathf.Min(labelRect.xMin, _iconRect.xMin),
                    Mathf.Min(labelRect.yMin, _iconRect.yMin),
                    Mathf.Max(labelRect.xMax, _iconRect.xMax),
                    Mathf.Max(labelRect.yMax, _iconRect.yMax));
            }

            // 箭头推到标签外面，再往外一点
            Vector2 arrowPos = anchor + direction * size.magnitude;
            arrowPos = new Vector2(
                Mathf.Clamp(arrowPos.x, tag.xMin, tag.xMax),
                Mathf.Clamp(arrowPos.y, tag.yMin, tag.yMax));
            arrowPos += direction * 30f * scale;

            float arrowW = 32f * scale;
            float arrowH = 24f * scale;
            _arrowRect = new Rect(arrowPos.x - arrowW * 0.5f, arrowPos.y - arrowH * 0.5f, arrowW, arrowH);
            _arrowAngle = Vector2.SignedAngle(Vector2.right, direction);
            _indicatorColor = color;
            return true;
        }
    }
}
