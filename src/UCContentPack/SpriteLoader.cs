using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UCContentPack.Behaviors;
using UnityEngine;

namespace UCContentPack
{
    /// <summary>贴图与颜色的小工具，全部做防御式处理：拿不到就返回 null，绝不抛异常打断加载。</summary>
    internal static class SpriteLoader
    {
        /// <summary>把磁盘上的 PNG 变成游戏能用的 Sprite。PPU 越小，物品在世界上越大。</summary>
        internal static Sprite LoadPng(string path, float pixelsPerUnit, string debugId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Plugin.Log?.LogWarning($"[{debugId}] 找不到贴图：{path}");
                    return null;
                }

                byte[] bytes = File.ReadAllBytes(path);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes))
                {
                    UnityEngine.Object.Destroy(tex);
                    Plugin.Log?.LogWarning($"[{debugId}] 贴图解码失败（不是有效 PNG？）：{path}");
                    return null;
                }

                if (Array.IndexOf(BoomerangItem.AllIds, debugId) >= 0)
                {
                    NormalizeBoomerang(tex, debugId == BoomerangItem.PikaId);
                }

                tex.filterMode = FilterMode.Point;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.name = Path.GetFileNameWithoutExtension(path);

                var sprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f),
                    Mathf.Max(0.01f, pixelsPerUnit),
                    0,
                    SpriteMeshType.FullRect);
                sprite.name = tex.name;

                Plugin.Log?.LogDebug($"[{debugId}] 贴图已加载 {tex.width}x{tex.height} ppu={pixelsPerUnit} <- {path}");
                return sprite;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[{debugId}] 加载贴图异常：{ex.Message}");
                return null;
            }
        }

        private static void NormalizeBoomerang(Texture2D texture, bool removeBlackMatte)
        {
            const int ReferenceSize = 30;
            const byte MinVisibleAlpha = 16;
            int width = texture.width;
            int height = texture.height;
            var pixels = texture.GetPixels32();
            if (removeBlackMatte)
            {
                // 只清理连到画布外缘的黑底，保留图案内部被围住的黑色像素。
                var pending = new Queue<int>();
                var visited = new bool[pixels.Length];
                void Visit(int x, int y)
                {
                    if (x < 0 || y < 0 || x >= width || y >= height)
                    {
                        return;
                    }
                    int index = y * width + x;
                    if (visited[index])
                    {
                        return;
                    }
                    visited[index] = true;
                    Color32 color = pixels[index];
                    if (color.a < MinVisibleAlpha || (color.r == 0 && color.g == 0 && color.b == 0))
                    {
                        pixels[index] = default;
                        pending.Enqueue(index);
                    }
                }

                for (int x = 0; x < width; x++)
                {
                    Visit(x, 0);
                    Visit(x, height - 1);
                }
                for (int y = 1; y < height - 1; y++)
                {
                    Visit(0, y);
                    Visit(width - 1, y);
                }
                while (pending.Count > 0)
                {
                    int index = pending.Dequeue();
                    int x = index % width;
                    int y = index / width;
                    Visit(x - 1, y);
                    Visit(x + 1, y);
                    Visit(x, y - 1);
                    Visit(x, y + 1);
                }
            }

            int left = width, right = -1, bottom = height, top = -1;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a >= MinVisibleAlpha)
                {
                    int x = i % width;
                    int y = i / width;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    bottom = Math.Min(bottom, y);
                    top = Math.Max(top, y);
                }
            }
            if (right < left)
            {
                return;
            }

            int sourceWidth = right - left + 1;
            int sourceHeight = top - bottom + 1;
            int targetSize = Math.Min(ReferenceSize, Math.Min(width, height));
            int offsetX = (width - targetSize) / 2;
            int offsetY = (height - targetSize) / 2;
            var result = new Color32[pixels.Length];
            for (int y = 0; y < targetSize; y++)
            {
                int sourceY = bottom + (2 * y + 1) * sourceHeight / (2 * targetSize);
                for (int x = 0; x < targetSize; x++)
                {
                    int sourceX = left + (2 * x + 1) * sourceWidth / (2 * targetSize);
                    Color32 color = pixels[sourceY * width + sourceX];
                    if (color.a >= MinVisibleAlpha)
                    {
                        result[(y + offsetY) * width + x + offsetX] = color;
                    }
                }
            }
            texture.SetPixels32(result);
            texture.Apply();
        }

        /// <summary>支持 #RGB / #RRGGBB / #RRGGBBAA，失败返回 fallback。</summary>
        internal static Color ParseColor(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return fallback;
            }

            string s = hex.Trim().TrimStart('#');
            try
            {
                if (s.Length == 3)
                {
                    s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
                }

                if (s.Length != 6 && s.Length != 8)
                {
                    return fallback;
                }

                byte r = byte.Parse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte g = byte.Parse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte b = byte.Parse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte a = 255;
                if (s.Length == 8)
                {
                    a = byte.Parse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }

                return new Color32(r, g, b, a);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
