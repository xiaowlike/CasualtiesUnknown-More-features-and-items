using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UCContentPack.Behaviors
{
    /// <summary>
    /// 挂在身体上的"额外生命"（不死图腾? 触发后）。
    ///
    /// 数值（用户 2026-11-24 定稿）：
    ///   · 总量 = 血容量上限的 35%。游戏血容量 0~200，正常 100（界面 5.00L），
    ///     上限 200（7.50L），35% = 70 点 = 1.75L。
    ///   · 不流血时 120 秒自然漏完，即 70 / 120 = 0.5833 点/秒。
    ///   · 流血照常结算（伤口照常流血、粒子照常播），但扣的是额外生命，不扣角色的血。
    ///   · 额外生命归零时，身上所有流血一起清掉（外出血 + 内出血）。
    ///   · 只回血容量：低于 75 就拉到 75；意识、体力、精力、疼痛、感染、皮肤/肌肉、骨折脱臼都不动。
    ///
    /// 联机：
    ///   数值按"每一具身体"各自结算。房主每 0.9 秒会用自己的值覆盖客户端，
    ///   所以房主机器上也要替别人的身体算，否则客户端的修正会被冲掉。
    ///   蓝色光晕和状态图标只给本地玩家显示。
    /// </summary>
    public sealed class TotemShield : MonoBehaviour
    {
        /// <summary>血容量上限 200 的 35%。</summary>
        public const float MaxAmount = 70f;

        /// <summary>不流血时自然消失的时间（秒）。</summary>
        public const float Duration = 120f;

        /// <summary>自然流失速度：0.5833 点/秒。</summary>
        public const float NaturalDrainPerSecond = MaxAmount / Duration;

        /// <summary>血容量低于这个值就拉到这个值（75%）。</summary>
        private const float BloodVolumeFloor = 75f;

        private const float GlowBaseIntensity = 2.2f;
        private const float GlowOuterRadius = 3.2f;
        private const float GlowInnerRadius = 0.45f;

        private Body body;
        private float amount;
        private float elapsed;
        private Light2D glow;

        public bool Active => amount > 0f;

        public float Amount => amount;

        public float Max => MaxAmount;

        /// <summary>按当前流血速度估算还能撑多久（给状态栏显示用）。</summary>
        public float EstimatedRemainingSeconds
        {
            get
            {
                float rate = NaturalDrainPerSecond + CurrentBleedRate();
                return rate > 0.0001f ? amount / rate : 0f;
            }
        }

        public static TotemShield Apply(Body target)
        {
            if (target == null)
            {
                return null;
            }

            TotemShield shield = target.GetComponent<TotemShield>();
            if (shield == null)
            {
                shield = target.gameObject.AddComponent<TotemShield>();
            }

            shield.Begin(target);
            return shield;
        }

        private void Begin(Body target)
        {
            body = target;
            amount = MaxAmount;
            elapsed = 0f;

            // 触发瞬间：把身上所有流血清掉。
            ClearBleeding();

            // 只把血容量拉回 75，不做别的恢复。
            if (body.bloodVolume < BloodVolumeFloor)
            {
                body.bloodVolume = BloodVolumeFloor;
            }

            // 失血会让呼吸变浅、血氧掉到 80 以下，脑健康会继续往下掉。
            // 图腾的承诺是"阻止快速死亡"，所以至少要把"还在呼吸"这件事保住；
            // 意识、脑健康本身不碰，醒了还是靠自己恢复。
            if (body.respiratoryRate < 100f)
            {
                body.respiratoryRate = 100f;
            }

            if (body.bloodOxygen < 100f)
            {
                body.bloodOxygen = 100f;
            }

            EnsureGlow();
            TotemSound.Play(body.transform.position);

            Plugin.Log?.LogInfo(
                $"[不死图腾] 额外生命开始：{MaxAmount:0} 点，自然流失 {NaturalDrainPerSecond:0.0000}/秒" +
                $"（不流血约 {Duration:0} 秒），血容量 {body.bloodVolume:0.#}");
        }

        private void LateUpdate()
        {
            if (body == null)
            {
                Destroy(this);
                return;
            }

            if (!body.alive)
            {
                End("角色死亡");
                return;
            }

            float dt = Time.deltaTime;
            if (dt <= 0f)
            {
                return;
            }

            elapsed += dt;

            // 1) 自然流失。
            amount -= NaturalDrainPerSecond * dt;

            // 2) 流血照常结算，但扣额外生命：把这一帧被扣掉的血再加回去。
            float bleedRate = CurrentBleedRate();
            if (bleedRate > 0f)
            {
                float loss = bleedRate * dt;
                body.bloodVolume = Mathf.Clamp(body.bloodVolume + loss, -100f, 200f);
                amount -= loss;
            }

            UpdateGlow();
            TotemMoodle.Show(this, body);

            if (amount <= 0f)
            {
                End("耗尽");
            }
        }

        /// <summary>
        /// 当前每秒失血速度（血容量点/秒）。
        /// 公式与原版一致：外出血 = bleedAmount × bleedSpeedMult，内出血 = internalBleeding × 0.0057。
        /// 止血带（blockedBleeding）挡住的那部分不算。
        /// </summary>
        public float CurrentBleedRate()
        {
            if (body == null)
            {
                return 0f;
            }

            float rate = 0f;
            Limb[] limbs = body.limbs;
            if (limbs != null)
            {
                for (int i = 0; i < limbs.Length; i++)
                {
                    Limb limb = limbs[i];
                    if (limb == null || limb.dismembered)
                    {
                        continue;
                    }

                    rate += limb.bleedAmount * limb.bleedSpeedMult * (limb.blockedBleeding ? 0f : 1f);
                }
            }

            rate += Mathf.Clamp(body.internalBleeding, 0f, 25f) * 0.0057f;
            return rate;
        }

        private void End(string reason)
        {
            ClearBleeding();

            Plugin.Log?.LogInfo(
                $"[不死图腾] 额外生命结束（{reason}），持续 {elapsed:0.0} 秒，" +
                $"结束时血容量 {body?.bloodVolume:0.#}");

            DestroyGlow();
            Destroy(this);
        }

        /// <summary>外出血 + 内出血一起清掉。只清"流血量"，不动皮肤/肌肉/感染。</summary>
        private void ClearBleeding()
        {
            if (body == null)
            {
                return;
            }

            Limb[] limbs = body.limbs;
            if (limbs != null)
            {
                for (int i = 0; i < limbs.Length; i++)
                {
                    Limb limb = limbs[i];
                    if (limb != null)
                    {
                        limb.bleedAmount = 0f;
                    }
                }
            }

            body.internalBleeding = 0f;
        }

        private void EnsureGlow()
        {
            if (glow != null)
            {
                return;
            }

            var go = new GameObject("TotemGlow");
            go.transform.SetParent(body.transform, false);
            go.transform.localPosition = Vector3.zero;

            Light2D light = go.AddComponent<Light2D>();

            // 从身体自带的辐射光拷贝渲染层/混合样式，保证这盏灯真的照得亮东西。
            Light2D source = body.radGlow;
            if (source != null)
            {
                light.blendStyleIndex = source.blendStyleIndex;
                light.falloffIntensity = source.falloffIntensity;
            }
            else
            {
                light.blendStyleIndex = 0;
                light.falloffIntensity = 0.5f;
            }

            light.lightType = Light2D.LightType.Point;
            light.color = new Color(0.32f, 0.62f, 1f);
            light.intensity = GlowBaseIntensity;
            light.pointLightInnerRadius = GlowInnerRadius;
            light.pointLightOuterRadius = GlowOuterRadius;
            light.shadowsEnabled = false;
            light.volumeIntensityEnabled = false;
            light.enabled = true;

            glow = light;
        }

        private void UpdateGlow()
        {
            if (glow == null)
            {
                return;
            }

            // 跟着躯干走，别固定在脚底。
            Limb torso = body.limbs != null && body.limbs.Length > 1 ? body.limbs[1] : null;
            glow.transform.position = torso != null
                ? torso.transform.position
                : body.transform.position + Vector3.up * 0.5f;

            // 最后 25% 开始变暗；平时轻微呼吸。
            float fade = Mathf.Clamp01(amount / (MaxAmount * 0.25f));
            float pulse = 1f + Mathf.Sin(elapsed * 3f) * 0.08f;
            glow.intensity = GlowBaseIntensity * fade * pulse;
        }

        private void DestroyGlow()
        {
            if (glow != null)
            {
                Destroy(glow.gameObject);
                glow = null;
            }
        }

        private void OnDestroy()
        {
            DestroyGlow();
        }
    }
}
