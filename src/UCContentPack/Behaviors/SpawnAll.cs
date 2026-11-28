using System;
using System.Collections.Generic;
using System.Text;
using CUCoreLib.Registries;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 调试命令 <c>spawnall</c>：在鼠标处把游戏内所有物品铺开生成一遍。
    ///
    /// 用途是排查"某个物品到底存在不存在""我的新物品有没有注册进去"，
    /// 以及给截图/测试用。物品按网格排列，保留正常重力（会自然落地堆叠）。
    /// </summary>
    internal static class SpawnAll
    {
        /// <summary>网格间距（世界单位）。物品贴图一般 1u 左右，留 1.2 不会重叠。</summary>
        private const float Spacing = 1.2f;

        private static bool _installed;

        internal static void EnsureInstalled()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;

            try
            {
                ConsoleCommandRegistry.Register(
                    "spawnall",
                    "在鼠标处生成游戏内所有物品（调试用，一次 300 件左右，会卡一下）。",
                    delegate
                    {
                        Run();
                    });

                Plugin.Log?.LogInfo("[生成全部] 命令 spawnall 已注册。");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[生成全部] 注册命令失败：" + ex.Message);
            }
        }

        private static void Run()
        {
            try
            {
                // ---- 前置检查 ----
                var cam = Camera.main;
                if (cam == null)
                {
                    Plugin.Log?.LogWarning("[生成全部] 没有主摄像机。");
                    return;
                }

                var world = WorldGeneration.world;
                if (world == null || !world.worldExists)
                {
                    Plugin.Log?.LogWarning("[生成全部] 还没有进入存档。");
                    return;
                }

                if (Item.GlobalItems == null || Item.GlobalItems.Count == 0)
                {
                    Plugin.Log?.LogWarning("[生成全部] 物品表还没初始化。");
                    return;
                }

                // ---- 收集所有 id（含其他 mod 注册的）----
                var ids = new List<string>(Item.GlobalItems.Keys);
                ids.Sort(StringComparer.OrdinalIgnoreCase);

                // ---- 鼠标世界坐标，网格居中 ----
                var origin = (Vector2)cam.ScreenToWorldPoint(Input.mousePosition);

                int cols = Mathf.CeilToInt(Mathf.Sqrt(ids.Count));
                int rows = Mathf.CeilToInt(ids.Count / (float)cols);

                var start = origin - new Vector2(
                    (cols - 1) * Spacing * 0.5f,
                    (rows - 1) * Spacing * 0.5f);

                var missing = new List<string>();
                int created = 0;

                for (int i = 0; i < ids.Count; i++)
                {
                    string id = ids[i];

                    // 有些 id 只是数据，没有对应预制体（Resources.Load 会返回 null）
                    var prefab = Resources.Load<GameObject>(id);
                    if (prefab == null)
                    {
                        missing.Add(id);
                        continue;
                    }

                    var pos = start + new Vector2(
                        (i % cols) * Spacing,
                        (i / cols) * Spacing);

                    var go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
                    if (go == null)
                    {
                        missing.Add(id);
                        continue;
                    }

                    // 满耐久，方便看清贴图
                    var item = go.GetComponent<Item>();
                    if (item != null)
                    {
                        item.SetCondition(1f);
                    }

                    created++;
                }

                // ---- 报告 ----
                var sb = new StringBuilder();
                sb.Append($"[生成全部] 已生成 {created} / {ids.Count} 件，位置 ({origin.x:0.#}, {origin.y:0.#})，网格 {cols}×{rows}");

                if (missing.Count > 0)
                {
                    sb.Append($"，{missing.Count} 个 id 没有预制体：");
                    int show = Mathf.Min(missing.Count, 20);
                    for (int i = 0; i < show; i++)
                    {
                        if (i > 0)
                        {
                            sb.Append(", ");
                        }

                        sb.Append(missing[i]);
                    }

                    if (missing.Count > show)
                    {
                        sb.Append($" …(还有 {missing.Count - show} 个)");
                    }
                }

                Plugin.Log?.LogInfo(sb.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[生成全部] 执行失败：" + ex);
            }
        }
    }
}
