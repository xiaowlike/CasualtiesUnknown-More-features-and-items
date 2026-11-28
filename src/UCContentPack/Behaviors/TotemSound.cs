using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 不死图腾触发音效。
    ///
    /// 游戏自带的 Sound.Play(string) 只认 Resources 里的音效，
    /// 我们的是内容包里的 .ogg，所以运行时用 UnityWebRequest 读成 AudioClip，
    /// 再走 Sound.Play(AudioClip) 这条路，音量/混音和原版一致。
    ///
    /// 物品一生成就会预加载一次，真正触发时直接播，不会等 IO。
    /// </summary>
    internal static class TotemSound
    {
        private static AudioClip clip;
        private static bool loading;
        private static bool playWhenLoaded;
        private static Vector3 pendingPosition;

        internal static void Preload()
        {
            EnsureLoading();
        }

        internal static void Play(Vector3 position)
        {
            if (clip != null)
            {
                PlayNow(position);
                return;
            }

            pendingPosition = position;
            playWhenLoaded = true;
            EnsureLoading();
        }

        private static void EnsureLoading()
        {
            if (clip != null || loading || Plugin.Instance == null)
            {
                return;
            }

            loading = true;
            Plugin.Instance.StartCoroutine(Load());
        }

        private static IEnumerator Load()
        {
            string path = ResolvePath();

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Plugin.Log?.LogWarning("[不死图腾] 找不到音效文件：" + path);
                loading = false;
                yield break;
            }

            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(
                       new Uri(path).AbsoluteUri,
                       AudioType.OGGVORBIS))
            {
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Plugin.Log?.LogWarning("[不死图腾] 音效加载失败：" + request.error);
                    loading = false;
                    yield break;
                }

                clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip != null)
                {
                    clip.name = "uca_totem_trigger";
                }

                loading = false;

                if (clip != null && playWhenLoaded)
                {
                    playWhenLoaded = false;
                    PlayNow(pendingPosition);
                }
            }
        }

        private static void PlayNow(Vector3 position)
        {
            if (clip == null)
            {
                return;
            }

            // 2D 播放，保证晕倒/黑屏时也听得见；不做随机音高，保持原声。
            Sound.Play(clip, position, twoDimensional: true, pitchShift: false, volume: 0.9f);
        }

        private static string ResolvePath()
        {
            string configured = Plugin.ContentRoot.Value;
            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            string root = Path.IsPathRooted(configured)
                ? configured
                : Path.GetFullPath(Path.Combine(pluginDir ?? ".", configured));

            return Path.Combine(root, "a", "sounds", "uca_totem_trigger.ogg");
        }
    }
}
