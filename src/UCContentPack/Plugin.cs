using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CUCoreLib.Helpers;
using UnityEngine;

namespace UCContentPack
{
    /// <summary>
    /// 《未知伤亡》内容包运行时。
    /// 它本身不含任何物品：只负责把 content/ 下的 JSON + PNG 翻译成游戏里的物品。
    /// 两位开发者写内容时不需要碰这个工程，除非要做"纯数据描述不了"的行为。
    /// </summary>
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInDependency("net.cucorelib")]
    [BepInDependency("CasualtiesMP", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "uc.contentpack";
        public const string PluginName = "More features and items";
        public const string Version = "0.1.151";
        internal const string PublicVersion = "0.62";

        internal static ManualLogSource Log;
        internal static Plugin Instance;
        internal static ConfigEntry<string> ContentRoot;
        internal static ConfigEntry<bool> Verbose;
        internal static ConfigEntry<bool> AutoSpawnExpBox;
        internal static ConfigEntry<float> CurlAngle;
        internal static ConfigEntry<bool> MainHandIsFront;

        private void Awake()
        {
            Log = Logger;
            Instance = this;

            ContentRoot = Config.Bind(
                "General",
                "ContentRoot",
                "content",
                "内容包目录。相对路径按插件目录解析，也可以写绝对路径。");

            Verbose = Config.Bind(
                "General",
                "Verbose",
                false,
                "打开后会把每个物品的注册细节写进日志，排查问题时用。");

            AutoSpawnExpBox = Config.Bind(
                "Gameplay",
                "SpawnExpTestCrate",
                false,
                "在第一层出生维生舱自动生成 EXP 测试箱。");

            CurlAngle = Config.Bind(
                "哑铃",
                "举到顶部的角度",
                110f,
                "前臂绕肘关节抬起多少度。110 大约是把手抬到胸前。觉得举得不够高就调大，举过头了就调小。" +
                "如果手臂往反方向转，把这个数改成负数。");

            MainHandIsFront = Config.Bind(
                "哑铃",
                "主手对应前面那条手臂",
                true,
                "游戏里手臂分前后两条。默认主手是前面那条。如果发现举起来的不是拿哑铃的那只手，把这个开关关掉。");

            try
            {
                CCLBase.Initialize(this);
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[内容包] CCLBase.Initialize 失败（热重载会不可用，但不影响加载）：" + ex.Message);
            }

            // 注册本程序集里的物品、界面和世界补丁。
            try
            {
                new HarmonyLib.Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[内容包] 有 Harmony 补丁未能安装：" + ex);
            }

            try
            {
                Behaviors.InsectRepellent.Register();
            }
            catch (System.Exception ex)
            {
                Log.LogError("[驱虫剂] 注册失败：" + ex);
            }

            try
            {
                ContentPackLoader.LoadAll();
                Behaviors.DirectLoot.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogError("[内容包] 加载过程异常终止：" + ex);
            }

            // Register the loose hazards before the Exp box collects its supply list.
            try
            {
                Behaviors.StalactiteFeature.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[下坠物] 初始化失败：" + ex);
            }

            // A 侧：救生舱里的 Exp 补给箱（必须在物品注册之后，才知道箱子里要放哪些物品）
            try
            {
                Behaviors.ExpBox.Register();
                gameObject.AddComponent<Behaviors.ExpBoxSpawner>();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[Exp箱] 初始化失败（不影响其他物品）：" + ex.Message);
            }

            // B 侧：洗澡功能（拖拽液体容器到右上角按钮）
            try
            {
                Behaviors.BathFeature.EnsureInstalled();
                Behaviors.BathPourDriver.EnsureInstalled();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[洗澡] 初始化失败（不影响其他功能）：" + ex.Message);
            }

            // 联机同步：客机动作转成房主执行
            try
            {
                Behaviors.NetSync.EnsureInstalled();
                Behaviors.SprayBottle.Install();
                Behaviors.GardenerGlovesFeature.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[联机] 初始化失败（不影响单机）：" + ex.Message);
            }

            try
            {
                Behaviors.StalactiteDrag.Install();
                Behaviors.StalactiteReplicaMotion.Install();
                Behaviors.PendantWearSync.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[下坠物与吊坠] 同步初始化失败：" + ex);
            }

            try
            {
                Behaviors.RobotCombat.Install();
                Behaviors.MiniRobotWorld.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogError("[迷你战争机器人] 初始化失败：" + ex);
            }

            Behaviors.FoodBag.RegisterConsoleCommands();
            Behaviors.SpawnAll.EnsureInstalled();
            try
            {
                Behaviors.FieldEquipment.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[随身装备] 初始化失败：" + ex);
            }
            try
            {
                Behaviors.BoomerangNetwork.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[回旋镖] 联机初始化失败：" + ex);
            }

            // A 侧：信号定位器（注册联机通道，绘制指向）
            try
            {
                Behaviors.SignalLocatorTracker.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[定位器] 初始化失败（指向功能不可用）：" + ex.Message);
            }

            // A 侧：为生肉注册制作质量，并接入 Together 的制作结算。
            try
            {
                Behaviors.RoastRecipe.Install();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[烤肉] 配方初始化失败：" + ex);
            }

            try
            {
                Behaviors.FoodCrafting.InstallTogether();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[面团与烙饼] 联机配方初始化失败：" + ex);
            }

            StartCoroutine(FlushLocaleWhenReady());
        }

        /// <summary>
        /// 物品在 Awake 阶段就注册完了，但此时游戏的语言表可能还没加载。
        /// 等它好了再把名字/描述灌进去，顺便修掉那些先用 id 当名字的物品。
        /// </summary>
        private IEnumerator FlushLocaleWhenReady()
        {
            for (int i = 0; i < 600; i++)
            {
                if (Locale.currentLang != null && Locale.currentLang.main != null)
                {
                    ContentPackLoader.FlushLocaleIntoGame();
                    Behaviors.RoastRecipe.InjectLocale();
                    Behaviors.FoodCrafting.InjectLocale();
                    Behaviors.InsectRepellent.InjectLocale();
                    Behaviors.StalactiteFeature.SyncVanillaDescriptions();
                    yield break;
                }

                yield return new WaitForSecondsRealtime(0.5f);
            }

            Log?.LogWarning("[内容包] 等待语言表就绪超时（5 分钟），物品名可能显示为 id。");
        }
    }
}
