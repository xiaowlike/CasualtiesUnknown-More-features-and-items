using System;
using System.Collections;
using System.IO;
using System.Reflection;
using CUCoreLib.Networking;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 不死图腾B 的判定与结算。
    ///
    /// 触发条件（任意一条成立即触发，物品被消耗）：
    ///   1. 失血速度 ≥ 1.00 L/min
    ///   2. 脑组织完整度 &lt; 30%
    ///   3. 按下 ESC 菜单里的自爆按钮（见 TotemSelfDestructPatch）
    ///   4. 身上挂着下列任一重伤状态（阈值全部对齐 MoodleManager.AddAllMoodles）
    ///
    /// 阈值来源：reference/GameDecompiled/MoodleManager.cs 的 AddAllMoodles()。
    /// 这里不按 moodle 名字判断，而是直接读同一批 Body 字段，避免"界面显示了但代码不知道"。
    /// </summary>
    internal sealed class TotemDriverB : MonoBehaviour
    {
        /// <summary>
        /// 血容量单位 → 升/分 的换算。
        /// Body.bloodVolume 满值是 100，游戏里按 5L 算，所以 1 单位 = 0.05L；
        /// 每秒掉 1 单位 = 每分钟 3 L。失血 1.00 L/m ⇔ totalBleedSpeed 0.3333。
        /// </summary>
        internal const float LitersPerMinutePerUnit = 3f;

        /// <summary>触发阈值：1.00 L/min。</summary>
        internal const float BleedThresholdLpm = 1f;

        /// <summary>脑组织完整度阈值（%）。</summary>
        internal const float BrainHealthThreshold = 30f;

        /// <summary>
        /// "认知障碍"（moodles.braindamage1）在游戏里的判定是 brainHealth &lt; 95，
        /// 而角色出生时脑健康本来就是 75~90 —— 按字面实现会一出生就烧掉图腾。
        /// 所以这里取"重度神经生理衰退"那一档（&lt; 60），要改回 95 就动这个常量。
        /// </summary>
        internal const float CognitiveThreshold = 60f;

        private static TotemDriverB _instance;

        private float _nextScan;

        private static AudioClip _triggerClip;
        private static bool _clipLoadStarted;

        private static int _okFields;
        private static int _failFields;

        /// <summary>同一具身体两次触发之间的最短间隔（秒），防止同步回滚导致连环触发。</summary>
        private const float RetriggerCooldown = 6f;

        private static readonly System.Collections.Generic.Dictionary<Body, float> LastTrigger =
            new System.Collections.Generic.Dictionary<Body, float>();

        private static readonly System.Collections.Generic.List<Body> _deadBodies =
            new System.Collections.Generic.List<Body>();

        /// <summary>已经打过"发现持有图腾"日志的身体，避免每 0.2 秒刷一次。</summary>
        private static readonly System.Collections.Generic.HashSet<Body> _loggedHolders =
            new System.Collections.Generic.HashSet<Body>();

        internal static void EnsureInstalled()
        {
            if (_instance != null)
            {
                return;
            }

            var host = Plugin.Instance;
            if (host == null)
            {
                Plugin.Log?.LogWarning("[图腾] 插件实例还没就绪，驱动未能安装。");
                return;
            }

            _instance = host.gameObject.AddComponent<TotemDriverB>();
            Plugin.Log?.LogInfo("[图腾] 不死图腾（B 侧）驱动已安装。");

            try
            {
                Plugin.Log?.LogInfo(
                    "[图腾] 联机状态：" +
                    $"Available={MultiplayerApi.IsAvailable} Running={MultiplayerApi.IsRunning} " +
                    $"IsClient={MultiplayerApi.IsClient} IsServer={MultiplayerApi.IsServer} " +
                    $"Receivers={MultiplayerApi.BridgeReceiversInstalled}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 读取联机状态失败：" + ex.Message);
            }

            // 音效是运行时从 content/b/sounds 读的 ogg，先异步解码好，
            // 免得第一次触发时还没加载完导致没声音
            if (!_clipLoadStarted)
            {
                _clipLoadStarted = true;
                _instance.StartCoroutine(LoadTriggerClip());
            }

            RegisterFxHandler();
        }

        /// <summary>把 content/b/sounds/ucb_totem_b.ogg 读成 AudioClip。</summary>
        private static IEnumerator LoadTriggerClip()
        {
            string path = null;
            try
            {
                string dllDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(dllDir))
                {
                    path = Path.Combine(dllDir, "content", "b", "sounds", "ucb_totem_b.ogg");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 定位音效文件失败：" + ex.Message);
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Plugin.Log?.LogWarning("[图腾] 没找到音效文件：" + (path ?? "(空路径)"));
                yield break;
            }

            string url = "file:///" + path.Replace('\\', '/');

            using (var request = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.OGGVORBIS))
            {
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Plugin.Log?.LogWarning("[图腾] 音效加载失败：" + request.error);
                    yield break;
                }

                _triggerClip = DownloadHandlerAudioClip.GetContent(request);
                Plugin.Log?.LogInfo(_triggerClip != null
                    ? $"[图腾] 音效已就绪：{_triggerClip.length:F2} 秒"
                    : "[图腾] 音效解码为空。");
            }
        }

        private void Update()
        {
            // 不需要每帧扫：0.2 秒一次足够，触发条件都不是毫秒级的
            if (Time.unscaledTime < _nextScan)
            {
                return;
            }

            _nextScan = Time.unscaledTime + 0.2f;

            // 房主（或单机）对"所有身体"判定，包括客机的身体 ——
            // 房主的背包是权威数据，客机的物品移动会通过 MoveCommit 上报到这里，
            // 所以房主能看见客机手里的图腾，直接在房主这边结算 + 消耗，
            // 客机那边的数值和物品都会随快照/物品同步下来。
            // 客机自己只判定本地身体，改动通过 ApplyAbsolute 发给房主。
            // 只有房主（或单机）判定。
            // 客机**不能**自己判定：物品销毁不跨机同步，两边各消耗一份的话，
            // 一个图腾会被用两次（客机一次、房主一次），还会出现"你听得到我听不到"。
            // 客机的身体由房主统一结算，数值随快照回来。
            if (IsAuthority())
            {
                EvaluateAllBodies();
            }
        }

        /// <summary>是否处于联机会话（单机时 CUCoreLib 的各种状态位都不可靠，只认 IsRunning）。</summary>
        private static bool NetworkActive()
        {
            try
            {
                return MultiplayerApi.IsRunning;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 当前机器是不是"权威方"：单机，或者联机里的房主。
        /// 注意 CUCoreLib 的 IsClient 在单机下也是 true（Net.Type 默认就是 Client），
        /// 所以必须先看 IsRunning，不能只判断 IsClient/IsServer。
        /// </summary>
        internal static bool IsAuthority()
        {
            try
            {
                if (!MultiplayerApi.IsRunning)
                {
                    return true;
                }

                return MultiplayerApi.IsServer;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>房主侧：遍历所有身体（含客机），谁满足条件就给谁结算。</summary>
        private void EvaluateAllBodies()
        {
            Body[] bodies = FindObjectsOfType<Body>();
            for (int i = 0; i < bodies.Length; i++)
            {
                var body = bodies[i];
                if (body == null || !body.alive)
                {
                    continue;
                }

                int slot = FindTotemSlot(body);
                if (slot < 0)
                {
                    continue;
                }

                // 诊断：房主能不能看见"别人手里的图腾"是联机能不能救人的前提，
                // 每具身体只打一次，测试时一眼就能判断。
                if (_loggedHolders.Add(body))
                {
                    var local = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                    Plugin.Log?.LogInfo(
                        $"[图腾] 房主扫描：发现 {body.name} 持有图腾" +
                        $"（本地身体={body == local}，槽位 {slot}）");
                }

                string reason = Evaluate(body);
                if (reason == null)
                {
                    continue;
                }

                TryTriggerItem(body, body.GetItem(slot), reason);
            }

            // 清理已经销毁的身体，避免冷却表越攒越大
            if (LastTrigger.Count > 8)
            {
                _deadBodies.Clear();
                foreach (var pair in LastTrigger)
                {
                    if (pair.Key == null)
                    {
                        _deadBodies.Add(pair.Key);
                    }
                }

                for (int i = 0; i < _deadBodies.Count; i++)
                {
                    LastTrigger.Remove(_deadBodies[i]);
                }
            }
        }

        /// <summary>满足条件时消耗图腾并结算。给 Update 和自爆补丁共用。</summary>
        internal static bool TryTrigger(Body body, string reason)
        {
            if (body == null)
            {
                return false;
            }

            int slot = FindTotemSlot(body);
            if (slot < 0)
            {
                return false;
            }

            return TryTriggerItem(body, body.GetItem(slot), reason);
        }

        /// <summary>
        /// 对指定的那一件图腾结算。拾取瞬间走这条（那时它可能还没进手部槽位）。
        /// </summary>
        internal static bool TryTriggerItem(Body body, Item item, string reason)
        {
            if (!IsAuthority() || body == null || !body.alive || item == null ||
                item.id != TotemItemB.Id || item.condition <= 0f)
            {
                return false;
            }

            // 防连环触发：客户端把治疗请求发给房主后，房主下一次快照广播回来之前
            // 本地数值还是坏的；如果物品因为同步被"复活"，就会立刻再触发一次。
            float last;
            if (LastTrigger.TryGetValue(body, out last) && Time.unscaledTime - last < RetriggerCooldown)
            {
                return false;
            }

            LastTrigger[body] = Time.unscaledTime;

            Plugin.Log?.LogInfo($"[图腾] 触发：{reason}");

            Apply(body);
            PlayTriggerSound(body.transform.position);
            SpawnBurst(body.transform.position);
            BroadcastFx(body.transform.position);

            // 消耗掉整个图腾：耐久归零 → 物品自身的 destroyAtZeroCondition 会销毁它
            item.SetCondition(0f);
            return true;
        }

        // ------------------------------------------------------------------
        // 表现：音效 + 粒子
        // ------------------------------------------------------------------

        private const string FxChannel = "ucb_totem_fx";

        /// <summary>
        /// 把"图腾触发了"广播给其他机器，让所有人都听到音效、看到粒子。
        /// Sound.Play 是纯本地播放，不广播的话只有触发的那台机器听得到。
        /// </summary>
        private static void BroadcastFx(Vector3 position)
        {
            try
            {
                if (!MultiplayerApi.IsRunning)
                {
                    return;
                }

                var payload = new JObject
                {
                    ["x"] = position.x,
                    ["y"] = position.y,
                };

                MultiplayerApi.Broadcast(FxChannel, payload, includeHost: false);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 音效广播失败：" + ex.Message);
            }
        }

        private static void RegisterFxHandler()
        {
            try
            {
                MultiplayerApi.RegisterClientHandler(FxChannel, token =>
                {
                    try
                    {
                        if (token == null)
                        {
                            return;
                        }

                        float x = token.Value<float>("x");
                        float y = token.Value<float>("y");
                        var position = new Vector3(x, y, 0f);

                        PlayTriggerSound(position);
                        SpawnBurst(position);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log?.LogWarning("[图腾] 远端特效播放失败：" + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 特效广播注册失败：" + ex.Message);
            }
        }

        private static void PlayTriggerSound(Vector3 position)
        {
            if (_triggerClip == null)
            {
                Plugin.Log?.LogWarning("[图腾] 音效还没加载好，这次没有声音。");
                return;
            }

            try
            {
                Sound.Play(_triggerClip, position, twoDimensional: false, volume: 1f);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 音效播放失败：" + ex.Message);
            }
        }

        /// <summary>淡绿 / 绿 / 淡黄，三色随机。</summary>
        private static readonly Color[] BurstColors =
        {
            new Color(0.78f, 0.94f, 0.63f),
            new Color(0.44f, 0.81f, 0.29f),
            new Color(0.96f, 0.94f, 0.63f),
        };

        /// <summary>
        /// 借用游戏自己的 Special/FurExplode 粒子预制体（材质和着色器都是现成的、风格一致），
        /// 再把主模块改成"围绕身体炸开一小圈 → 受重力往下飘 → 后半程淡出"。
        /// </summary>
        private static void SpawnBurst(Vector3 position)
        {
            try
            {
                var prefab = Resources.Load<GameObject>("Special/FurExplode");
                if (prefab == null)
                {
                    Plugin.Log?.LogWarning("[图腾] 没找到粒子预制体 Special/FurExplode。");
                    return;
                }

                var go = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
                var ps = go.GetComponent<ParticleSystem>();
                if (ps == null)
                {
                    UnityEngine.Object.Destroy(go);
                    return;
                }

                var main = ps.main;
                main.loop = false;
                main.startColor = new ParticleSystem.MinMaxGradient(BuildColorGradient())
                {
                    mode = ParticleSystemGradientMode.RandomColor
                };
                main.startSpeed = new ParticleSystem.MinMaxCurve(0.9f, 2.6f);
                main.startLifetime = new ParticleSystem.MinMaxCurve(1.8f, 3.0f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.06f, 0.15f);
                main.gravityModifier = 0.32f;
                main.maxParticles = 400;

                var emission = ps.emission;
                emission.rateOverTime = 0f;
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 110) });

                var shape = ps.shape;
                shape.enabled = true;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.radius = 1.4f;

                // 后半程淡出，落到地上时正好消失
                var col = ps.colorOverLifetime;
                col.enabled = true;
                var fade = new Gradient();
                fade.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.9f, 0.55f), new GradientAlphaKey(0f, 1f) });
                col.color = new ParticleSystem.MinMaxGradient(fade);

                ps.Play();
                UnityEngine.Object.Destroy(go, 6f);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[图腾] 粒子生成失败：" + ex.Message);
            }
        }

        private static Gradient BuildColorGradient()
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[]
                {
                    new GradientColorKey(BurstColors[0], 0f),
                    new GradientColorKey(BurstColors[1], 0.5f),
                    new GradientColorKey(BurstColors[2], 1f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return gradient;
        }

        /// <summary>给拾取补丁用：当前身体是否满足任一触发条件，返回原因或 null。</summary>
        internal static string EvaluateFor(Body body)
        {
            return body == null ? null : Evaluate(body);
        }

        /// <summary>图腾必须在左手、右手或嘴里。返回槽位下标，没有就 -1。</summary>
        internal static int FindTotemSlot(Body body)
        {
            if (body == null || body.slots == null)
            {
                return -1;
            }

            for (int i = 0; i < body.slots.Length; i++)
            {
                var slot = body.slots[i];
                if (slot == null)
                {
                    continue;
                }

                bool handOrMouth = slot.isHand || (slot.limb != null && slot.limb.isHead);
                if (!handOrMouth)
                {
                    continue;
                }

                var item = body.GetItem(i);
                if (item != null && item.id == TotemItemB.Id)
                {
                    return i;
                }
            }

            return -1;
        }

        // ------------------------------------------------------------------
        // 判定
        // ------------------------------------------------------------------

        private static string Evaluate(Body body)
        {
            float lpm = body.totalBleedSpeed * LitersPerMinutePerUnit;
            if (lpm >= BleedThresholdLpm)
            {
                return $"失血 {lpm:F2} L/m";
            }

            if (body.brainHealth < BrainHealthThreshold)
            {
                return $"脑组织 {body.brainHealth:F0}%";
            }

            return CheckDebuffs(body);
        }

        /// <summary>逐条对齐 MoodleManager.AddAllMoodles 的阈值。</summary>
        private static string CheckDebuffs(Body body)
        {
            var limbs = body.limbs;

            // 脑 / 神经
            if (body.brainHealth < CognitiveThreshold) return "认知障碍";
            if (body.strokeAmount > 70f) return "中风";
            if (limbs[0].muscleHealth < 14.4f) return "脑震荡";

            // 心脏 / 循环
            if (body.inCardiacArrest) return "心脏骤停";
            if (body.fibrillationProgress > 75f) return "室颤";
            if (body.bloodPressure < 60f) return "循环系统衰竭";
            if (body.bloodPressure > 180f) return "危重高血压";
            if (body.septicShock > 80f) return "感染性休克";
            if (body.septicShock > 10f) return "败血症";

            // 呼吸
            if (!body.breathing) return "呼吸停止";
            if (limbs[1].muscleHealth < 4f) return "肺衰竭";
            if (body.hasPulmonaryEmbolism) return "肺栓塞";
            if (body.bloodOxygen < 45f) return "危重低血氧";

            // 出血
            if (body.totalBleedSpeed > 0.3f) return "灾难性出血";

            // 感染 / 中毒 / 辐射
            if (MaxInfection(limbs) > 80f) return "危重感染";
            if (body.venomCurrent + body.venomFake > 90f) return "中毒危象";
            if (body.radiationSickness > 80f) return "切尔诺贝利模仿者";

            // 药物
            if (body.overdoseIndex > 0) return "药物过量";
            if (body.TryGetComponent<Painkillers>(out var pk))
            {
                if (pk.actualOpiateReception > 80f) return "阿片类药物过量";
                if (pk.actualOpiateReception < -34f) return "严重的戒断";
            }

            // 全身状态
            if (body.thirst > 175f) return "水中毒";
            if (body.sicknessAmount > 75f) return "病得很重";
            if (body.temperature < 28f) return "严重失温";
            if (body.temperature > 41.5f) return "严重中暑";
            if (body.traumaAmount > 80f) return "精神崩溃";
            if (body.totalHappiness <= -75f) return "万念俱灰";

            return null;
        }

        private static float MaxInfection(Limb[] limbs)
        {
            float max = 0f;
            for (int i = 0; i < limbs.Length; i++)
            {
                if (limbs[i] != null && limbs[i].infectionAmount > max)
                {
                    max = limbs[i].infectionAmount;
                }
            }

            return max;
        }

        // ------------------------------------------------------------------
        // 结算
        //
        // 联机关键：所有写入都走 MultiplayerApi.ApplyAbsolute。
        //   单机 / 房主 → 直接写字段；
        //   客户端     → 打包成请求发给房主，房主改完再广播回来。
        // 直接本地赋值在客户端会在 0.9 秒内被房主的医疗快照覆盖，等于没治。
        // ------------------------------------------------------------------

        internal static void Apply(Body body)
        {
            var limbs = body.limbs;
            _okFields = 0;
            _failFields = 0;

            // ---------- 脑 / 神经 ----------
            SetB(body, "brainHealth", 100f);
            SetB(body, "consciousness", 100f);
            SetB(body, "strokeAmount", 0f);
            SetB(body, "brainGrowSickness", 0f);
            SetB(body, "hearingLoss", 0f);

            // ---------- 心脏 / 循环 ----------
            // inCardiacArrest 是只读属性（heartRate < 20），只能靠心率恢复
            SetB(body, "fibrillationProgress", 0f);
            if (body.heartRate < 60f || body.heartRate > 110f) SetB(body, "heartRate", 75f);
            if (body.bloodPressure < 90f || body.bloodPressure > 140f) SetB(body, "bloodPressure", 115f);
            SetB(body, "bloodOxygen", 100f);
            SetB(body, "septicShock", 0f);
            SetB(body, "painShock", 0f);

            // ---------- 呼吸 ----------
            SetBB(body, "breathing", true);
            if (body.respiratoryRate < 100f) SetB(body, "respiratoryRate", 100f);
            SetBB(body, "hasPulmonaryEmbolism", false);
            SetB(body, "hemothorax", 0f);
            SetB(body, "barotrauma", 0f);

            // ---------- 中毒 / 辐射 / 药物 ----------
            SetB(body, "venomCurrent", 0f);
            SetB(body, "venomFake", 0f);
            SetB(body, "radiationSickness", 0f);

            // 下面两个不是 Body 的 float 字段，走不了字段通道，只能本地写：
            //   overdoseIndex 是 int；阿片受体在 Painkillers 组件上。
            body.overdoseIndex = 0;
            if (body.TryGetComponent<Painkillers>(out var pk)) pk.actualOpiateReception = 0f;

            // ---------- 体温 / 恶心 / 创伤 / 精神 ----------
            SetB(body, "temperature", 37f);
            SetB(body, "sicknessAmount", 0f);
            SetB(body, "traumaAmount", 0f);
            SetB(body, "horrifiedLevel", 0f);
            SetB(body, "badSleepAmount", 0f);

            // ---------- 脏 / 湿 / 体力 / 免疫 ----------
            SetB(body, "dirtyness", 0f);
            SetB(body, "wetness", 0f);
            if (body.energy < 100f) SetB(body, "energy", 100f);
            if (body.stamina < 100f) SetB(body, "stamina", 100f);
            if (body.immunity < 100f) SetB(body, "immunity", 100f);
            if (body.clawHealth < 100f) SetB(body, "clawHealth", 100f);

            // ---------- 按肢体 ----------
            SetB(body, "internalBleeding", 0f);
            for (int i = 0; i < limbs.Length; i++)
            {
                var limb = limbs[i];
                if (limb == null || limb.dismembered)
                {
                    continue;
                }

                SetL(limb, "bleedAmount", 0f);
                SetL(limb, "bandageSlowAmount", 0f);
                SetL(limb, "infectionAmount", 0f);
                SetL(limb, "pain", 0f);
                limb.shrapnel = 0;   // int 字段，本地写

                if (limb.skinHealth < 100f) SetL(limb, "skinHealth", 100f);
                if (limb.muscleHealth < 100f) SetL(limb, "muscleHealth", 100f);

                // 脱臼：把复位倒计时清零，游戏自己的检查会调 UnDislocate()
                if (limb.dislocated) SetL(limb, "dislocationTimer", 0f);

                // 骨折：颈部(0)、肋骨(1) 清零直接长好；其他只补掉 75% 剩余愈合时间。
                // 用倒计时而不是 MendBone()，这样每台机器上的 Limb.Update 自己会收尾。
                if (limb.broken)
                {
                    float target = (i == 0 || i == 1) ? 0f : limb.boneHealTimer * 0.25f;
                    SetL(limb, "boneHealTimer", target);
                }
            }

            // ---------- 心情 / 饥饿 / 口渴：只往好里调 ----------
            ApplyMoodFloor(body);
            ApplyHungerFloor(body);
            ApplyThirstFloor(body);

            Plugin.Log?.LogInfo($"[图腾] 结算完成：字段写入成功 {_okFields} 项，失败 {_failFields} 项。");
        }

        // ------------------------------------------------------------------
        // 字段写入：优先走 CUCoreLib 的网络通道
        // ------------------------------------------------------------------

        private static readonly System.Collections.Generic.Dictionary<string, FieldInfo> BodyFields =
            new System.Collections.Generic.Dictionary<string, FieldInfo>();

        private static readonly System.Collections.Generic.Dictionary<string, FieldInfo> LimbFields =
            new System.Collections.Generic.Dictionary<string, FieldInfo>();

        private static FieldInfo ResolveField(System.Collections.Generic.Dictionary<string, FieldInfo> cache, Type type, string field)
        {
            FieldInfo info;
            if (cache.TryGetValue(field, out info))
            {
                return info;
            }

            info = type.GetField(field, BindingFlags.Instance | BindingFlags.Public);
            cache[field] = info;
            return info;
        }

        /// <summary>
        /// 写一个 Body 的 float 字段。
        /// 先走 CUCoreLib 的网络通道（客户端会发给房主执行），
        /// 然后本地也写一份：客户端要等房主下一次快照才能看到变化，先让自己这边立刻生效。
        /// 两边写的是同一个绝对值，重复写不会叠加。
        /// </summary>
        private static void SetB(Body body, string field, float value)
        {
            try
            {
                if (MultiplayerApi.ApplyAbsolute(body, field, value))
                {
                    _okFields++;
                }
                else
                {
                    _failFields++;
                    if (NetworkActive())
                    {
                        Plugin.Log?.LogWarning($"[图腾] 字段 {field} 网络写入失败，仅本地生效。");
                    }
                }
            }
            catch (Exception ex)
            {
                _failFields++;
                Plugin.Log?.LogWarning($"[图腾] 字段 {field} 网络写入异常：{ex.Message}");
            }

            FieldInfo info = ResolveField(BodyFields, typeof(Body), field);
            if (info != null && info.FieldType == typeof(float))
            {
                info.SetValue(body, value);
            }
        }

        private static void SetBB(Body body, string field, bool value)
        {
            try
            {
                if (MultiplayerApi.ApplyAbsolute(body, field, value))
                {
                    _okFields++;
                }
                else
                {
                    _failFields++;
                    if (NetworkActive())
                    {
                        Plugin.Log?.LogWarning($"[图腾] 字段 {field} 网络写入失败，仅本地生效。");
                    }
                }
            }
            catch (Exception ex)
            {
                _failFields++;
                Plugin.Log?.LogWarning($"[图腾] 字段 {field} 网络写入异常：{ex.Message}");
            }

            FieldInfo info = ResolveField(BodyFields, typeof(Body), field);
            if (info != null && info.FieldType == typeof(bool))
            {
                info.SetValue(body, value);
            }
        }

        private static void SetL(Limb limb, string field, float value)
        {
            try
            {
                if (MultiplayerApi.ApplyAbsolute(limb, field, value))
                {
                    _okFields++;
                }
                else
                {
                    _failFields++;
                    if (NetworkActive())
                    {
                        Plugin.Log?.LogWarning($"[图腾] 肢体字段 {field} 网络写入失败，仅本地生效。");
                    }
                }
            }
            catch (Exception ex)
            {
                _failFields++;
                Plugin.Log?.LogWarning($"[图腾] 肢体字段 {field} 网络写入异常：{ex.Message}");
            }

            FieldInfo info = ResolveField(LimbFields, typeof(Limb), field);
            if (info != null && info.FieldType == typeof(float))
            {
                info.SetValue(limb, value);
            }
        }

        /// <summary>
        /// 心情：大于 -30（已经不算"万念俱灰"）就一个字都不动；
        /// 低于 -30 才降到"情绪低落"（-30 ~ -10，取 -20）。
        /// 其余惩罚项刚被清零，totalHappiness ≈ happiness，所以直接写 -20。
        /// </summary>
        private static void ApplyMoodFloor(Body body)
        {
            if (body.totalHappiness >= -30f)
            {
                return;
            }

            SetB(body, "happiness", -20f);
        }

        /// <summary>
        /// 饥饿：只有"极度饥饿"（≤17.5×心情系数）才降到"有点饿"（79×系数）。
        /// 其余档位一律不碰。
        /// </summary>
        private static void ApplyHungerFloor(Body body)
        {
            float mult = Mathf.Clamp01(1f + body.happiness * 0.005f);
            if (body.hunger > 17.5f * mult)
            {
                return;
            }

            float target = 79f * mult;
            SetB(body, "hunger", target);
            Plugin.Log?.LogInfo($"[图腾] 饥饿 {body.hunger:F1} → {target:F1}（系数 {mult:F2}）");
        }

        /// <summary>
        /// 口渴：只有"极度口渴"（≤20）才降到"有点渴"（取 74）；水中毒（>100）也拉回 74。
        /// </summary>
        private static void ApplyThirstFloor(Body body)
        {
            bool extreme = body.thirst <= 20f;
            bool overhydrated = body.thirst > 100f;

            if (!extreme && !overhydrated)
            {
                return;
            }

            SetB(body, "thirst", 74f);
            Plugin.Log?.LogInfo($"[图腾] 口渴 {body.thirst:F1} → 74.0");
        }
    }
}
