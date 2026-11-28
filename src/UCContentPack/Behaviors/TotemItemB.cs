using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 不死图腾B。
    ///
    /// 这个物品没有"使用"动作：只要它被握在手里或叼在嘴里，触发条件满足时就会
    /// 自动消耗自己并清掉一身重伤。真正的判定与结算都在 <see cref="TotemDriverB"/>。
    /// </summary>
    public sealed class TotemItemB : ICustomItemSetup
    {
        /// <summary>物品 id。改这个要同步改 JSON 文件名和贴图名。</summary>
        public const string Id = "ucb_totem_b";

        private static bool _commandRegistered;

        public void OnSetup(CustomItemInfo info)
        {
            // 不需要玩家主动使用，也不吃鼠标左右键
            info.usable = false;
            info.usableOnLimb = false;
            info.usableWithLMB = false;

            TotemDriverB.EnsureInstalled();
            RegisterConsoleCommands();
        }

        private static void RegisterConsoleCommands()
        {
            if (_commandRegistered)
            {
                return;
            }

            _commandRegistered = true;

            try
            {
                ConsoleCommandRegistry.Register("totemb", "给自己一个不死图腾（B 侧）。", delegate
                {
                    GiveToPlayer();
                });

                // 自测用：给一个图腾，然后立刻把脑组织打到 25%，用来验证触发
                ConsoleCommandRegistry.Register("totembtest", "自测用：给一个图腾并把脑组织打到 25%。", delegate
                {
                    var cam = PlayerCamera.main;
                    var body = cam != null ? cam.body : null;
                    if (body == null)
                    {
                        return;
                    }

                    GiveToPlayer();
                    body.brainHealth = 25f;
                });

                // 脑震荡：moodles.concussion 的判定是 limbs[0].muscleHealth < 14.4
                ConsoleCommandRegistry.Register("concussion", "给自己一个脑震荡（头部肌肉健康打到 10）。", delegate
                {
                    var cam = PlayerCamera.main;
                    var body = cam != null ? cam.body : null;
                    if (body == null)
                    {
                        return;
                    }

                    body.limbs[0].muscleHealth = 10f;
                    Plugin.Log?.LogInfo("[图腾] 已把头部肌肉健康设为 10（脑震荡）。");
                });

                // 调试用：把所有建筑/箱子的掉落类别打印出来。
                // 这些数据在 prefab 里，反编译代码看不到，只能运行时读。
                ConsoleCommandRegistry.Register("lootpools", "列出所有箱子的可开类别与抽取次数（会卡一下）。", delegate
                {
                    try
                    {
                        GameObject[] all = Resources.LoadAll<GameObject>("");
                        var seen = new System.Collections.Generic.HashSet<string>();
                        int found = 0;

                        for (int i = 0; i < all.Length; i++)
                        {
                            var go = all[i];
                            if (go == null)
                            {
                                continue;
                            }

                            var building = go.GetComponent<BuildingEntity>();
                            if (building == null)
                            {
                                continue;
                            }

                            string cats = (building.itemCategoriesToAdd == null || building.itemCategoriesToAdd.Length == 0)
                                ? "(无)"
                                : string.Join(",", building.itemCategoriesToAdd);

                            string key = building.id + "|" + cats + "|" + building.guaranteedDropAmount;
                            if (!seen.Add(key))
                            {
                                continue;
                            }

                            found++;
                            Plugin.Log?.LogInfo(
                                $"[箱子] {building.id}（{go.name}）| 类别: {cats} | 抽取次数: {building.guaranteedDropAmount}");
                        }

                        Plugin.Log?.LogInfo($"[箱子] 共扫到 {found} 种建筑（资源总数 {all.Length}）");
                    }
                    catch (System.Exception ex)
                    {
                        Plugin.Log?.LogWarning("[箱子] 枚举失败：" + ex.Message);
                    }
                });

                // A 侧的不死图腾? 没有自带命令，这里补一个方便联机测试（不改 A 侧代码）
                ConsoleCommandRegistry.Register("totema", "给自己一个不死图腾?（A 侧）。", delegate
                {
                    var cam = PlayerCamera.main;
                    var body = cam != null ? cam.body : null;
                    if (body == null)
                    {
                        return;
                    }

                    var spawned = CustomInstantiate.InstantiateReturn(
                        "uca_totem", body.transform.position, Quaternion.identity);

                    if (spawned != null && spawned.TryGetComponent<Item>(out var item))
                    {
                        body.AutoPickUpItem(item);
                    }
                });
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 控制台命令注册失败：" + ex.Message);
            }
        }

        private static void GiveToPlayer()
        {
            var cam = PlayerCamera.main;
            var body = cam != null ? cam.body : null;
            if (body == null)
            {
                return;
            }

            GameObject spawned = CustomInstantiate.InstantiateReturn(
                Id, body.transform.position, Quaternion.identity);

            if (spawned != null && spawned.TryGetComponent<Item>(out var item))
            {
                body.AutoPickUpItem(item);
            }
        }
    }
}
