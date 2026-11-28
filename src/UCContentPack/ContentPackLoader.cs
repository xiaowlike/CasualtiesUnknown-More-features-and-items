using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using Newtonsoft.Json;
using UnityEngine;

namespace UCContentPack
{
    /// <summary>
    /// 内容包加载器：扫描 content 目录下所有 items/*.json，注册物品 / 本地化 / 配方 / 掉落池。
    /// 一个 JSON 文件 = 一个物品，是刻意的设计：两个人永远不会改到同一个文件。
    /// </summary>
    internal static class ContentPackLoader
    {
        internal sealed class LoadReport
        {
            public int Files;
            public int Items;
            public int Recipes;
            public int Failed;
            public readonly List<string> Messages = new List<string>();

            public void Add(string msg)
            {
                Messages.Add(msg);
                Plugin.Log?.LogWarning(msg);
            }
        }

        /// <summary>语言 -> (key -> text)，等 Locale.currentLang 就绪后再灌进去</summary>
        internal static readonly Dictionary<string, Dictionary<string, string>> PendingLocales =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> RegisteredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static bool IsPackItem(string id) => RegisteredIds.Contains(id);

        internal static LoadReport LoadAll()
        {
            var report = new LoadReport();
            string root = ResolveContentRoot();

            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                report.Add($"[内容包] 内容目录不存在：{root}。插件已加载，但没有内容可注册。");
                return report;
            }

            Plugin.Log?.LogInfo($"[内容包] 扫描 {root}");

            var files = Directory
                .EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "items", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (files.Count == 0)
            {
                report.Add($"[内容包] {root} 下没有找到任何 items/*.json。");
                return report;
            }

            foreach (string file in files)
            {
                report.Files++;
                try
                {
                    LoadOne(file, root, report);
                }
                catch (Exception ex)
                {
                    report.Failed++;
                    report.Add($"[内容包] {Path.GetFileName(file)} 加载失败：{ex.GetType().Name}: {ex.Message}");
                }
            }

            Behaviors.ExpBoxItems.Invalidate();

            Plugin.Log?.LogInfo(
                $"[内容包] 完成：文件 {report.Files}，物品 {report.Items}，配方 {report.Recipes}，失败 {report.Failed}");
            return report;
        }

