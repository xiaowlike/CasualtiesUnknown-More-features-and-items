using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(PreRunScript), "Start")]
    internal static class MainMenuBadgePatch
    {
        private static void Postfix(PreRunScript __instance)
        {
            if (__instance.mainCanvas == null || __instance.mainCanvas.transform.Find("UC Content Pack Badge") != null) return;
            var root = new GameObject("UC Content Pack Badge", typeof(RectTransform));
            root.transform.SetParent(__instance.mainCanvas.transform, false);
            if (__instance.cover != null) root.transform.SetSiblingIndex(__instance.cover.transform.GetSiblingIndex() + 1);
            root.AddComponent<MainMenuBadge>().Initialize(__instance);
        }
    }

    internal sealed class MainMenuBadge : MonoBehaviour
    {
        private const float Diameter = 116f;
        private const float Orbit = 30f;
        private const float ItemSize = 25f;
        private const float SwapPeriod = 3f;
        private static readonly string[] OpeningItems = { SprayBottle.Id, "uca_heart_pendant", "uca_dumbbell" };
        private readonly List<Sprite> items = new();
        private readonly List<Sprite> ownedSprites = new();
        private readonly List<Texture2D> ownedTextures = new();
        private readonly Image[] slots = new Image[3];
        private readonly float[] spectrum = new float[1024];
        private RectTransform badge;
        private Image rim;
        private PreRunScript menu;
        private Button button;
        private MainMenuSettings settings;
        private AudioClip track;
        private float elapsed;
        private float musicAverage;
        private float pulse;
        private float nextBeat;
        private int displayedBatch = -1;

        internal void Initialize(PreRunScript owner)
        {
            menu = owner;
            badge = (RectTransform)transform;
            badge.anchorMin = badge.anchorMax = new Vector2(0f, 1f);
            badge.anchoredPosition = new Vector2(78f, -78f);
            badge.sizeDelta = Vector2.one * Diameter;
            rim = AddImage("Status rim", MakeRim(), Vector2.one * Diameter);
            rim.raycastTarget = true;
            rim.alphaHitTestMinimumThreshold = 0.25f;
            button = gameObject.AddComponent<Button>();
            button.targetGraphic = rim;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(OpenSettings);
            AddImage("Pixel center", MakeCenter(), new Vector2(12f, 12f));

            var ids = ItemRegistry.GetRegisteredItemIds()
                .Where(id => ContentPackLoader.IsPackItem(id) &&
                    id != ExpBox.Id && id != RoastRecipe.ResultId)
                .OrderBy(id => id, StringComparer.Ordinal);
            foreach (string id in OpeningItems.Concat(ids.Where(id => !OpeningItems.Contains(id))))
            {
                if (ItemRegistry.TryGetIcon(id, out var icon) && icon != null) items.Add(Trim(icon));
            }

            for (int i = 0; i < slots.Length; i++)
            {
                float angle = (-90f - i * 120f) * Mathf.Deg2Rad;
                Vector2 outward = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Image item = slots[i] = AddImage("Orbit item " + (i + 1), null, Vector2.one * ItemSize);
                item.rectTransform.anchoredPosition = outward * Orbit;
                item.rectTransform.localRotation = Quaternion.Euler(0f, 0f, Vector2.SignedAngle(Vector2.up, -outward));
            }
            DrawItems();
            UpdateVisibility();
        }

        private Image AddImage(string name, Sprite sprite, Vector2 size)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(transform, false);
            image.rectTransform.sizeDelta = size;
            image.sprite = sprite;
            image.preserveAspect = true;
            image.raycastTarget = false;
            return image;
        }

        private void Update()
        {
            if (menu == null || !UpdateVisibility()) return;

            float dt = Time.unscaledDeltaTime;
            elapsed += dt;
            badge.localRotation = Quaternion.Euler(0f, 0f, -18f * elapsed % 360f);
            badge.localScale = Vector3.one * (1f + 0.21f * UpdatePulse(menu.menuSource, dt));
            DrawItems();
        }

        private bool MenuVisible() =>
            (menu.runSettingsScreen == null || !menu.runSettingsScreen.activeSelf) &&
            (menu.creditsScreen == null || !menu.creditsScreen.activeSelf) &&
            (menu.contentWarning == null || !menu.contentWarning.activeSelf) &&
            (menu.tutorialWarning == null || !menu.tutorialWarning.activeSelf);

        private bool UpdateVisibility()
        {
            bool visible = MenuVisible();
            if (rim.enabled != visible)
            {
                foreach (var image in GetComponentsInChildren<Image>()) image.enabled = visible;
                button.interactable = visible;
            }
            return visible;
        }

        private void OpenSettings()
        {
            if (!MenuVisible()) return;
            if (settings == null) settings = MainMenuSettings.Create(menu);
            settings.Open();
        }

        private void DrawItems()
        {
            int batch = Mathf.FloorToInt(elapsed / SwapPeriod);
            if (items.Count == 0 || batch == displayedBatch) return;
            displayedBatch = batch;
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i].sprite = items[(batch * slots.Length + i) % items.Count];
            }
        }

        private float UpdatePulse(AudioSource source, float dt)
        {
            float music = 0f;
            if (source != null && source.isPlaying && !source.mute && source.volume > 0f && AudioListener.volume > 0f)
            {
                if (track != source.clip)
                {
                    track = source.clip;
                    musicAverage = 0f;
                    pulse = 0f;
                    nextBeat = elapsed;
                }
                source.GetSpectrumData(spectrum, 0, FFTWindow.BlackmanHarris);
                float binWidth = (float)AudioSettings.outputSampleRate / (2 * spectrum.Length);
                for (int i = 1; i < spectrum.Length && i * binWidth <= 1000f; i++)
                    music += spectrum[i] * (i * binWidth <= 250f ? 1f : 0.18f);
            }
            return StepPulse(music, dt);
        }

        private float StepPulse(float music, float dt)
        {
            pulse *= Mathf.Exp(-7f * dt);
            float onset = Mathf.InverseLerp(1.25f, 2.5f, music / Mathf.Max(0.00005f, musicAverage));
            if (elapsed >= nextBeat && onset > 0.1f)
            {
                pulse = Mathf.Max(pulse, onset);
                nextBeat = elapsed + 0.18f;
            }
            musicAverage = Mathf.Lerp(musicAverage, music, 1f - Mathf.Exp(-2.5f * dt));
            // Retain a smaller response for sustained notes between sharp transients.
            return Mathf.Max(pulse, 0.22f * Mathf.Clamp01(music * 60f));
        }

        private Sprite Trim(Sprite icon)
        {
            Texture2D texture = icon.texture;
            if (texture == null || !texture.isReadable || icon.packed) return icon;
            var rect = icon.rect;
            int width = (int)rect.width;
            int height = (int)rect.height;
            var pixels = texture.GetPixels32();
            int left = width;
            int bottom = height;
            int right = -1;
            int top = -1;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (pixels[((int)rect.y + y) * texture.width + (int)rect.x + x].a < 12) continue;
                left = Mathf.Min(left, x);
                right = Mathf.Max(right, x);
                bottom = Mathf.Min(bottom, y);
                top = Mathf.Max(top, y);
            }
            if (right < left || (left == 0 && bottom == 0 && right == width - 1 && top == height - 1)) return icon;
            var trimmed = Sprite.Create(texture, new Rect(rect.x + left, rect.y + bottom, right - left + 1, top - bottom + 1),
                new Vector2(0.5f, 0.5f), icon.pixelsPerUnit);
            ownedSprites.Add(trimmed);
            return trimmed;
        }

        private Sprite MakeCenter()
        {
            const int size = 5;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                if ((x == 0 || x == size - 1) && (y == 0 || y == size - 1)) continue;
                pixels[y * size + x] = new Color32(238, 237, 235, 255);
            }
            return MakePixelSprite("Badge center", pixels, size);
        }

        private Sprite MakeRim()
        {
            const int size = 20;
            var pixels = new Color32[size * size];
            var interior = new Color32(42, 27, 29, 245);
            byte[] native = ReadGameRim();
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int index = y * size + x;
                if (native != null)
                {
                    int p = index * 4;
                    pixels[index] = native[p + 3] > 0 && native[p + 1] < 190 && native[p] > native[p + 1] * 1.3f
                        ? interior : new Color32(native[p], native[p + 1], native[p + 2], native[p + 3]);
                }
                else
                {
                    float r = new Vector2(x - 9.5f, y - 9.5f).magnitude;
                    if (r < 9.8f) pixels[index] = r < 8.35f ? interior : new Color32(240, 239, 235, 255);
                }
            }
            return MakePixelSprite("Badge status rim", pixels, size);
        }

        // The strongest bleed status uses mood4, a 20x20 RGBA32 texture in the gameplay scene.
        // Read it from the installed 1.0.2 game so the main menu need not load a world or ship the game asset.
        private static byte[] ReadGameRim()
        {
            const long offset = 23480620;
            const int byteCount = 20 * 20 * 4;
            const string fingerprint = "BD4D535602B89902586FD4D7BF6A80EFACED92511B3952DFB2E54012374D6BCC";
            try
            {
                using var file = File.OpenRead(Path.Combine(Application.dataPath, "sharedassets1.assets"));
                if (file.Length < offset + byteCount) return null;
                file.Position = offset;
                using var reader = new BinaryReader(file);
                byte[] pixels = reader.ReadBytes(byteCount);
                using var sha = SHA256.Create();
                string hash = BitConverter.ToString(sha.ComputeHash(pixels)).Replace("-", "");
                return hash == fingerprint ? pixels : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private Sprite MakePixelSprite(string name, Color32[] pixels, int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply();
            ownedTextures.Add(texture);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            ownedSprites.Add(sprite);
            return sprite;
        }

        private void OnDestroy()
        {
            foreach (Sprite sprite in ownedSprites) Destroy(sprite);
            foreach (Texture2D texture in ownedTextures) Destroy(texture);
        }
    }
}
