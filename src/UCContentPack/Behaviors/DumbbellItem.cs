using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 哑铃。
    /// 它自己不含每帧逻辑：真正的锻炼流程在 <see cref="DumbbellWorkoutDriver"/> 里跑一份，
    /// 因为同一个动作要同时服务"举哑铃"和"深蹲时举哑铃"两种情况。
    /// </summary>
    public sealed class DumbbellItem : ICustomItemSetup
    {
        /// <summary>物品 id。改这个必须同步改 JSON 文件名和贴图名。</summary>
        public const string Id = "uca_dumbbell";

        private static bool _commandRegistered;

        public void OnSetup(CustomItemInfo info)
        {
            // 允许从物品栏中间的使用键触发（拖过去松手）
            info.usable = true;
            info.useAction = Use;
            info.usableWithLMB = false;
            info.usableOnLimb = false;

            DumbbellWorkoutDriver.EnsureInstalled();
            RegisterConsoleCommand();
        }

        private static void Use(Body body, Item item)
        {
            DumbbellWorkoutDriver.TryUse(body, item);
        }

        /// <summary>控制台输入 dumbbell 直接拿到一个，不用记长 id。</summary>
        private static void RegisterConsoleCommand()
        {
            if (_commandRegistered)
            {
                return;
            }

            _commandRegistered = true;

            try
            {
                ConsoleCommandRegistry.Register("dumbbell", "给自己一个哑铃。", delegate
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
                });

                // 开发自测用：给一个哑铃并立刻开始举，省去手动拿取和点按钮
                ConsoleCommandRegistry.Register("dumbbelltest", "自测用：给一个哑铃并立刻开始举。", delegate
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
                        DumbbellWorkoutDriver.TryUse(body, item);
                    }
                });
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning("[哑铃] 控制台命令注册失败：" + ex.Message);
            }
        }
    }
}