        private static string RelativeTo(string root, string file)
        {
            try
            {
                string full = Path.GetFullPath(file);
                string basePath = Path.GetFullPath(root);
                if (full.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                {
                    return full.Substring(basePath.Length).TrimStart('\\', '/');
                }

                return full;
            }
            catch
            {
                return file;
            }
        }

        internal static string ResolveContentRoot()
        {
            string configured = Plugin.ContentRoot?.Value;
            if (string.IsNullOrWhiteSpace(configured))
            {
                configured = "content";
            }

            if (Path.IsPathRooted(configured))
            {
                return Path.GetFullPath(configured);
            }

            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? Directory.GetCurrentDirectory();
            return Path.GetFullPath(Path.Combine(pluginDir, configured));
        }

        private static void LoadOne(string file, string root, LoadReport report)
        {
            string text = File.ReadAllText(file);
            var def = JsonConvert.DeserializeObject<ItemPack>(text);

            if (def == null)
            {
                report.Failed++;
                report.Add($"[内容包] {Path.GetFileName(file)} 解析为空。");
                return;
            }

            if (string.IsNullOrWhiteSpace(def.Id))
            {
                report.Failed++;
                report.Add($"[内容包] {Path.GetFileName(file)} 缺少 id 字段。");
                return;
            }

            string id = def.Id.Trim();
            if (string.Equals(id, Behaviors.PodPurchaseOrder.RetiredItemId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (!RegisteredIds.Add(id))
            {
                report.Failed++;
                report.Add($"[内容包] 物品 id 重复：'{id}'（{Path.GetFileName(file)}）。后一个被跳过。");
                return;
            }

            if (Item.GlobalItems != null && Item.GlobalItems.ContainsKey(id))
            {
                report.Add($"[内容包] 警告：'{id}' 与原版物品同名，可能覆盖原版行为。建议加 uca_/ucb_ 前缀。");
            }

            // 包根 = items 目录的上一级，例如 content/a
            string itemsDir = Path.GetDirectoryName(file) ?? root;
            string packRoot = Path.GetDirectoryName(itemsDir) ?? root;
            string owner = "uc.contentpack/" + Path.GetFileName(packRoot);

            CustomItemInfo info = ItemBuilder.Build(def, packRoot, file, out Sprite icon);

            ApplyLoot(info, def.Loot, id, file);
            QueueLocale(id, def);

            using (ItemRegistry.BeginOwnerRegistration(owner))
            {
                float freq = def.Loot?.SpawnFrequency ?? 1f;
                if (Math.Abs(freq - Mathf.Round(freq)) > 0.0001f)
                {
                    // 小数权重走 float 重载，CUCoreLib 会按概率摊到条目数上
                    ItemRegistry.Register(id, (ItemInfo)info, icon, freq);
                }
                else
                {
                    info.SpawnFrequency = Mathf.Max(0, Mathf.RoundToInt(freq));
                    ItemRegistry.Register(id, info, icon);
                }

                Behaviors.DirectLoot.Register(id, def.Loot?.DirectChances);
                report.Items++;

                // 永远打一行来源，方便一眼看出"这个物品是从哪个文件来的"
                Plugin.Log?.LogInfo($"[内容包] 物品 {id} ← {RelativeTo(root, file)}");

                if (def.Recipe != null && def.Recipe.Ingredients != null && def.Recipe.Ingredients.Count > 0)
                {
                    var recipe = BuildRecipe(id, def.Recipe);
                    if (recipe != null)
                    {
                        RecipeRegistry.Register(recipe);
                        report.Recipes++;
                    }
                }
            }

            Plugin.Log?.LogDebug($"[内容包] 注册 {id}（{Path.GetFileName(file)}）");
        }

        private static void ApplyLoot(CustomItemInfo info, LootPack loot, string id, string file)
        {
            if (loot == null || loot.Pools == null || loot.Pools.Count == 0)
            {
                return;
            }

            DropPool pools = DropPool.None;
            foreach (string raw in loot.Pools)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string name = raw.Trim();
                if (string.Equals(name, "All", StringComparison.OrdinalIgnoreCase))
                {
                    pools |= DropPool.All;
                    continue;
                }

                if (Enum.TryParse(name, true, out DropPool single))
                {
                    pools |= single;
                }
                else
                {
                    Plugin.Log?.LogWarning(
                        $"[内容包] {Path.GetFileName(file)} 未知掉落池 '{name}'。" +
                        "可用：Corpse / MedicalCrate / FoodCrate / ContainerCrate / Trader1-3 / DropCapsule / CapsuleContainer / All");
                }
            }

            if (pools != DropPool.None)
            {
                info.DropPool = pools;
            }

            if (loot.WorldSpawnPerChunk > 0f)
            {
                info.WorldSpawnPerChunk = loot.WorldSpawnPerChunk;
            }
        }

        private static void QueueLocale(string id, ItemPack def)
        {
            AddLocaleEntry(id, def.Name);
            AddLocaleEntry(id + "dsc", def.Desc);
        }

        private static void AddLocaleEntry(string key, Dictionary<string, string> map)
        {
            if (map == null || map.Count == 0)
            {
                return;
            }

            foreach (var kv in map)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                {
                    continue;
                }

                string lang = kv.Key.Trim();
                if (!PendingLocales.TryGetValue(lang, out var dict))
                {
                    dict = new Dictionary<string, string>(StringComparer.Ordinal);
                    PendingLocales[lang] = dict;
                }

                dict[key] = kv.Value;

                // 同时登记给 CUCoreLib 自己的本地化系统
                try
                {
                    LocaleRegistry.Register("item", key, kv.Value);
                }
                catch
                {
                    // 不是致命问题，忽略
                }
            }
        }

        /// <summary>把已排队的本地化文本灌进游戏当前语言表，让 Locale.GetItem(id) 也能拿到名字。</summary>
        internal static void FlushLocaleIntoGame()
        {
            var lang = Locale.currentLang;
            if (lang?.main == null)
            {
                return;
            }

            string current = Locale.currentLangName;
            if (string.IsNullOrWhiteSpace(current))
            {
                current = "EN";
            }

            if (!PendingLocales.TryGetValue(current, out var dict))
            {
                // 玩家可能用自定义语言包（"维基中文·沙丘版"之类），文件名对不上，
                // 这时按游戏里实际显示的语言选中文或英文，而不是死板地退到 EN。
                string fallback = LocalizedText.IsChinese() ? "zh-CN" : "EN";
                if (!PendingLocales.TryGetValue(fallback, out dict))
                {
                    dict = PendingLocales.Values.FirstOrDefault();
                }
            }

            if (dict == null)
            {
                return;
            }

            foreach (var kv in dict)
            {
                lang.main[kv.Key] = kv.Value;
            }

            // 已注册的物品名字可能是在语言表就绪前算的，这里补一次
            if (Item.GlobalItems != null)
            {
                foreach (var kv in dict)
                {
                    string key = kv.Key;
                    if (key.EndsWith("dsc", StringComparison.Ordinal))
                    {
                        string itemId = key.Substring(0, key.Length - 3);
                        if (Item.GlobalItems.TryGetValue(itemId, out var info))
                        {
                            info.description = kv.Value;
                        }
                    }
                    else if (Item.GlobalItems.TryGetValue(key, out var info))
                    {
                        info.fullName = kv.Value;
                    }
                }
            }

            Plugin.Log?.LogInfo($"[内容包] 已注入 {dict.Count} 条本地化文本（{current}）");
        }

        private static Recipe BuildRecipe(string resultId, RecipePack r)
        {
            var recipe = new Recipe
            {
                INT = Mathf.Max(0, r.Int),
                result = new RecipeResult
                {
                    id = resultId,
                    amount = Mathf.Max(1, r.ResultAmount),
                    resultCondition = r.ResultCondition,
                },
                items = new List<RecipeItem>(),
            };

            if (Enum.TryParse(r.Category, true, out Recipes.RecipeCategory category))
            {
                recipe.category = category;
            }
            else
            {
                Plugin.Log?.LogWarning($"[内容包] 配方分类 '{r.Category}' 无效，回退 Materials。");
                recipe.category = Recipes.RecipeCategory.Materials;
            }

            foreach (var ing in r.Ingredients)
            {
                if (ing == null)
                {
                    continue;
                }

                // 原版的液体材料用毫升计量，固体材料的条件值用 0 到 1。
                float amount = ing.IsLiquid ? Mathf.Max(0f, ing.MinCondition) : Mathf.Clamp01(ing.MinCondition);
                var item = new RecipeItem(amount)
                {
                    destroyItem = ing.Destroy,
                    isLiquid = ing.IsLiquid,
                };

                if (!string.IsNullOrWhiteSpace(ing.Id))
                {
                    item.specific = true;
                    item.specificId = ing.Id.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(ing.Quality))
                {
                    item.specific = false;
                    item.quality = ing.IsLiquid
                        ? new CraftingQuality(ing.Quality.Trim(), amount)
                        : new CraftingQuality(ing.Quality.Trim());
                }
                else
                {
                    Plugin.Log?.LogWarning($"[内容包] 配方 {resultId} 有一项材料既没写 id 也没写 quality，已跳过。");
                    continue;
                }

                recipe.items.Add(item);
            }

            if (recipe.items.Count == 0)
            {
                return null;
            }

            return recipe;
        }
    }
}
