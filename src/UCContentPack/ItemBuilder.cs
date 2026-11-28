using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using UnityEngine;

namespace UCContentPack
{
    /// <summary>把 JSON 定义翻译成 CUCoreLib 的 CustomItemInfo。所有"翻译"规则集中在这一个文件里。</summary>
    internal static class ItemBuilder
    {
        private const float NormalBodyTemperature = 37f;

        internal static CustomItemInfo Build(ItemPack def, string packRoot, string jsonPath, out Sprite icon)
        {
            icon = null;
            var info = new CustomItemInfo();

            info.fullName = LocalizedText.Pick(def.Name) ?? def.Id;
            info.description = LocalizedText.Pick(def.Desc) ?? string.Empty;
            info.category = string.IsNullOrWhiteSpace(def.Category) ? "custom" : def.Category.Trim();
            info.slotRotation = def.SlotRotation;
            info.weight = def.Weight;
            info.value = def.Value;
            info.tags = def.Tags == null ? string.Empty : string.Join(",", def.Tags.Where(t => !string.IsNullOrWhiteSpace(t)));
            info.rec = new Recognition(Mathf.Max(0, def.Recognition));

            var cond = def.Condition ?? new ConditionPack();
            info.destroyAtZeroCondition = cond.DestroyAtZero;
            info.decayMinutes = Mathf.Max(0f, cond.DecayMinutes);
            info.decayInfo = (byte)Mathf.Clamp(cond.DecayInfo, 0, 255);
            info.scaleWeightWithCondition = cond.ScaleWeightWithCondition;
            info.combineable = cond.Combineable;

            var use = def.Use ?? new UsePack();
            info.usable = use.OnSelf;
            info.usableOnLimb = use.OnLimb;
            info.usableWithLMB = use.WithLmb;
            info.autoAttack = use.AutoAttack;
            info.onlyHoldInHands = use.OnlyHoldInHands;
            info.ignoreDepression = use.IgnoreDepression;

            ApplyWearable(info, def.Wearable);
            ApplyLiquid(info, def.Liquid);
            ApplyBattery(info, def.Battery);
            ApplyBehavior(info, def.Behavior, jsonPath);
            ApplySprite(info, def, packRoot, jsonPath, out icon);

            return info;
        }

        private static void ApplyWearable(CustomItemInfo info, WearablePack w)
        {
            if (w == null || string.IsNullOrWhiteSpace(w.Limb) || string.IsNullOrWhiteSpace(w.Slot))
            {
                return;
            }

            info.wearable = true;
            info.desiredWearLimb = w.Limb;
            info.wearSlotId = w.Slot;
            info.wearableArmor = w.Armor;
            info.wearableIsolation = w.Isolation;
            info.wearableHitDurabilityLossMultiplier = w.HitDurabilityMult;
            info.wearableVisualOffset = w.VisualOffset;
            info.WornSpriteOffset = new Vector2(w.WornOffsetX, w.WornOffsetY);
            info.wearableCanBeHeld = w.CanBeHeld;
        }

        private static void ApplyBattery(CustomItemInfo info, BatteryPack p)
        {
            if (p == null)
            {
                return;
            }

            var preset = BatteryItem.BatteryPreset.Medium;
            if (!string.IsNullOrWhiteSpace(p.Preset) &&
                !System.Enum.TryParse(p.Preset.Trim(), true, out preset))
            {
                Plugin.Log?.LogWarning($"[电池] 未知 preset '{p.Preset}'，回退 Medium");
                preset = BatteryItem.BatteryPreset.Medium;
            }

            info.Battery = new BatteryProperties
            {
                MaxCharge = p.MaxCharge,
                StartCharge = p.StartCharge,
                Preset = preset,
                BatteryType = p.BatteryType,
                SpawnWithBattery = p.SpawnWithBattery,
            };
        }

