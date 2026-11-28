using System.IO;
using CUCoreLib.Registries;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 「临时生命」状态图标。
    ///
    /// 走 CUCoreLib 的 MoodleRegistry，而不是自己 patch MoodleManager：
    ///   · 图标会自动归一化到原版状态图标的像素密度，大小和其他情绪一致；
    ///   · 队列里的状态会随联机快照同步，房主加上之后客户端也能看到；
    ///   · 不占用任何 Harmony 补丁，B 侧要用同一个接口也不会撞。
    ///
    /// 每帧调用一次，key 固定，所以是"刷新同一条"而不是叠一堆。
    /// </summary>
    internal static class TotemMoodle
    {
        private const string Key = "uca_totem";
        private const int Intensity = 4;

        private static Sprite icon;
        private static bool tried;

        internal static void Show(TotemShield shield, Body body)
        {
            if (shield == null || body == null)
            {
                return;
            }

            // MoodleRegistry 是全局队列，没有"只给某具身体"的入口。
            // 不拦的话，客机触发一次会让房主和其他客机都挂上「临时生命」图标。
            var local = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (local != null && body != local)
            {
                return;
            }

            EnsureIcon();
            if (icon == null)
            {
                return;
            }

            bool chinese = LocalizedText.IsChinese();
            float liters = body.bloodToLiters(shield.Amount) * body.bloodScale;
            string name = chinese ? "临时生命" : "Temporary Life";
            string desc = chinese
                ? $"守护着你。当前额外生命还剩余：{liters:0.00}L"
                : $"Watching over you. Temporary life remaining: {liters:0.00}L";

            MoodleRegistry.AddMoodle(Intensity, icon, name, desc, key: Key, holdSeconds: 1f);
        }

        private static void EnsureIcon()
        {
            if (icon != null || tried)
            {
                return;
            }

            tried = true;

            try
            {
                string path = ResolvePath();
                // 原版状态图标是 20x20 @ 33.33 ppu；图已经预先缩到 20x20，
                // 这里用同一个 ppu，SetNativeSize 之后就和原版一样大。
                icon = SpriteLoader.LoadPng(path, 33.33f, "临时生命");
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning("[不死图腾] 状态图标加载失败：" + ex.Message);
            }
        }

        private static string ResolvePath()
        {
            string configured = Plugin.ContentRoot.Value;
            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            string root = Path.IsPathRooted(configured)
                ? configured
                : Path.GetFullPath(Path.Combine(pluginDir ?? ".", configured));

            return Path.Combine(root, "a", "textures", "uca_totem_moodle.png");
        }
    }
}
