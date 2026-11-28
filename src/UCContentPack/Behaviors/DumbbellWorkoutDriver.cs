using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 哑铃锻炼的运行时驱动。挂在插件自己的 GameObject 上（常驻，不随场景销毁）。
    ///
    /// 数值（对齐原版 Body.DoWorkout）：
    ///   俯卧撑  力量 +0.50/秒   体力 -1.20/秒
    ///   深蹲    韧性 +0.40/秒   体力 -0.90/秒
    ///   举哑铃  力量 +1.00/秒   体力 -2.40/秒   心情 -0.025/秒   （力量与体力都是俯卧撑的两倍）
    ///   深蹲+举哑铃：体力 -3.75/秒，韧性 +0.40，力量 +1.00，心情 -0.025
    ///
    /// 联机：体力/经验/心情由房主统一算再同步，所以这里对"所有正在举哑铃的身体"结算，
    /// 而不是只算自己那具，否则自己看到的数值每 0.9 秒会被房主的值覆盖回去。
    /// </summary>
    internal sealed class DumbbellWorkoutDriver : MonoBehaviour
    {
        internal const int TypeStandalone = 3;
        internal const int TypeCombo = 4;

        // ---- 原版基准值 ----
        private const float PushupStrPerSecond = 0.5f;
        private const float PushupStaminaPerSecond = 1.2f;
        private const float SquatResPerSecond = 0.4f;
        private const float SquatStaminaPerSecond = 0.9f;
        private const float SquatExtraStaminaMultiplier = 1.5f;

        private static readonly float DumbbellStrPerSecond = PushupStrPerSecond * 2f;
        private static readonly float DumbbellStaminaPerSecond = PushupStaminaPerSecond * 2f;
        private static readonly float StandaloneStaminaPerSecond = DumbbellStaminaPerSecond;
        private static readonly float ComboStaminaPerSecond =
            SquatStaminaPerSecond * SquatExtraStaminaMultiplier + DumbbellStaminaPerSecond;

        /// <summary>心情消耗：每秒 -0.1</summary>
        private const float HappinessPerSecond = -0.1f;

        // ---- 一次动作的节奏（秒）----
        private const float PhaseRise = 1.50f;    // 慢慢举上去
        private const float PhaseHold = 1.50f;    // 举到顶先稳住
        private const float PhaseTremble = 1.80f; // 然后开始抖（18 个来回）
        private const float PhaseDrop = 0.18f;    // 快速放下
        private const float PhaseRest = 2.00f;    // 放下后歇两秒
        private const float TrembleCycles = 18f;
        private static readonly float RepDuration =
            PhaseRise + PhaseTremble + PhaseHold + PhaseDrop + PhaseRest;

        /// <summary>肘关节在"前臂中心→上臂中心"方向上的位置比例（实测自贴图重叠区）</summary>
        private const float ElbowRatio = 0.55f;

        private const float ExertMinInterval = 4f;
        private const float ExertMaxInterval = 6f;

        private static DumbbellWorkoutDriver _instance;

        private int _localType = -1;
        private float _repTime;
        private float _squatTime;
        private bool _armsDriving;
        private bool _bonesResolved;
        private Animator _bonesFor;
        private Transform _upF;
        private Transform _downF;
        private Transform _handF;
        private Transform _upB;
        private Transform _downB;
        private Transform _handB;
        private float _nextExert;
        private float _moodAccum;
        private int _exertCount;
        private readonly List<Body> _stale = new List<Body>();

        /// <summary>远端身体的手臂骨骼缓存（身体 → UpF/DownF/HandF/UpB/DownB/HandB）。</summary>
        private readonly Dictionary<Body, Transform[]> _remoteBones = new Dictionary<Body, Transform[]>();

        private readonly List<Body> _staleBodies = new List<Body>();

        private Button _row;
        private TextMeshProUGUI _label;
        private Color _labelColor = Color.white;
        private float _nextRefresh;
        private bool _layoutLogged;

        private static string LabelText => Text("举哑铃", "Dumbbell Curls");

        internal static void EnsureInstalled()
        {
            if (_instance != null)
            {
                return;
            }

            var host = Plugin.Instance;
            if (host == null)
            {
                Plugin.Log?.LogWarning("[哑铃] 插件实例还没就绪，锻炼驱动未能安装。");
                return;
            }

            _instance = host.gameObject.AddComponent<DumbbellWorkoutDriver>();
            Plugin.Log?.LogInfo("[哑铃] 锻炼驱动已安装。");
        }

        // ------------------------------------------------------------------
        // 入口
        // ------------------------------------------------------------------

        internal static void TryUse(Body body, Item item)
        {
            if (_instance == null || body == null || item == null || item.id != DumbbellItem.Id)
            {
                return;
            }

            var cam = PlayerCamera.main;
            if (cam == null || cam.body == null || body != cam.body)
            {
                return;
            }

            if (body.exercising)
            {
                if (IsSquatting(body))
                {
                    _instance.StartCoroutine(_instance.SwitchSquatToCombo(body));
                }

                return;
            }

            _instance.TryStart(body, item, TypeStandalone);
        }

        private void TryStart(Body body, Item dumbbell, int type)
        {
            if (body == null || body.exercising)
            {
                return;
            }

            // 先弄起来再做前置检查：CanExerciseNow 会因为"睡着 / 没站着"直接拒绝，
            // 顺序反了就永远走不到起身这一步。
            if (body.conscious)
            {
                EnsureUpright(body);
            }

            if (!CanExerciseNow(body, out string reason))
            {
                if (!string.IsNullOrEmpty(reason) && PlayerCamera.main != null)
                {
                    PlayerCamera.main.DoAlert(reason);
                }

                return;
            }

            if (!EnsureDumbbellInHand(body, dumbbell))
            {
                return;
            }

            body.StartCoroutine(body.DoWorkout((Body.WorkoutType)type));
        }

        private static bool CanExerciseNow(Body body, out string reason)
        {
            reason = null;

            if (!body.conscious)
            {
                return false;
            }

            if (body.sleeping)
            {
                reason = Text("现在没法举哑铃", "Can't lift right now");
                return false;
            }

            if (!body.standing || !body.grounded)
            {
                reason = Text("得先站起来", "Stand up first");
                return false;
            }

            return true;
        }

        /// <summary>
        /// 保证哑铃在主手或副手：两手都空 → 主手；主手有东西 → 副手；
        /// 两手都有东西 → 把副手的东西扔下去，哑铃进副手，并提示一句。
        /// </summary>
        private bool EnsureDumbbellInHand(Body body, Item dumbbell)
        {
            FindHandSlots(body, out int main, out int off);

            if (main < 0)
            {
                return false;
            }

            Item inMain = body.GetItem(main);
            Item inOff = off >= 0 ? body.GetItem(off) : null;

            if (inMain != null && inMain.id == DumbbellItem.Id)
            {
                return true;
            }

            if (inOff != null && inOff.id == DumbbellItem.Id)
            {
                return true;
            }

            int target;
            bool droppedOff = false;

            if (inMain == null)
            {
                target = main;
            }
            else if (off >= 0 && inOff == null)
            {
                target = off;
            }
            else if (off >= 0)
            {
                body.DropItem(off);
                droppedOff = true;
                target = off;
            }
            else
            {
                return false;
            }

            // 哑铃可能被叼在嘴里或放在别的槽，先放下再拿起来
            if (body.HoldingItem(dumbbell))
            {
                body.DropItem(dumbbell);
            }

            body.PickUpItem(dumbbell, target, true);

            if (droppedOff && PlayerCamera.main != null)
            {
                PlayerCamera.main.DoAlert(Text("你的副手正在拿哑铃", "Your off hand is holding the dumbbell"));
            }

            Item placed = body.GetItem(target);
            return placed != null && placed.id == DumbbellItem.Id;
        }

        private static void FindHandSlots(Body body, out int main, out int off)
        {
            main = -1;
            off = -1;

            if (body.slots == null)
            {
                return;
            }

            for (int i = 0; i < body.slots.Length; i++)
            {
                var slot = body.slots[i];
                if (slot == null || !slot.isHand)
                {
                    continue;
                }

                if (slot.isMainHand && main < 0)
                {
                    main = i;
                }
                else if (off < 0)
                {
                    off = i;
                }
            }

            if (main < 0 && body.handSlot >= 0 && body.handSlot < body.slots.Length)
            {
                main = body.handSlot;
            }
        }

        private static bool DumbbellInMainHand(Body body)
        {
            FindHandSlots(body, out int main, out int off);

            if (main < 0)
            {
                return false;
            }

            var item = body.GetItem(main);
            return item != null && item.id == DumbbellItem.Id;
        }

        /// <summary>角色是不是正坐着（闲着 12 秒会自动坐下，坐下时手臂往后撑，硬做动作会错位）</summary>
        private static bool IsSitting(Body body)
        {
            var animator = body != null ? body.bodyAnimator : null;
            if (animator == null)
            {
                return false;
            }

            try
            {
                var clips = animator.GetCurrentAnimatorClipInfo(0);
                if (clips != null && clips.Length > 0 && clips[0].clip != null)
                {
                    return clips[0].clip.name == "ExperimentSit";
                }

                return animator.GetCurrentAnimatorStateInfo(0).IsName("ExperimentSit");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>躺着（NapCoroutine 播的两个躺下动画）。</summary>
        private static bool IsLying(Body body)
        {
            var animator = body != null ? body.bodyAnimator : null;
            if (animator == null)
            {
                return false;
            }

            try
            {
                var clips = animator.GetCurrentAnimatorClipInfo(0);
                if (clips != null && clips.Length > 0 && clips[0].clip != null)
                {
                    string name = clips[0].clip.name;
                    return name == "ExperimentLayDown" || name == "ExperimentLayDownAlt";
                }
            }
            catch
            {
                // 取不到就当没躺
            }

            return false;
        }

        /// <summary>
        /// 把人弄成"能锻炼"的状态：叫醒、站起来、退出坐姿/躺姿。
        /// 闲置 12 秒会自然坐下，再久一点会躺下睡着（NapCoroutine），
        /// 这几种状态 DoWorkout 的入口检查（!standing / attackCooldown）都会直接退出。
        /// </summary>
        private static void EnsureUpright(Body body)
        {
            if (body == null)
            {
                return;
            }

            if (body.sleeping)
            {
                body.sleeping = false;
                if (body.consciousness < 50f)
                {
                    body.consciousness = 100f;
                }

                Plugin.Log?.LogInfo("[哑铃] 把睡着的角色叫醒");
            }

            if (!body.standing)
            {
                try
                {
                    body.Stand(true);
                }
                catch
                {
                    // 站不起来就退回动画层
                }
            }

            if (!body.standing || IsSitting(body) || IsLying(body))
            {
                ForceStand(body);
            }
        }

        private static void ForceStand(Body body)
        {
            try
            {
                if (body.bodyAnimator != null)
                {
                    body.bodyAnimator.Play("Grounded");
                }

                if (body.armsAnimator != null)
                {
                    body.armsAnimator.Play("Grounded");
                }
            }
            catch
            {
                // 播不了就算了
            }
        }

        private static bool HoldsDumbbell(Body body)
        {
            FindHandSlots(body, out int main, out int off);

            if (main >= 0)
            {
                var item = body.GetItem(main);
                if (item != null && item.id == DumbbellItem.Id)
                {
                    return true;
                }
            }

            if (off >= 0)
            {
                var item = body.GetItem(off);
                if (item != null && item.id == DumbbellItem.Id)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 深蹲中途用哑铃：先把原版深蹲停掉，再以"深蹲+举哑铃"重新开始。
        /// 这样联机对端收到的类型是 4，所有人算出来的数值一致。
        /// </summary>
        private IEnumerator SwitchSquatToCombo(Body body)
        {
            Item dumbbell = FindDumbbell(body);
            if (dumbbell == null)
            {
                Plugin.Log?.LogInfo("[哑铃] 切组合：身上没有哑铃，放弃");
                yield break;
            }

            if (!EnsureDumbbellInHand(body, dumbbell))
            {
                Plugin.Log?.LogInfo("[哑铃] 切组合：哑铃放不进手，放弃");
                yield break;
            }

            // 坐着 / 躺着 / 睡着都要先弄起来，否则 DoWorkout 入口会直接 yield break。
            // 之前这里只判了"坐着"（而且只认 ExperimentSit 这一个动画），
            // 所以闲置到躺下之后再切组合就完全没反应。
            EnsureUpright(body);
            yield return null;

            body.attackCooldown = Mathf.Max(body.attackCooldown, Time.deltaTime * 1.1f);

            // 等原版深蹲协程彻底收尾：exercising 归 false，而且 attackCooldown 要归零。
            // DoWorkout 的入口检查里有 `attackCooldown > 0f` 就直接退出，
            // 之前只等 12 帧、不等冷却，很容易静默失败（表现就是"人直接立正"）。
            int waited = 0;
            while (waited < 40 && body != null && (body.exercising || body.attackCooldown > 0f))
            {
                waited++;
                yield return null;
            }

            if (body == null)
            {
                yield break;
            }

            if (body.exercising)
            {
                Plugin.Log?.LogInfo($"[哑铃] 切组合：等了 {waited} 帧深蹲仍未停止，放弃");
                yield break;
            }

            Plugin.Log?.LogInfo(
                $"[哑铃] 切组合：等了 {waited} 帧，cooldown={body.attackCooldown:F3}，" +
                $"站立={body.standing}，发起 DoWorkout(4)");

            body.StartCoroutine(body.DoWorkout((Body.WorkoutType)TypeCombo));
        }

        // ------------------------------------------------------------------
        // 每帧
        // ------------------------------------------------------------------

        private void Update()
        {
            var body = CurrentBody();

            ApplyToAllBodies();
            TickLocal(body);
            RefreshRow(body);
        }

        private void LateUpdate()
        {
            var local = CurrentBody();

            if (_localType >= 0 && local != null)
            {
                if (_localType == TypeCombo)
                {
                    // 深蹲：原版协程已经停了，这里自己把深蹲动作播出来，和举哑铃同时进行
                    _squatTime += Time.deltaTime * 0.9f;
                    if (_squatTime > 1f)
                    {
                        _squatTime -= 1f;
                    }

                    try
                    {
                        if (local.bodyAnimator != null)
                        {
                            local.bodyAnimator.Play("ExperimentSquats", -1, _squatTime);
                        }
                    }
                    catch
                    {
                        // 播不了就算了
                    }
                }
                else
                {
                    // 单独举哑铃：身体压成"按住 S 下蹲"的姿势
                    local.crouchAmount = Mathf.MoveTowards(local.crouchAmount, 1f, Time.deltaTime * 5f);
                }

                // 手臂必须放在 LateUpdate：要盖过动画器本帧算出来的姿势
                AnimateCurl(local);
            }

            // 其他玩家：同样要算，否则对端只能看到一个站着不动的身体。
            // 联机只同步"在锻炼"这个状态，手臂骨骼不同步，所以每台机器各自算一份。
            AnimateRemoteBodies(local);
        }

        /// <summary>对每一具"别人正在举哑铃"的身体播放弯举。</summary>
        private void AnimateRemoteBodies(Body local)
        {
            if (WorkoutTypePatch.DumbbellWorkouts.Count == 0)
            {
                return;
            }

            _staleBodies.Clear();

            foreach (var pair in WorkoutTypePatch.DumbbellWorkouts)
            {
                var body = pair.Key;
                if (body == null)
                {
                    continue;
                }

                if (body == local || !body.exercising)
                {
                    continue;
                }

                AnimateRemoteBody(body, pair.Value);
            }

            // 清理已经销毁的身体，避免字典越长越大
            foreach (var body in _remoteBones.Keys)
            {
                if (body == null)
                {
                    _staleBodies.Add(body);
                }
            }

            for (int i = 0; i < _staleBodies.Count; i++)
            {
                _remoteBones.Remove(_staleBodies[i]);
            }
        }

        /// <summary>
        /// 远端身体的弯举：骨骼各自缓存一份，节奏用 Time.time 推（不需要和本人精确对齐，
        /// 看上去在举就行）。
        /// </summary>
        private void AnimateRemoteBody(Body body, int type)
        {
            var arms = body.armsAnimator;
            if (arms == null)
            {
                return;
            }

            // 姿势也要补上，否则对端看到的是"站着举哑铃"。
            if (type == TypeCombo)
            {
                // 深蹲 + 举哑铃：把深蹲动作播出来
                try
                {
                    if (body.bodyAnimator != null)
                    {
                        body.bodyAnimator.Play("ExperimentSquats", -1, Mathf.Repeat(Time.time * 0.9f, 1f));
                    }
                }
                catch
                {
                    // 播不了就算了
                }
            }
            else
            {
                // 单独举哑铃：压成下蹲姿势
                body.crouchAmount = Mathf.MoveTowards(body.crouchAmount, 1f, Time.deltaTime * 5f);
            }

            Transform[] bones;
            if (!_remoteBones.TryGetValue(body, out bones) || bones == null ||
                bones[0] == null || bones[1] == null)
            {
                Transform root = arms.transform;
                bones = new[]
                {
                    root.Find("UpArmF"), root.Find("DownArmF"), root.Find("HandF"),
                    root.Find("UpArmB"), root.Find("DownArmB"), root.Find("HandB"),
                };
                _remoteBones[body] = bones;
            }

            if (bones[1] == null)
            {
                return;
            }

            float phase = Mathf.Repeat(Time.time, RepDuration);
            float progress = PhaseToProgress(phase);
            float maxAngle = Plugin.CurlAngle != null ? Plugin.CurlAngle.Value : 110f;
            float dir = FacingSign(body, arms);
            float angle = maxAngle * dir * progress;

            bool mainHolds = DumbbellInMainHand(body);
            bool frontIsMain = Plugin.MainHandIsFront == null || Plugin.MainHandIsFront.Value;
            bool useFront = mainHolds == frontIsMain;

            if (useFront)
            {
                RotateChain(bones[0], bones[1], bones[2], angle);
            }
            else
            {
                RotateChain(bones[3], bones[4], bones[5], angle);
            }
        }

        private void ApplyToAllBodies()
        {
            _stale.Clear();

            foreach (var pair in WorkoutTypePatch.DumbbellWorkouts)
            {
                var body = pair.Key;
                if (body == null || !body.exercising)
                {
                    _stale.Add(body);
                    continue;
                }

                // 哑铃必须握在手里；掉出去或收进背包就停。
                // 但远端身体要放宽：联机时对方手里的物品未必已经同步到本机，
                // 按"看不到物品就停"处理会让客户端举哑铃的收益被房主快照冲掉（表现为没生效）。
                if (body == CurrentBody() && !HoldsDumbbell(body))
                {
                    body.attackCooldown = Mathf.Max(body.attackCooldown, Time.deltaTime * 1.1f);
                    continue;
                }

                float dt = Time.deltaTime;
                body.happiness = Mathf.Max(-100f, body.happiness + dt * HappinessPerSecond);

                if (body == CurrentBody())
                {
                    _moodAccum += dt * HappinessPerSecond;
                }

                if (pair.Value == TypeCombo)
                {
                    body.stamina -= dt * ComboStaminaPerSecond;
                    body.skills.AddExp(0, dt * DumbbellStrPerSecond);
                    body.skills.AddExp(1, dt * SquatResPerSecond);
                }
                else
                {
                    body.stamina -= dt * StandaloneStaminaPerSecond;
                    body.skills.AddExp(0, dt * DumbbellStrPerSecond);
                }
            }

            for (int i = 0; i < _stale.Count; i++)
            {
                WorkoutTypePatch.DumbbellWorkouts.Remove(_stale[i]);
            }
        }

        private void TickLocal(Body body)
        {
            int type = -1;
            if (body != null && body.exercising &&
                WorkoutTypePatch.DumbbellWorkouts.TryGetValue(body, out int recorded))
            {
                type = recorded;

                // 本地身体手里没有哑铃就不算在练。
                // 不然会出现"看着在做动作、实际不扣体力不加经验"的幻象：
                // 动画看的是 _localType，结算看的是 HoldsDumbbell，两边条件不一致。
                if (body == CurrentBody() && !HoldsDumbbell(body))
                {
                    type = -1;
                }
            }

            if (type != _localType)
            {
                if (_localType >= 0 && type < 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[哑铃] 本次结束：心情 {_moodAccum:F3}，喘气声 {_exertCount} 次。");
                }

                _localType = type;
                _repTime = 0f;
                _squatTime = 0f;
                _moodAccum = 0f;
                _exertCount = 0;
                _nextExert = Time.time + Random.Range(ExertMinInterval, ExertMaxInterval);

                if (type < 0)
                {
                    StopArms(body);
                }
            }

            if (type < 0 || body == null)
            {
                return;
            }

            // 中途坐下 / 躺下就停，避免手臂和大臂错位
            if (IsSitting(body) || IsLying(body))
            {
                body.attackCooldown = Mathf.Max(body.attackCooldown, Time.deltaTime * 1.1f);
                return;
            }

            _repTime += Time.deltaTime;
            if (_repTime > RepDuration)
            {
                _repTime -= RepDuration;
            }

            // 隔 4~6 秒喘一声（只在自己机器上播，避免别人也听到）
            if (Time.time >= _nextExert)
            {
                _nextExert = Time.time + Random.Range(ExertMinInterval, ExertMaxInterval);
                try
                {
                    _exertCount++;
                    body.TryExertSound(1f, 0.8f);
                }
                catch
                {
                    // 没这个音效就算了
                }
            }
        }

        private void StopArms(Body body)
        {
            if (!_armsDriving)
            {
                return;
            }

            _armsDriving = false;

            if (body == null || body.armsAnimator == null)
            {
                return;
            }

            try
            {
                body.armsAnimator.Play("Grounded");
            }
            catch
            {
                // 动画器不可用就算了
            }
        }

        // ------------------------------------------------------------------
        // 动作
        // ------------------------------------------------------------------

        /// <summary>
        /// 自己做弯举：不借游戏的"挖掘/前伸"动作，而是在当前姿势上把前臂绕肘关节抬起来。
        ///
        /// 骨架实测（Arms 下三块贴图，轴心都在中心）：
        ///   上臂中心 y=-0.502，前臂中心 y=-1.751，手 y=-2.618
        ///   肘关节落在"前臂中心 → 上臂中心"方向约 55% 处（两段贴图的重叠区）
        /// 每帧在动画器算完之后（LateUpdate）把前臂和手绕这个点转一个角度，手就抬起来了。
        /// </summary>
        private void AnimateCurl(Body body)
        {
            var arms = body.armsAnimator;
            if (arms == null)
            {
                return;
            }

            ResolveBones(arms);

            float progress = PhaseToProgress(_repTime);
            float maxAngle = Plugin.CurlAngle != null ? Plugin.CurlAngle.Value : 110f;
            float dir = FacingSign(body, arms);
            float angle = maxAngle * dir * progress;

            if (_downF == null)
            {
                return;
            }

            // 只动拿哑铃的那条手臂，另一条保持自然下垂
            bool mainHolds = DumbbellInMainHand(body);
            bool frontIsMain = Plugin.MainHandIsFront == null || Plugin.MainHandIsFront.Value;
            bool useFront = mainHolds == frontIsMain;

            if (useFront)
            {
                RotateChain(_upF, _downF, _handF, angle);
            }
            else
            {
                RotateChain(_upB, _downB, _handB, angle);
            }

            _armsDriving = true;
        }

        /// <summary>
        /// 角色朝左还是朝右。用实际镜像判断最可靠：
        /// 转身时游戏会把整个身体的横轴缩放取反，手臂作为子物体会跟着变成负数。
        /// </summary>
        private static float FacingSign(Body body, Animator arms)
        {
            // 用**实际镜像**判断朝向：转身时游戏会把整个身体的横轴缩放取反，
            // 手臂作为子物体会跟着变成负数。这是最可靠的信号，
            // 也是当初修"朝左时小臂往右抬"用的办法。
            //
            // 注意：不要改成优先看 body.isRight。isRight 在某些状态下会和
            // 实际镜像不同步（比如刚被放下/传送），一改就会把这个 bug 放回来。
            try
            {
                float sx = arms.transform.lossyScale.x;
                if (sx < -0.001f)
                {
                    return -1f;
                }

                if (sx > 0.001f)
                {
                    return 1f;
                }
            }
            catch
            {
                // 取不到就往下退
            }

            // 手臂取不到（缩放正好为 0 之类）时，用身体根节点的镜像兜底
            try
            {
                float rootScale = body.transform.lossyScale.x;
                if (rootScale < -0.001f)
                {
                    return -1f;
                }

                if (rootScale > 0.001f)
                {
                    return 1f;
                }
            }
            catch
            {
                // 再退一层
            }

            return body.isRight ? 1f : -1f;
        }

        /// <summary>绕肘关节转动"前臂 + 手"。</summary>
        private static void RotateChain(Transform up, Transform down, Transform hand, float angle)
        {
            if (down == null || Mathf.Abs(angle) < 0.01f)
            {
                return;
            }

            Vector3 elbow = up != null
                ? down.position + (up.position - down.position) * ElbowRatio
                : down.position;

            down.RotateAround(elbow, Vector3.forward, angle);

            if (hand != null)
            {
                hand.RotateAround(elbow, Vector3.forward, angle);
            }
        }

        private void ResolveBones(Animator arms)
        {
            // 场景重载（退出沙盒再进、换一局）之后，Body 和手臂骨架都是新对象，
            // 上一局缓存下来的 Transform 已经随旧对象销毁了（在 Unity 里等于 null）。
            // 只判断 _bonesResolved 的话这里会一直提前返回，前臂再也不转，
            // 表现就是"效果照常结算，动作却卡住不动"。
            // 所以三个条件都要成立才算还能用：解过 + 还是同一个动画器 + 骨骼没被销毁。
            if (_bonesResolved && _bonesFor == arms && _downF != null && _upF != null)
            {
                return;
            }

            if (_bonesResolved)
            {
                Plugin.Log?.LogInfo("[哑铃] 骨架换了对象（重进场景/换局），重新绑定手臂骨骼。");
            }

            _bonesResolved = true;
            _bonesFor = arms;
            _armsDriving = false;
            Transform root = arms.transform;
            _upF = root.Find("UpArmF");
            _downF = root.Find("DownArmF");
            _handF = root.Find("HandF");
            _upB = root.Find("UpArmB");
            _downB = root.Find("DownArmB");
            _handB = root.Find("HandB");

            if (_downF == null)
            {
                Plugin.Log?.LogWarning("[哑铃] 没找到手臂骨骼，动作可能不生效。");
            }
            else
            {
                Plugin.Log?.LogInfo("[哑铃] 手臂骨骼已就位，开始自己算弯举。");
            }
        }

        /// <summary>把一次动作的时间映射成 0~1 的"举起程度"。</summary>
        private static float PhaseToProgress(float t)
        {
            if (t < PhaseRise)
            {
                float u = t / PhaseRise;
                return u * u * (3f - 2f * u);
            }

            t -= PhaseRise;

            // 举到顶先稳住，再开始抖
            if (t < PhaseHold)
            {
                return 1f;
            }

            t -= PhaseHold;

            if (t < PhaseTremble)
            {
                float u = t / PhaseTremble;
                return 1f + Mathf.Sin(u * Mathf.PI * 2f * TrembleCycles) * 0.07f;
            }

            t -= PhaseTremble;

            if (t < PhaseDrop)
            {
                float d = Mathf.Clamp01(t / PhaseDrop);
                return Mathf.Clamp01(1f - d * d);
            }

            // 放下之后歇一会儿，手臂完全落回原位
            return 0f;
        }

        // ------------------------------------------------------------------
        // 锻炼列表
        // ------------------------------------------------------------------

        private void RefreshRow(Body body)
        {
            var view = WoundView.view;
            if (view == null || view.workoutList == null)
            {
                _row = null;
                return;
            }

            if (_row == null || _row.transform.parent != view.workoutList.transform)
            {
                CreateRow(view.workoutList);
            }

            if (_row == null || Time.time < _nextRefresh)
            {
                return;
            }

            _nextRefresh = Time.time + 0.2f;

            EnsureLocaleKeys();

            bool squatting = body != null && body.exercising && IsSquatting(body);
            bool available = body != null && HasDumbbell(body) && body.conscious && (!body.exercising || squatting);
            _row.interactable = available;

            if (_label != null)
            {
                _label.color = available ? _labelColor : new Color(0.5f, 0.5f, 0.5f, 0.9f);
            }
        }

        private void CreateRow(GameObject list)
        {
            _row = null;
            _label = null;

            var listRect = list.GetComponent<RectTransform>();
            var rows = DirectRows(list);
            if (rows.Count == 0)
            {
                Plugin.Log?.LogWarning("[哑铃] 锻炼列表里没找到可复制的行，跳过界面注入。");
                return;
            }

            LogLayout(list, rows);

            float spacing = rows.Count >= 2
                ? Mathf.Abs(rows[0].anchoredPosition.y - rows[1].anchoredPosition.y)
                : 96.65f;

            if (spacing < 1f)
            {
                spacing = 96.65f;
            }

            RectTransform source = rows[rows.Count - 1];
            var clone = Instantiate(source.gameObject, list.transform).GetComponent<RectTransform>();
            if (clone == null)
            {
                return;
            }

            clone.name = "DumbbellWorkoutRow";
            clone.SetSiblingIndex(0);
            clone.gameObject.SetActive(true);

            // 把行里所有指向"平板支撑"的文案键改成哑铃自己的
            RewriteLocaleKeys(clone.gameObject);

            var all = DirectRows(list);
            int count = all.Count;

            // 外框加高一行
            if (listRect != null)
            {
                listRect.sizeDelta = new Vector2(listRect.sizeDelta.x, listRect.sizeDelta.y + spacing);
            }

            // 有自动排版就交给它，没有就手动均分
            var layout = list.GetComponent<LayoutGroup>();
            if (layout != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(listRect);
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    Vector2 p = all[i].anchoredPosition;
                    all[i].anchoredPosition = new Vector2(p.x, (count - 1) * 0.5f * spacing - i * spacing);
                }
            }

            _row = clone.GetComponent<Button>();
            if (_row != null)
            {
                // 复制过来的行带着原来那个选项的点击事件（平板支撑），必须清干净
                _row.onClick = new Button.ButtonClickedEvent();
                _row.onClick.RemoveAllListeners();
                _row.onClick.AddListener(OnRowClicked);

                // 禁用时不要给整行染灰底，只让文字变灰
                ColorBlock colors = _row.colors;
                colors.disabledColor = colors.normalColor;
                _row.colors = colors;
            }

            _label = clone.GetComponentInChildren<TextMeshProUGUI>(true);
            if (_label != null)
            {
                _labelColor = _label.color;
                _label.text = LabelText;
            }

            Plugin.Log?.LogInfo($"[哑铃] 锻炼列表已加入「举哑铃」（共 {count} 项，行距 {spacing:F1}）。");
        }

        private void LogLayout(GameObject list, List<RectTransform> rows)
        {
            if (_layoutLogged)
            {
                return;
            }

            _layoutLogged = true;

            var rt = list.GetComponent<RectTransform>();
            var layout = list.GetComponent<LayoutGroup>();
            Plugin.Log?.LogInfo(
                $"[哑铃][界面] 列表尺寸={rt?.sizeDelta} 位置={rt?.anchoredPosition} " +
                $"排版组件={(layout == null ? "无" : layout.GetType().Name)} 行数={rows.Count}");

            for (int i = 0; i < rows.Count; i++)
            {
                var label = rows[i].GetComponentInChildren<TextMeshProUGUI>(true);
                Plugin.Log?.LogInfo(
                    $"[哑铃][界面] 第{i}行 名称={rows[i].name} 位置={rows[i].anchoredPosition} " +
                    $"尺寸={rows[i].sizeDelta} 锚点={rows[i].anchorMin}~{rows[i].anchorMax} 轴心={rows[i].pivot} " +
                    $"文字={(label == null ? "无" : label.text)}");
            }
        }

        /// <summary>
        /// 复制过来的行里，有些组件用字符串存着"平板支撑"的本地化键。
        /// 反射扫一遍，把 plank / plankdsc 换成 dumbbell / dumbbelldsc，
        /// 这样文字和悬浮说明都由游戏自己的本地化系统给出。
        /// </summary>
        private static void RewriteLocaleKeys(GameObject root)
        {
            int changed = 0;
            var components = root.GetComponentsInChildren<MonoBehaviour>(true);

            foreach (var mb in components)
            {
                if (mb == null)
                {
                    continue;
                }

                var type = mb.GetType();
                if (type.Namespace != null && type.Namespace.StartsWith("TMPro"))
                {
                    continue;
                }

                FieldInfo[] fields;
                try
                {
                    fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }
                catch
                {
                    continue;
                }

                foreach (var field in fields)
                {
                    if (field.FieldType != typeof(string))
                    {
                        continue;
                    }

                    string value;
                    try
                    {
                        value = field.GetValue(mb) as string;
                    }
                    catch
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    string replacement = null;
                    if (value == "plank")
                    {
                        replacement = "dumbbell";
                    }
                    else if (value == "plankdsc")
                    {
                        replacement = "dumbbelldsc";
                    }

                    if (replacement == null)
                    {
                        continue;
                    }

                    try
                    {
                        field.SetValue(mb, replacement);
                        changed++;
                    }
                    catch
                    {
                        // 只读字段就算了
                    }
                }
            }

            Plugin.Log?.LogInfo($"[哑铃][界面] 改写文案键 {changed} 处。");
        }

        /// <summary>把"举哑铃"的两条文案塞进游戏当前语言表，供按钮文字与悬浮说明读取。</summary>
        private static void EnsureLocaleKeys()
        {
            var lang = Locale.currentLang;
            if (lang?.other == null)
            {
                return;
            }

            if (!lang.other.ContainsKey("dumbbell"))
            {
                lang.other["dumbbell"] = Text("举哑铃", "Dumbbell Curls");
            }

            if (!lang.other.ContainsKey("dumbbelldsc"))
            {
                lang.other["dumbbelldsc"] = Text(
                    "只提升力量经验，速度是俯卧撑的两倍。\n深蹲时使用哑铃，可以在深蹲的同时举哑铃。\n" +
                    "┃力量经验1.0/s\n┃体力消耗-2.4/s\n┃心情-0.1/s",
                    "Strength only, twice the rate of push-ups.\nUse it during squats to do both at once.\n" +
                    "┃Strength 1.0/s\n┃Stamina -2.4/s\n┃Happiness -0.1/s");
            }
        }

        private static List<RectTransform> DirectRows(GameObject list)
        {
            return list
                .GetComponentsInChildren<Button>(true)
                .Where(b => b != null && b.transform.parent == list.transform)
                .Select(b => b.transform as RectTransform)
                .Where(t => t != null)
                .OrderBy(t => t.GetSiblingIndex())
                .ToList();
        }

        private void OnRowClicked()
        {
            var cam = PlayerCamera.main;
            var body = cam != null ? cam.body : null;
            if (body == null)
            {
                return;
            }

            // 医疗面板的按钮在右下角，点它时鼠标在屏幕右半边。
            // 原版转身是朝鼠标的（Body.cs 里 targetLookPos 那段），
            // 所以点一下按钮人就会朝右转 —— 先记下原来的朝向，点完再恢复。
            bool facingBefore = body.isRight;
            StartCoroutine(HoldFacing(body, facingBefore, 40));

            if (body.exercising)
            {
                if (IsSquatting(body))
                {
                    StartCoroutine(SwitchSquatToCombo(body));
                    if (cam.woundView != null && cam.woundView.activeSelf)
                    {
                        cam.ToggleWoundView();
                    }
                }

                return;
            }

            Item dumbbell = FindDumbbell(body);
            if (dumbbell == null)
            {
                return;
            }

            TryStart(body, dumbbell, TypeStandalone);

            if (cam.woundView != null && cam.woundView.activeSelf)
            {
                cam.ToggleWoundView();
            }
        }

        /// <summary>
        /// 在若干帧内把朝向按回原样。
        /// 为什么不是设一次就完：点按钮那一帧鼠标还在右半边，游戏可能连着几帧都想转身，
        /// 所以盯 40 帧（约 0.6 秒）把它按住，之后就交还给玩家操作。
        /// </summary>
        private IEnumerator HoldFacing(Body body, bool wantRight, int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                if (body == null)
                {
                    yield break;
                }

                if (body.isRight != wantRight)
                {
                    body.isRight = wantRight;
                    Vector3 scale = body.transform.localScale;
                    float absX = Mathf.Abs(scale.x);
                    body.transform.localScale = new Vector3(wantRight ? absX : -absX, scale.y, scale.z);
                }

                yield return null;
            }
        }

        // ------------------------------------------------------------------
        // 工具
        // ------------------------------------------------------------------

        private static Body CurrentBody()
        {
            var cam = PlayerCamera.main;
            return cam != null ? cam.body : null;
        }

        private static Item FindDumbbell(Body body)
        {
            if (body == null)
            {
                return null;
            }

            List<Item> items = body.GetAllItemsThorough();
            if (items == null)
            {
                return null;
            }

            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it != null && it.id == DumbbellItem.Id)
                {
                    return it;
                }
            }

            return null;
        }

        private static bool HasDumbbell(Body body)
        {
            return FindDumbbell(body) != null;
        }

        private static bool IsSquatting(Body body)
        {
            var animator = body.bodyAnimator;
            if (animator == null)
            {
                return false;
            }

            try
            {
                var clips = animator.GetCurrentAnimatorClipInfo(0);
                if (clips != null && clips.Length > 0 && clips[0].clip != null)
                {
                    return clips[0].clip.name == "ExperimentSquats";
                }

                return animator.GetCurrentAnimatorStateInfo(0).IsName("ExperimentSquats");
            }
            catch
            {
                return false;
            }
        }

        private static string Text(string zh, string en)
        {
            return LocalizedText.IsChinese() ? zh : en;
        }
    }
}
