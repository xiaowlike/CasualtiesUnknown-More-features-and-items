using System;
using System.IO;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    // Coordinates in the drawing use its top-left corner and are measured at pixel edges.
    internal static class WarRobotArt
    {
        internal const float Ppu = 16f;
        internal const float ModelScale = 2f;
        internal static readonly Vector2 Feet = new Vector2(30.5f, 31f);
        internal static readonly Vector2 Swivel = new Vector2(31f, 19.5f);
        internal static readonly Vector2 Bore = new Vector2(31f, 16f);
        internal static readonly Vector2 BarrelTip = new Vector2(12f, 16f);
        internal static readonly Vector2 YellowPort = new Vector2(36.5f, 16.5f);
        internal static readonly Vector2 SideLampCenter = new Vector2(37f, 12.5f);
        internal static readonly Vector2 FrontLampCenter = new Vector2(32.5f, 12.5f);
        internal static readonly Vector2[] Hips = {
            new Vector2(24.5f, 23.5f), new Vector2(28f, 24.5f),
            new Vector2(33.5f, 23.5f), new Vector2(37f, 23.5f)
        };
        internal static readonly Vector2[] Knees = {
            new Vector2(18.5f, 25f), new Vector2(26.5f, 26f),
            new Vector2(34.5f, 26f), new Vector2(42.5f, 25f)
        };

        internal enum Part
        {
            Hull, Turret, AntennaLamp, LoaderLamp,
            LeftHip, LeftShin, FarLeftHip, FarLeftShin,
            RightHip, RightShin, FarRightHip, FarRightShin,
            Front, FrontLamp, MuzzleFace, Portrait, Count
        }

        private const int W = 59, H = 39;
        private static Sprite[] sprites;
        private static Sprite lightDot;

        internal static Vector3 Offset(Vector2 pixel, Vector2 anchor) =>
            new Vector3(pixel.x - anchor.x, anchor.y - pixel.y, 0f) / Ppu;
        internal static Sprite Get(Part part) => sprites[(int)part];
        internal static Sprite Portrait => Get(Part.Portrait);

        internal static Sprite LightDot
        {
            get
            {
                if (lightDot != null) return lightDot;
                const int size = 7;
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int distance = (x - 3) * (x - 3) + (y - 3) * (y - 3);
                    pixels[y * size + x] = distance <= 1 ? new Color32(255, 184, 161, 255) :
                        distance <= 5 ? new Color32(255, 39, 31, 255) :
                        distance <= 10 ? new Color32(255, 15, 12, 102) : default;
                }
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "Mini War Robot Light Dot", filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
                };
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                lightDot = Sprite.Create(texture, new Rect(0, 0, size, size), Vector2.one * .5f, Ppu, 0, SpriteMeshType.FullRect);
                lightDot.hideFlags = HideFlags.HideAndDontSave;
                return lightDot;
            }
        }

        internal static bool Load()
        {
            if (sprites != null && sprites[0] != null) return true;
            string path = Path.Combine(ContentPackLoader.ResolveContentRoot(), "b", "textures", "ucb_mini_war_robot.png");
            Texture2D source = null;
            try
            {
                source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(source, File.ReadAllBytes(path)) || source.width != W || source.height != H)
                    throw new InvalidDataException("Expected a 59 x 39 sprite");
                Build(source.GetPixels32());
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[迷你战争机器人] 加载像素图失败 " + path + " " + ex.Message);
                return false;
            }
            finally
            {
                if (source != null) UnityEngine.Object.Destroy(source);
            }
        }

        private static Part SidePart(int x, int y)
        {
            if (y < 19) return y == 12 && (x == 36 || x == 37) ? Part.AntennaLamp : Part.Turret;
            if (y == 22 && x >= 28 && x <= 30) return Part.LoaderLamp;
            if (y >= 21 && x < 24) return y < 25 ? Part.LeftHip : Part.LeftShin;
            if (y >= 25 && x < 28) return y < 26 ? Part.FarLeftHip : Part.FarLeftShin;
            if (y >= 23 && x >= 32 && x <= 36) return y < 26 ? Part.RightHip : Part.RightShin;
            if (y >= 21 && x >= (y <= 22 ? 39 : 37)) return y < 25 ? Part.FarRightHip : Part.FarRightShin;
            return Part.Hull;
        }

        private static void Build(Color32[] drawing)
        {
            int count = (int)Part.Count;
            int layers = (int)Part.Portrait;
            var atlasPixels = new Color32[W * H * layers];
            for (int i = 0; i < drawing.Length; i++)
            {
                if (drawing[i].a == 0) continue;
                Part part = SidePart(i % W, H - 1 - i / W);
                atlasPixels[(int)part * W * H + i] = drawing[i];
            }

            // Hand-pixelled head-on face visible only while swivelling through the camera axis.
            // Samples are colors from the supplied drawing, integrated into the same point-filtered atlas.
            var palette = new Color32[] {
                default, drawing[(H-1-9)*W+38], drawing[(H-1-14)*W+24],
                drawing[(H-1-12)*W+29], drawing[(H-1-13)*W+30], drawing[(H-1-12)*W+36],
                drawing[(H-1-17)*W+15], drawing[(H-1-14)*W+14], drawing[(H-1-16)*W+13]
            };
            AddFrame(atlasPixels, palette, Part.Front, 26, 7, new[] {
                "0000000200", "0000000200", "0000000100", "0000000100", "0000000100",
                "0003333100", "0034443310", "0342332331", "0321111231",
                "0321111231", "0132222311", "0013333110"
            });
            AddFrame(atlasPixels, palette, Part.FrontLamp, 32, 12, new[] {"5"});
            AddFrame(atlasPixels, palette, Part.MuzzleFace, 28, 14, new[] {
                "027720", "271172", "216812", "211112", "021120"
            });

            var texture = new Texture2D(W, H * layers, TextureFormat.RGBA32, false);
            texture.name = "Mini War Robot Parts";
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels32(atlasPixels);
            texture.Apply(false, true);
            var result = new Sprite[count];
            for (int i = 0; i < layers; i++)
            {
                Part part = (Part)i;
                Vector2 pixel = part == Part.Hull || part == Part.LoaderLamp || part == Part.Portrait ? Feet : Swivel;
                if (i >= (int)Part.LeftHip && i <= (int)Part.FarRightShin)
                {
                    int member = i - (int)Part.LeftHip;
                    pixel = member % 2 == 0 ? Hips[member / 2] : Knees[member / 2];
                }
                if (part == Part.MuzzleFace) pixel = Bore;
                var pivot = new Vector2(pixel.x / W, 1f - pixel.y / H);
                result[i] = Sprite.Create(texture, new Rect(0f, i * H, W, H), pivot, Ppu, 0, SpriteMeshType.FullRect);
                result[i].name = "Mini War Robot " + part;
                result[i].hideFlags = HideFlags.HideAndDontSave;
            }
            // Native destruction particles read and compress the entire texture.
            // Give them just the assembled robot, on its own readable, block-aligned texture.
            var portrait = new Texture2D(60, 40, TextureFormat.RGBA32, false);
            portrait.name = "Mini War Robot Portrait";
            portrait.filterMode = FilterMode.Point;
            portrait.wrapMode = TextureWrapMode.Clamp;
            portrait.hideFlags = HideFlags.HideAndDontSave;
            var padded = new Color32[60 * 40];
            for (int row = 0; row < H; row++)
                Array.Copy(drawing, row * W, padded, row * 60, W);
            portrait.SetPixels32(padded);
            portrait.Apply(false, false);
            var whole = Sprite.Create(portrait, new Rect(0, 0, W, H),
                new Vector2(Feet.x / W, 1f - Feet.y / H), Ppu, 0, SpriteMeshType.FullRect);
            whole.name = "Mini War Robot Portrait";
            whole.hideFlags = HideFlags.HideAndDontSave;
            result[(int)Part.Portrait] = whole;
            sprites = result;
        }

        private static void AddFrame(Color32[] pixels, Color32[] palette, Part part, int x, int y, string[] rows)
        {
            for (int row = 0; row < rows.Length; row++)
                for (int col = 0; col < rows[row].Length; col++)
                    pixels[(int)part * W * H + (H - 1 - y - row) * W + x + col] = palette[rows[row][col] - '0'];
        }
    }
}