        private static void ApplyLiquid(CustomItemInfo info, LiquidPack l)
        {
            if (l == null)
            {
                return;
            }

            info.capacity = Mathf.Max(0f, l.Capacity);
            info.autoFill = l.AutoFill;
            if (l.Contents != null && l.Contents.Count > 0)
            {
                info.defaultContents = l.Contents
                    .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id))
                    .Select(c => new LiquidStack(c.Id.Trim(), c.Amount))
                    .ToList();
            }
        }

        private static void ApplySprite(CustomItemInfo info, ItemPack def, string packRoot, string jsonPath, out Sprite icon)
        {
            var sp = def.Sprite ?? new SpritePack();
            icon = ResolveSprite(def.Icon, packRoot, jsonPath, sp.PixelsPerUnit, def.Id);
            info.Icon = icon;

            info.SpriteScale = sp.Scale <= 0f ? 1f : sp.Scale;
            info.InventoryIconScale = sp.InventoryIconScale <= 0f ? 1f : sp.InventoryIconScale;
            if (sp.ScaleWidth > 0f && sp.ScaleHeight > 0f)
            {
                info.SpriteScaleDimensions = new SpriteScaleDimensions(sp.ScaleWidth, sp.ScaleHeight);
            }

            info.VisualOffset = new Vector2(sp.OffsetX, sp.OffsetY);

            if (!string.IsNullOrWhiteSpace(def.WornSprite))
            {
                float wornPpu = def.WornPixelsPerUnit > 0f ? def.WornPixelsPerUnit : sp.PixelsPerUnit;
                info.WornSprite = ResolveSprite(def.WornSprite, packRoot, jsonPath, wornPpu, def.Id + "_worn");
                Vector2 wearableOffset = info.WornSpriteOffset;
                info.WornSpriteOffset = new Vector2(
                    def.WornOffsetX ?? wearableOffset.x,
                    def.WornOffsetY ?? wearableOffset.y);
            }
        }

        private static Sprite ResolveSprite(string relative, string packRoot, string jsonPath, float ppu, string debugId)
        {
            if (string.IsNullOrWhiteSpace(relative))
            {
                return null;
            }

            // 先按"包根目录"解析（content/a/textures/x.png），再按 json 同级目录兜底
            string fromRoot = Path.GetFullPath(Path.Combine(packRoot, relative));
            if (File.Exists(fromRoot))
            {
                return SpriteLoader.LoadPng(fromRoot, ppu, debugId);
            }

            string fromJson = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(jsonPath) ?? packRoot, relative));
            if (File.Exists(fromJson))
            {
                return SpriteLoader.LoadPng(fromJson, ppu, debugId);
            }

            Plugin.Log?.LogWarning($"[{debugId}] 贴图路径解析失败：{relative}（包根 {packRoot}）");
            return null;
        }

        private static void ApplyBehavior(CustomItemInfo info, BehaviorPack b, string jsonPath)
        {
            if (b == null || string.IsNullOrWhiteSpace(b.Type))
            {
                return;
            }

            switch (b.Type.Trim().ToLowerInvariant())
            {
                case "none":
                    break;

                case "food":
                {
                    // 原版食物就是"用一下 → 回饥饿 / 改心情和患病 / 掉耐久"，这里把它做成数据。
                    var p = b.Food ?? new FoodPack();
                    info.usable = true;
                    info.usableOnLimb = false;

                    float perUse = p.ConditionPerUse <= 0f ? 1f : Mathf.Clamp(p.ConditionPerUse, 0.01f, 1f);
                    float hunger = p.Hunger;
                    float thirst = p.Thirst;
                    float weightGain = p.WeightGain;
                    float happiness = p.Happiness;
                    float happinessChance = Mathf.Clamp01(p.HappinessChance);
                    float sickness = p.Sickness;
                    float sicknessChance = Mathf.Clamp01(p.SicknessChance);
                    float warming = p.Warming;
                    int foodType = p.FoodType;
                    string sound = p.Sound;
                    string reaction = p.Reaction;
                    string[] reactionByChar = p.ReactionByChar != null ? p.ReactionByChar.ToArray() : null;

                    info.useAction = delegate(Body body, Item item)
                    {
                        if (body == null || item == null)
                        {
                            return;
                        }

                        body.Eat(hunger, weightGain, foodType);
                        body.thirst += thirst;

                        if (happiness != 0f && (happinessChance >= 1f ||
                            (happinessChance > 0f && UnityEngine.Random.value < happinessChance)))
                        {
                            body.happiness += happiness;
                        }

                        if (sickness != 0f && (sicknessChance >= 1f ||
                            (sicknessChance > 0f && UnityEngine.Random.value < sicknessChance)))
                        {
                            body.sicknessAmount += sickness;
                        }

                        if (warming > 0f && body.temperature < NormalBodyTemperature)
                        {
                            body.temperature = Mathf.Min(NormalBodyTemperature, body.temperature + warming);
                        }

                        item.condition -= perUse;

                        if (!string.IsNullOrWhiteSpace(sound))
                        {
                            Sound.Play(sound.Trim(), body.transform.position);
                        }

                        var talker = body.talker;
                        if (talker == null)
                        {
                            return;
                        }

                        // 按角色取反应：原版三个角色吃同一样东西，说的话本来就不一样
                        string picked = reaction;
                        int chr = body.charType;
                        if (reactionByChar != null && chr >= 0 && chr < reactionByChar.Length &&
                            !string.IsNullOrWhiteSpace(reactionByChar[chr]))
                        {
                            picked = reactionByChar[chr];
                        }

                        if (string.IsNullOrWhiteSpace(picked))
                        {
                            return;
                        }

                        switch (picked.Trim().ToLowerInvariant())
                        {
                            case "good":
                                talker.EatGood();
                                break;
                            case "mediocre":
                                talker.EatMediocre();
                                break;
                            case "bad":
                                talker.EatBad();
                                break;
                        }
                    };
                    break;
                }

                case "bandage":
                {
                    var p = b.Bandage ?? new BandagePack();
                    info.Bandage = new BandageProperties
                    {
                        Effectiveness = Mathf.Max(0.001f, p.Effectiveness),
                        SkinHealAmount = p.SkinHeal,
                        BandageSlowAmount = p.BandageSlow,
                        PainReduction = p.Pain,
                        BoneHealTimerReduction = p.BoneHeal,
                        DislocationTimerReduction = p.Dislocation,
                        MinigameColor = SpriteLoader.ParseColor(p.Color, new Color(0.9f, 0.9f, 0.9f)),
                        CreateWrapSprite = !string.IsNullOrWhiteSpace(p.WrapSprite),
                        WrapSpritePath = string.IsNullOrWhiteSpace(p.WrapSprite) ? "Special/bandageWrap" : p.WrapSprite,
                        WrapSpriteColor = SpriteLoader.ParseColor(p.WrapColor, Color.white),
                    };
                    break;
                }

                case "syringe":
                {
                    var p = b.Syringe ?? new SyringePack();
                    info.Syringe = new SyringeProperties
                    {
                        Capacity = p.Capacity,
                        AutoFill = p.AutoFill,
                        AmountPerFullUse = p.AmountPerUse,
                        UseAverageColor = p.UseAverageColor,
                        MinigameColor = SpriteLoader.ParseColor(p.Color, Color.white),
                        DefaultContents = (p.Contents ?? new List<LiquidStackPack>())
                            .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id))
                            .Select(c => new LiquidStack(c.Id.Trim(), c.Amount))
                            .ToList(),
                    };
                    break;
                }

                case "tool":
                {
                    var p = b.Tool ?? new ToolPack();
                    info.Tool = new ToolProperties
                    {
                        Damage = p.Damage,
                        StructuralDamage = p.StructuralDamage,
                        AttackCooldownMultiplier = p.AttackCooldownMult,
                        Distance = p.Distance,
                        KnockBack = p.KnockBack,
                        Cooldown = p.Cooldown,
                        AttackAnimation = p.AttackAnim,
                        StaminaUse = p.StaminaUse,
                        Piercing = p.Piercing,
                        MetalMoreDamage = p.MetalMoreDamage,
                        ConditionLossOnHit = p.ConditionLossOnHit,
                        Volume = p.Volume,
                        RotateAmount = p.RotateAmount,
                        SwingSounds = p.SwingSounds != null && p.SwingSounds.Length == 4
                            ? p.SwingSounds
                            : new[] { "BSSwing1", "BSSwing2", "BSSwing3", "BSSwing4" },
                    };
                    break;
                }

                case "container":
                {
                    var p = b.Container ?? new ContainerPack();
                    info.Container = new ContainerProperties
                    {
                        Capacity = p.Capacity,
                        MaxWeightPerItem = p.MaxWeightPerItem,
                        EncumbranceReduction = p.EncumbranceReduction,
                        ItemsVisible = p.ItemsVisible,
                        TagRestriction = p.TagRestriction ?? new string[0],
                    };
                    break;
                }

                case "battery":
                {
                    var p = b.Battery ?? new BatteryPack();
                    var preset = BatteryItem.BatteryPreset.Medium;
                    if (!string.IsNullOrWhiteSpace(p.Preset) &&
                        !Enum.TryParse(p.Preset.Trim(), true, out preset))
                    {
                        Plugin.Log?.LogWarning($"[{Path.GetFileName(jsonPath)}] 未知电池 preset '{p.Preset}'，回退 Medium");
                        preset = BatteryItem.BatteryPreset.Medium;
                    }

                    info.Battery = new BatteryProperties
                    {
                        MaxCharge = p.MaxCharge,
                        StartCharge = p.StartCharge,
                        Preset = preset,
                        BatteryType = p.BatteryType,
                        SpawnWithBattery = p.SpawnWithBattery,
                    };
                    break;
                }

                case "light":
                {
                    var p = b.Light ?? new LightPack();
                    info.Light = new LightProperties
                    {
                        Intensity = p.Intensity,
                        Color = SpriteLoader.ParseColor(p.Color, Color.white),
                        FalloffIntensity = p.Falloff,
                        PointLightOuterRadius = p.OuterRadius,
                        PointLightInnerRadius = p.InnerRadius,
                        Offset = new Vector2(p.OffsetX, p.OffsetY),
                        Enabled = p.Enabled,
                    };
                    break;
                }

                case "custom":
                {
                    // 需要真正写 C# 逻辑的物品：在 Behaviors/ 下写一个类，这里填完整类型名
                    Type type = string.IsNullOrWhiteSpace(b.Component)
                        ? null
                        : typeof(Plugin).Assembly.GetType(b.Component.Trim(), false);

                    if (type == null)
                    {
                        Plugin.Log?.LogError(
                            $"[{Path.GetFileName(jsonPath)}] behavior.type=custom 但找不到组件类型 '{b.Component}'。" +
                            "请填完整命名空间，例如 UCContentPack.Behaviors.MyItemBehaviour");
                        break;
                    }

                    // 注册前的最后配置（挂使用回调、启动全局逻辑）
                    if (typeof(ICustomItemSetup).IsAssignableFrom(type))
                    {
                        try
                        {
                            ((ICustomItemSetup)Activator.CreateInstance(type)).OnSetup(info);
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log?.LogError(
                                $"[{Path.GetFileName(jsonPath)}] 自定义配置 {type.Name} 执行失败：{ex.Message}");
                        }
                    }

                    // 每帧逻辑：必须是 MonoBehaviour 才能挂到物品上
                    if (typeof(MonoBehaviour).IsAssignableFrom(type))
                    {
                        info.AddSpawnComponent(type);
                    }

                    break;
                }

                default:
                    Plugin.Log?.LogWarning($"[{Path.GetFileName(jsonPath)}] 未知 behavior.type '{b.Type}'，已忽略行为。");
                    break;
            }
        }
    }

    internal static class LocalizedText
    {
        /// <summary>
        /// 当前语言是不是中文。
        /// 不能只看语言文件名（玩家可能用"维基中文""沙丘版"这类自定义语言包），
        /// 所以直接看游戏自己的"绷带"叫什么。
        /// </summary>
        internal static bool IsChinese()
        {
            string sample = Locale.GetItem("bandage");
            if (string.IsNullOrEmpty(sample) || sample == "bandage")
            {
                sample = Locale.GetOther("pushups");
            }

            if (string.IsNullOrEmpty(sample))
            {
                return false;
            }

            for (int i = 0; i < sample.Length; i++)
            {
                char c = sample[i];
                if (c >= 0x4E00 && c <= 0x9FFF)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>按当前游戏语言挑文本；挑不到就退回中文/英文/第一个。</summary>
        internal static string Pick(Dictionary<string, string> map)
        {
            if (map == null || map.Count == 0)
            {
                return null;
            }

            string lang = Locale.currentLangName;
            if (!string.IsNullOrWhiteSpace(lang))
            {
                string key = lang.Trim();
                if (map.TryGetValue(key, out var exact) && !string.IsNullOrWhiteSpace(exact))
                {
                    return exact;
                }

                if (key.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var kv in map)
                    {
                        if (kv.Key.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                        {
                            return kv.Value;
                        }
                    }
                }
                else if (key.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var kv in map)
                    {
                        if (kv.Key.StartsWith("en", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                        {
                            return kv.Value;
                        }
                    }
                }
            }

            // 自定义语言包（比如"维基中文"）名字对不上，按游戏里的实际语言挑
            bool chinese = IsChinese();
            string prefix = chinese ? "zh" : "en";
            foreach (var kv in map)
            {
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(kv.Value))
                {
                    return kv.Value;
                }
            }

            return map.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        }
    }
}
