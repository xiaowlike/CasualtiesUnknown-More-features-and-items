using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 「洗澡」：把背包里的液体容器拖到右上角按钮上松手，
    /// 角色把那只手举过头顶、横过瓶子往自己身上倒，边倒边变干净。
    ///
    /// 规则（按需求）：
    ///   · 拖拽液体容器时右上角才出现按钮
    ///   · 松手先看左右手有没有空槽：有 → 放进那只手；没有 → 提示"手中没有空位"
    ///   · 倾倒速度 5 ml/s，身体肮脏度每秒 -5%
    ///   · 走一下就停（有移动速度就中断）
    /// </summary>
    internal static class BathFeature
    {
        internal const string ButtonName = "UCBathButton";

        /// <summary>每秒倒出的液体量（游戏里液体单位就是毫升）。</summary>
        internal const float DrainPerSecond = 5f;

        /// <summary>每秒减少的肮脏度（0~100）。</summary>
        internal const float CleanPerSecond = 5f;

        /// <summary>
        /// 每倒出 1 毫升，身上增加多少潮湿（0~100）。
        /// 1.5 → 约 67ml 湿透，500ml 一瓶直接拉满（上限 100）。
        /// wetness 是 float 且游戏里没有任何取整，所以小数不会丢。
        /// </summary>
        internal const float WetnessPerMl = 1.5f;

        /// <summary>
        /// 干净液体：洗澡时降低脏污（数值 = 每秒降多少）。
        /// 不在表里的液体一律当作"没效果"。
        /// </summary>
        private static readonly Dictionary<string, float> CleanRates =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                { "soap", 9f },
                { "disinfectant", 7f },
                { "alcohol", 6f },
                { "bleach", 6f },
                { "water", 5f },
                { "groundwater", 5f },
                { "radwater", 5f },   // 能洗干净，但带辐射
                { "carbonatedwater", 5f },
                { "saline", 4f },
                { "ringersolution", 4f },
                { "lrdserum", 4f },
                { "reliefcream", 3f },
                { "antivenom", 3f },
                { "antiserum", 3f },
            };

        /// <summary>
        /// 脏液体：洗澡反而更脏（数值 = 每秒增加多少）。
        /// 饮料、药剂这类粘稠液体都归到这里。
        /// </summary>
        private static readonly Dictionary<string, float> DirtRates =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                // 泥浆、血、油这类
                { "redsludge", 8f },
                { "alienblood", 7f },
                { "blood", 6f },
                { "redblood", 6f },
                { "oil", 6f },
                { "mold", 6f },
                { "urine", 6f },
                { "sap", 5f },
                { "dirtywater", 5f },
                { "fat", 5f },
                { "mercury", 5f },
                { "lumalgae", 4f },
                { "producejuice", 4f },


                // 辐射水已经挪到"洗干净"表了，但辐射照旧（见 RadiationPerMl）

                // 粘稠食物 / 饮料
                { "oliveoil", 4.5f },
                { "ketchup", 4f },
                { "hotsauce", 4f },
                { "chocolatemilk", 3.5f },
                { "icecream", 3.5f },
                { "milk", 3f },
                { "yogurt", 3f },
                { "cereal", 3f },
                { "soup", 3f },
                { "coffee", 3f },
                { "icetea", 3f },
                { "lemonade", 3f },
                { "soda", 3f },
                { "sportsdrink", 3f },
                { "energydrink", 3f },
                { "applejuice", 3f },
                { "orangejuice", 3f },
                { "refinedjuice", 3f },
                { "powderedmilk", 2.5f },

                // 药剂：粘、有残留
                { "woundglue", 5f },
                { "biochem", 5f },
                { "chloroform", 4.5f },
                { "morphine", 4f },
                { "opium", 4f },
                { "heroin", 4f },
                { "fentanyl", 4f },
                { "mindwipe", 4f },
                { "procoagulant", 4f },
                { "painkillers", 3.5f },
                { "keratinbooster", 3.5f },
                { "epinephrine", 3.5f },
                { "localanesthetic", 3.5f },
                { "naloxone", 3f },
                { "naltrexone", 3f },
                { "ceftriaxone", 3f },
                { "antidepressants", 3f },
                { "sleepingpills", 3f },
                { "braingrow", 3f },
                { "antirad", 3f },
                { "oxyline", 3f },
                { "sodiumnitroprusside", 3f },
                { "vasopressin", 3f },
                { "amiodarone", 3f },
                { "streptokinase", 3f },
            };

        /// <summary>
        /// 除了变脏，还会往身体里加辐射病（每毫升加多少点，0~100）。
        /// </summary>
        private static readonly Dictionary<string, float> RadiationPerMl =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                { "radwater", 0.1f },
            };

        /// <summary>某种液体每毫升加多少辐射病（0 = 不加）。</summary>
        internal static float RadiationPerMlFor(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId))
            {
                return 0f;
            }

            float rate;
            return RadiationPerMl.TryGetValue(liquidId, out rate) ? rate : 0f;
        }

        /// <summary>
        /// 洗澡时的消毒效率：**每倒出 1 毫升**给每个肢体加多少秒。
        ///
        /// 和原版医疗面板的区别：
        ///   · 医疗面板是 SetDisinfect(值) → 内部取 Max，重复涂只刷新不叠加
        ///   · 洗澡是 SetDisinfect(当前 + 增量) → 会累加，所以要有上限
        /// </summary>
        private static readonly Dictionary<string, float> DisinfectPerMl =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                { "reliefcream", 3f },
                { "disinfectant", 2f },
                { "bleach", 0.5f },
                { "alcohol", 0.5f },
                { "lrdserum", 3f },
                { "antiserum", 3f },
                { "antibiotics", 1.5f },
                { "antivenom", 0.2f },
                { "soap", 0.4f },
            };

        /// <summary>
        /// 洗澡能堆到的消毒上限（秒）。原版没有上限，靠"取最大值"间接限制；
        /// 洗澡是累加式，必须自己设一个，否则可以无限堆。
        /// 400 秒 = 6 分 40 秒，正好是原版漂白剂单次涂抹的上限，
        /// 超过这个数就比原版所有手段都强太多了。
        /// </summary>
        internal const float MaxDisinfectSeconds = 400f;

        /// <summary>每毫升能加多少秒消毒时间（0 = 不消毒）。</summary>
        internal static float DisinfectPerMlFor(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId))
            {
                return 0f;
            }

            float rate;
            return DisinfectPerMl.TryGetValue(liquidId, out rate) ? rate : 0f;
        }

        /// <summary>
        /// 某种液体洗澡时对脏污的影响：正数 = 变干净，负数 = 变脏，0 = 没变化。
        /// </summary>
        internal static void AddLiquidRate(string liquidId, float rate)
        {
            if (string.IsNullOrWhiteSpace(liquidId) || float.IsNaN(rate) || float.IsInfinity(rate)) return;
            CleanRates[liquidId] = rate;
        }

        internal static float CleanRateFor(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId))
            {
                return 0f;
            }

            float rate;
            if (CleanRates.TryGetValue(liquidId, out rate))
            {
                return rate;
            }

            if (DirtRates.TryGetValue(liquidId, out rate))
            {
                return -rate;
            }

            return 0f;
        }

        /// <summary>容器里占大头的液体（混合时按量最多的那种算）。</summary>
        internal static string DominantLiquid(WaterContainerItem wc)
        {
            if (wc == null || wc.stack == null || wc.stack.Count == 0)
            {
                return null;
            }

            string best = null;
            float max = 0f;
            for (int i = 0; i < wc.stack.Count; i++)
            {
                var s = wc.stack[i];
                if (s != null && s.amount > max)
                {
                    max = s.amount;
                    best = s.liquidId;
                }
            }

            return best;
        }

        private static GameObject button;
        private static TextMeshProUGUI labelText;
        private static RectTransform labelRect;
        private static bool pointerOver;
        private static bool fontFixed;
        private static bool installed;

        internal static void EnsureInstalled()
        {
            if (installed)
            {
                return;
            }

            installed = true;

            try
            {
                Plugin.Log?.LogInfo("[洗澡] 功能已注册（按钮在进入游戏后挂到 HUD）。");

                // 备用手动入口：手里已经拿着液体容器时直接开洗，不依赖拖拽按钮
                CUCoreLib.Registries.ConsoleCommandRegistry.Register(
                    "bath", "用手里拿着的液体容器直接洗澡（不需要拖拽按钮）。", delegate
                    {
                        var cam = PlayerCamera.main;
                        var body = cam != null ? cam.body : null;
                        if (body == null || body.slots == null)
                        {
                            return;
                        }

                        int slot = -1;
                        Item held = null;
                        for (int i = 0; i < body.slots.Length; i++)
                        {
                            var sl = body.slots[i];
                            if (sl == null || !sl.isHand)
                            {
                                continue;
                            }

                            var it = body.GetItem(i);
                            if (it != null && CanBath(it))
                            {
                                slot = i;
                                held = it;
                                break;
                            }
                        }

                        if (held == null)
                        {
                            cam.DoAlert("手上没有装液体的容器");
                            return;
                        }

                        BathPourDriver.EnsureInstalled();
                        BathPourDriver.BeginManual(body, held, slot);
                    });
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[洗澡] 界面创建失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 不再自建 Canvas —— 独立 Canvas 在这个游戏里没渲染出来（实测按钮不显示）。
        /// 改成挂到游戏自己的 HUD Canvas 下（和拖拽时跟着鼠标的那个图标同一个父节点），
        /// 这样层级、缩放、渲染顺序全部继承游戏的，一定能显示。
        /// </summary>
        private static void EnsureButton()
        {
            if (button != null)
            {
                return;
            }

            var cam = PlayerCamera.main;
            if (cam == null || cam.dragImage == null)
            {
                return;
            }

            Transform parent = cam.dragImage.transform.parent;
            if (parent == null)
            {
                return;
            }

            button = new GameObject(ButtonName, typeof(RectTransform), typeof(Button));
            button.transform.SetParent(parent, false);
            button.transform.SetAsLastSibling();

            var rt = button.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -18f);
            rt.sizeDelta = new Vector2(112f, 44f);
            rt.localScale = Vector3.one;

            // 统一像素边框（外角挖 4×4，内角补 4×4）
            var fill = PixelFrame.Build(button.transform, rt.sizeDelta.x, rt.sizeDelta.y);

            var label = new GameObject("Label", typeof(RectTransform));
            label.transform.SetParent(button.transform, false);
            var labelRt = label.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = Vector2.zero;
            labelRt.offsetMax = Vector2.zero;
            labelRt.pivot = new Vector2(0.5f, 0.5f);
            labelRect = labelRt;

            var text = label.AddComponent<TextMeshProUGUI>();
            labelText = text;
            text.text = "洗澡";
            text.fontSize = 22f;
            text.color = Color.white;
            text.alignment = TextAlignmentOptions.Center;
            text.raycastTarget = false;

            TryFixFont();

            button.SetActive(false);

            var canvasAbove = parent.GetComponentInParent<Canvas>();
            Plugin.Log?.LogInfo(
                "[洗澡] 按钮已挂到 " + parent.name +
                "，父级激活=" + parent.gameObject.activeInHierarchy +
                "，所属 Canvas=" + (canvasAbove != null ? canvasAbove.name : "无"));
        }

        private static TMP_Text FindSampleText()
        {
            try
            {
                var cam = PlayerCamera.main;
                if (cam == null)
                {
                    return null;
                }

                if (cam.woundView != null)
                {
                    var t = cam.woundView.GetComponentInChildren<TMP_Text>(true);
                    if (t != null)
                    {
                        return t;
                    }
                }

                return cam.GetComponentInChildren<TMP_Text>(true);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>拖拽中的物品能不能用来洗澡：得是液体容器且有液体。</summary>
        internal static bool CanBath(Item item)
        {
            if (item == null)
            {
                return false;
            }

            if (!item.TryGetComponent<WaterContainerItem>(out var wc) || wc == null)
            {
                return false;
            }

            return wc.CurrentTotal > 0.5f;
        }

        /// <summary>把游戏自己 UI 的字体借过来，保证「洗澡」两个字能显示。</summary>
        private static void TryFixFont()
        {
            if (fontFixed || labelText == null)
            {
                return;
            }

            var sample = FindSampleText();
            if (sample == null || sample.font == null)
            {
                return;
            }

            labelText.font = sample.font;
            fontFixed = true;
        }

        private static float nextDiag;

        internal static void UpdateVisibility()
        {
            if (button == null)
            {
                EnsureButton();
            }

            if (button == null)
            {
                return;
            }

            TryFixFont();

            // 诊断：拖拽时每秒打一行，看清到底卡在哪一步
            if (Time.unscaledTime >= nextDiag)
            {
                nextDiag = Time.unscaledTime + 1f;
                try
                {
                    var c = PlayerCamera.main;
                    var d = c != null ? c.dragItem : null;
                    if (d != null)
                    {
                        bool hasWc = d.TryGetComponent<WaterContainerItem>(out var w);
                        Plugin.Log?.LogInfo(
                            $"[洗澡] 拖拽中：{d.id}，液体组件={hasWc}，液体量={(hasWc ? w.CurrentTotal : 0f):F0}");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning("[洗澡] 诊断失败：" + ex.Message);
                }
            }

            bool show = false;
            try
            {
                var cam = PlayerCamera.main;
                show = cam != null && cam.dragItem != null && CanBath(cam.dragItem);
            }
            catch
            {
                show = false;
            }

            if (button.activeSelf != show)
            {
                button.SetActive(show);
                Plugin.Log?.LogInfo($"[洗澡] 按钮{(show ? "显示" : "隐藏")}");
            }

            if (!show)
            {
                pointerOver = false;
            }
            else
            {
                pointerOver = IsPointerOver();
            }

            // 拖到按钮上时字微微缩小，表示"松手就能用"
            if (labelRect != null)
            {
                float target = pointerOver ? 0.82f : 1f;
                var sc = labelRect.localScale;
                float next = Mathf.Lerp(sc.x, target, Time.unscaledDeltaTime * 12f);
                labelRect.localScale = new Vector3(next, next, 1f);
            }
        }

        /// <summary>鼠标当前是不是停在这个按钮上。</summary>
        private static bool IsPointerOver()
        {
            try
            {
                if (EventSystem.current == null || button == null)
                {
                    return false;
                }

                var data = new PointerEventData(EventSystem.current) { position = Input.mousePosition };
                var results = new List<RaycastResult>();
                EventSystem.current.RaycastAll(data, results);

                for (int i = 0; i < results.Count; i++)
                {
                    if (results[i].gameObject == button)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 取不到就当没悬停
            }

            return false;
        }

        /// <summary>
        /// 射线打到的是按钮的子物体（Fill 那块），所以要往上找父级，
        /// 不能只比较当前对象的名字。
        /// </summary>
        internal static bool IsButton(GameObject go)
        {
            if (go == null)
            {
                return false;
            }

            var t = go.transform;
            while (t != null)
            {
                if (t.name == ButtonName)
                {
                    return true;
                }

                t = t.parent;
            }

            return false;
        }
    }

    /// <summary>拖拽松手时先看有没有落在「洗澡」按钮上。</summary>
    [HarmonyPatch(typeof(PlayerCamera), "TryPerformUIActions")]
    internal static class BathDropPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerCamera __instance, List<RaycastResult> uiCasts, ref bool __result)
        {
            if (__instance == null || uiCasts == null)
            {
                return true;
            }

            for (int i = 0; i < uiCasts.Count; i++)
            {
                if (!BathFeature.IsButton(uiCasts[i].gameObject))
                {
                    continue;
                }

                BathPourDriver.TryStart(__instance);
                __result = true;
                return false;
            }

            return true;
        }
    }

    /// <summary>把容器放进空手 → 举手过头 → 横过来倒。</summary>
    [DefaultExecutionOrder(10000)]
    internal sealed class BathPourDriver : MonoBehaviour
    {
        private static BathPourDriver instance;

        private Body body;
        private Item item;
        private WaterContainerItem wc;
        private int handSlot = -1;
        private string liquidId;
        private float pendingSeconds;
        private float nextReport;
        private float waitForItemId;
        private readonly Dictionary<(Body Actor, int Slot), BathArmPose> poses = new();
        private readonly List<(Body Actor, int Slot)> endedPoses = new();

        internal static void EnsureInstalled()
        {
            if (instance != null)
            {
                return;
            }

            var host = Plugin.Instance;
            if (host == null)
            {
                return;
            }

            instance = host.gameObject.AddComponent<BathPourDriver>();
            host.gameObject.AddComponent<BathPoseRestore>();
            Plugin.Log?.LogInfo("[洗澡] 驱动已安装（按钮显隐由它每帧刷新）。");
        }

        internal static void BeginManual(Body body, Item item, int slot)
        {
            if (instance == null || body == null || item == null)
            {
                return;
            }

            if (!item.TryGetComponent<WaterContainerItem>(out var wc) || wc == null)
            {
                return;
            }

            instance.Begin(body, item, wc, slot);
        }

        internal static void TryStart(PlayerCamera cam)
        {
            EnsureInstalled();

            var body = cam != null ? cam.body : null;
            var item = cam != null ? cam.dragItem : null;

            if (body == null || item == null || instance == null)
            {
                return;
            }

            if (!item.TryGetComponent<WaterContainerItem>(out var wc) || wc == null || wc.CurrentTotal <= 0.5f)
            {
                return;
            }

            int handSlots = 0;
            if (body.slots != null)
            {
                for (int i = 0; i < body.slots.Length; i++)
                {
                    if (body.slots[i] != null && body.slots[i].isHand)
                    {
                        handSlots++;
                    }
                }
            }

            // 1) 已经在某只手上 → 直接用那只手
            int slot = FindHoldingSlot(body, item);

            if (slot < 0)
            {
                // 2) 不在手上（在背包、或者上/中/下背部这些槽位里）→ 先找个空手
                int free = FindFreeHand(body);
                if (free < 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[洗澡] 找不到空手：手槽数={handSlots}，handSlot={body.handSlot}");
                    cam.DoAlert("手中没有空位");
                    return;
                }

                // 放在背部槽位时，PickUpItem 要求物品当前不在任何槽位里，
                // 所以必须先放下来，再拿进手（否则会静默失败，表现为"没反应"）
                bool inSlot = body.HoldingItem(item);
                if (inSlot)
                {
                    body.DropItem(item);
                }

                body.PickUpItem(item, free, true);
                slot = free;

                Plugin.Log?.LogInfo(
                    $"[洗澡] 从{(inSlot ? "槽位" : "容器")}拿到手：手槽数={handSlots}，目标槽={free}");
            }

            bool ok = body.GetItem(slot) == item;
            if (!ok)
            {
                Plugin.Log?.LogInfo($"[洗澡] 放入失败：目标槽={slot}");
                cam.DoAlert("手中没有空位");
                return;
            }

            instance.Begin(body, item, wc, slot);
        }

        private static int FindFreeHand(Body body)
        {
            if (body == null || body.slots == null)
            {
                return -1;
            }

            int fallback = -1;
            for (int i = 0; i < body.slots.Length; i++)
            {
                var slot = body.slots[i];
                if (slot == null || !slot.isHand)
                {
                    continue;
                }

                if (body.GetItem(i) == null)
                {
                    if (slot.isMainHand)
                    {
                        return i;
                    }

                    if (fallback < 0)
                    {
                        fallback = i;
                    }
                }
            }

            return fallback;
        }

        /// <summary>这件东西现在在哪只手上（没有就 -1）。</summary>
        private static int FindHoldingSlot(Body body, Item item)
        {
            if (body == null || body.slots == null || item == null)
            {
                return -1;
            }

            for (int i = 0; i < body.slots.Length; i++)
            {
                if (body.slots[i] != null && body.slots[i].isHand && body.GetItem(i) == item)
                {
                    return i;
                }
            }

            return -1;
        }

        private void Begin(Body target, Item targetItem, WaterContainerItem container, int slot)
        {
            if (target.slots == null || slot < 0 || slot >= target.slots.Length ||
                target.slots[slot]?.isHand != true || target.GetItem(slot) != targetItem)
            {
                return;
            }

            if (body != null)
            {
                Stop("切换容器");
            }

            body = target;
            item = targetItem;
            wc = container;
            handSlot = slot;
            RaisePose(target, slot, float.PositiveInfinity);
            liquidId = BathFeature.DominantLiquid(wc);
            pendingSeconds = 0f;
            nextReport = Time.unscaledTime;
            waitForItemId = Time.unscaledTime + 2f;

            Plugin.Log?.LogInfo($"[洗澡] 开始：槽位 {slot}，液体 {liquidId} {wc.CurrentTotal:F0}ml。");
        }

        private void Stop(string reason)
        {
            if (body != null)
            {
                Report(active: false);
                LowerPose(body, handSlot);
                Plugin.Log?.LogInfo($"[洗澡] 结束：{reason}（脏污 {body.dirtyness:F0}）");
            }

            body = null;
            item = null;
            wc = null;
            handSlot = -1;
            pendingSeconds = 0f;
        }

        private bool Report(bool active)
        {
            if (NetSync.IsClient)
            {
                if (!NetSync.TryGetItemId(item, out ushort id) && active)
                {
                    return false;
                }

                if (!NetSync.ReportBath(handSlot, id, pendingSeconds, active))
                {
                    return false;
                }
            }
            else
            {
                NetSync.SetBathPose(body, handSlot, active);
            }

            pendingSeconds = 0f;
            return true;
        }

        private void Update()
        {
            BathFeature.UpdateVisibility();

            if (body == null || item == null || wc == null)
            {
                if (handSlot >= 0)
                {
                    Stop("角色或容器已离开场景");
                }
                return;
            }

            if (!body.conscious || body.slots == null || handSlot >= body.slots.Length || body.GetItem(handSlot) != item)
            {
                Stop("容器已离手或角色失去意识");
                return;
            }
            if (body.rb != null && body.rb.velocity.magnitude > 0.6f)
            {
                Stop("角色移动了");
                return;
            }
            if (wc.CurrentTotal <= 0.01f)
            {
                Stop("液体倒完了");
                return;
            }

            body.idleTime = 0f;
            float dt = Time.deltaTime;
            if (NetSync.IsClient)
            {
                pendingSeconds = Mathf.Min(1f, pendingSeconds + dt);
            }
            else
            {
                ApplyPour(body, wc, liquidId, dt);
            }

            if (Time.unscaledTime >= nextReport)
            {
                if (Report(active: true))
                {
                    nextReport = Time.unscaledTime + 0.5f;
                }
                else if (Time.unscaledTime >= waitForItemId)
                {
                    if (PlayerCamera.main != null)
                    {
                        PlayerCamera.main.DoAlert("洗澡容器尚未同步");
                    }
                    Stop("容器或联机通道未同步");
                }
                else
                {
                    nextReport = Time.unscaledTime + 0.1f;
                }
            }
        }

        internal static void ApplyPour(Body target, WaterContainerItem container, string liquid, float seconds)
        {
            var amounts = container.CalculateDrain(BathFeature.DrainPerSecond * seconds);
            if (amounts == null || amounts.Count == 0)
            {
                return;
            }

            float drained = 0f;
            for (int i = 0; i < amounts.Count; i++)
            {
                drained += amounts[i];
            }
            if (drained <= 0f)
            {
                return;
            }

            container.Drain(amounts);
            float pourSeconds = Mathf.Min(seconds, drained / BathFeature.DrainPerSecond);
            target.dirtyness = Mathf.Clamp(target.dirtyness - BathFeature.CleanRateFor(liquid) * pourSeconds, 0f, 100f);
            target.wetness = Mathf.Clamp(target.wetness + BathFeature.WetnessPerMl * drained, 0f, 100f);
            target.idleTime = 0f;

            float radiation = BathFeature.RadiationPerMlFor(liquid) * drained;
            if (radiation > 0f)
            {
                target.radiationSickness = Mathf.Clamp(target.radiationSickness + radiation, 0f, 100f);
            }

            float disinfect = BathFeature.DisinfectPerMlFor(liquid) * drained;
            if (disinfect <= 0f || target.limbs == null)
            {
                return;
            }
            foreach (var limb in target.limbs)
            {
                if (limb != null && !limb.dismembered)
                {
                    limb.SetDisinfect(Mathf.Min(limb.disinfectionTime + disinfect, BathFeature.MaxDisinfectSeconds));
                }
            }
        }

        internal static void SetRemotePose(Body target, int slot, bool active)
        {
            var cam = PlayerCamera.main;
            if (instance == null || target == null || (cam != null && cam.body == target))
            {
                return;
            }

            if (active)
            {
                instance.RaisePose(target, slot, Time.unscaledTime + 1.25f);
            }
            else
            {
                instance.LowerPose(target, slot);
            }
        }

        private void RaisePose(Body actor, int slot, float expiresAt)
        {
            if (!poses.TryGetValue((actor, slot), out var pose))
            {
                foreach (var entry in poses)
                {
                    if (entry.Key.Actor == actor)
                    {
                        entry.Value.Lower();
                    }
                }
                pose = new BathArmPose(slot);
                poses.Add((actor, slot), pose);

                if (!float.IsPositiveInfinity(expiresAt) && Plugin.Verbose?.Value == true)
                {
                    Plugin.Log?.LogInfo($"[洗澡] 已收到远端举瓶姿势：手槽 {slot}。");
                }
            }
            pose.Raise(expiresAt);
        }

        private void LowerPose(Body actor, int slot)
        {
            if (poses.TryGetValue((actor, slot), out var pose))
            {
                pose.Lower();
            }
        }

        private void LateUpdate()
        {
            foreach (var entry in poses)
            {
                Body actor = entry.Key.Actor;
                if (actor != null && actor.conscious)
                {
                    entry.Value.Apply(actor, Time.deltaTime);
                    if (!entry.Value.Finished)
                    {
                        continue;
                    }
                }
                entry.Value.Restore();
                endedPoses.Add(entry.Key);
            }
            foreach (var key in endedPoses)
            {
                poses.Remove(key);
            }
            endedPoses.Clear();
        }

        private void OnDisable()
        {
            Stop("洗澡驱动关闭");
            foreach (var pose in poses.Values)
            {
                pose.Restore();
            }
            poses.Clear();
        }

        internal static void RestoreDrawnPoses()
        {
            if (instance == null)
            {
                return;
            }

            foreach (var pose in instance.poses.Values)
            {
                pose.Restore();
            }
        }

        internal static bool HasArmPose(Body body, int slot) =>
            instance != null && instance.poses.ContainsKey((body, slot));
    }
}
