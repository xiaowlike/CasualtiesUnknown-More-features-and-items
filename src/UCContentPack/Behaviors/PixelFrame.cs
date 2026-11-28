using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 统一的像素边框样式（项目约定：以后所有按钮都用这个）。
    ///
    /// 画法：四条边 + 四角阶梯
    ///   · 外角挖掉 Corner×Corner
    ///   · 同样的 Corner×Corner 补到内角
    /// 视觉上就是原版那种"角上少一块、边上多一块"的凹角。
    /// </summary>
    internal static class PixelFrame
    {
        /// <summary>边框粗细。</summary>
        internal const float Border = 5f;

        /// <summary>四角的阶梯尺寸（外角挖掉 / 内角补上）。</summary>
        internal const float Corner = 4f;

        internal static readonly Color BorderColor = new Color(1f, 1f, 1f, 0.95f);
        internal static readonly Color FillColor = new Color(0.11f, 0.11f, 0.11f, 0.97f);

        /// <summary>在按钮局部坐标里放一块纯色方块（左下角为原点）。</summary>
        internal static Image AddBox(Transform parent, string name, float x, float y, float w, float h,
                                     Color color, bool raycast)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 0f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, y);

            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        /// <summary>
        /// 给一个已经定位好的按钮铺上边框。
        /// 返回底色 Image —— 拿它当 Button.targetGraphic（点击热区）。
        /// </summary>
        internal static Image Build(Transform parent, float w, float h)
        {
            const float t = Border;
            const float c = Corner;

            var white = BorderColor;
            var dark = FillColor;

            // 底色（内缩一个边框宽），同时作为点击热区
            var fill = AddBox(parent, "Fill", t, t, w - t * 2f, h - t * 2f, dark, true);

            // 四条边：两端各让出 c 像素 → 外角挖掉 c×c
            AddBox(parent, "Top", c, h - t, w - c * 2f, t, white, false);
            AddBox(parent, "Bottom", c, 0f, w - c * 2f, t, white, false);
            AddBox(parent, "Left", 0f, c, t, h - c * 2f, white, false);
            AddBox(parent, "Right", w - t, c, t, h - c * 2f, white, false);

            // 内角补上 c×c 白块
            AddBox(parent, "InnerTL", t, h - t - c, c, c, white, false);
            AddBox(parent, "InnerTR", w - t - c, h - t - c, c, c, white, false);
            AddBox(parent, "InnerBL", t, t, c, c, white, false);
            AddBox(parent, "InnerBR", w - t - c, t, c, c, white, false);

            return fill;
        }
    }
}
