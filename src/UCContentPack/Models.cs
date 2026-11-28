// 这些字段全部由 Newtonsoft 反射赋值，编译器看不到写入，忽略 CS0649
#pragma warning disable 0649

using System.Collections.Generic;
using Newtonsoft.Json;

namespace UCContentPack
{
    /// <summary>
    /// 一个物品 JSON 文件的映射。字段与 docs/ITEM-SCHEMA.md 一一对应。
    /// 故意全部可空/带默认值：缺字段就用安全默认，不让一个笔误炸掉整个包。
    /// </summary>
    internal sealed class ItemPack
    {
        [JsonProperty("schema")] public int Schema = 1;
        [JsonProperty("id")] public string Id;
        [JsonProperty("owner")] public string Owner;

        /// <summary>按语言代码填写显示文本。</summary>
        [JsonProperty("name")] public Dictionary<string, string> Name;
        [JsonProperty("desc")] public Dictionary<string, string> Desc;

        [JsonProperty("category")] public string Category = "custom";
        [JsonProperty("icon")] public string Icon;

        [JsonProperty("sprite")] public SpritePack Sprite;
        [JsonProperty("wornSprite")] public string WornSprite;

        /// <summary>穿戴图的 ppu，不填就跟 icon 用同一个。</summary>
        [JsonProperty("wornPixelsPerUnit")] public float WornPixelsPerUnit;

        /// <summary>穿戴时相对肢体原点的偏移（世界单位），对应原版 WornSpriteOffset。</summary>
        [JsonProperty("wornOffsetX")] public float? WornOffsetX;
        [JsonProperty("wornOffsetY")] public float? WornOffsetY;

        [JsonProperty("weight")] public float Weight = 1f;
        [JsonProperty("value")] public int Value;
        [JsonProperty("slotRotation")] public float SlotRotation;
        [JsonProperty("tags")] public List<string> Tags;
        [JsonProperty("recognition")] public int Recognition;

        [JsonProperty("condition")] public ConditionPack Condition;
        [JsonProperty("use")] public UsePack Use;
        [JsonProperty("wearable")] public WearablePack Wearable;
        [JsonProperty("liquid")] public LiquidPack Liquid;

        /// <summary>电池设备：不填就不是电池设备。和 behavior 独立，可以同时有电池和自定义行为。</summary>
        [JsonProperty("battery")] public BatteryPack Battery;

        /// <summary>多态行为块，按 type 字段分派。见 docs/ITEM-SCHEMA.md</summary>
        [JsonProperty("behavior")] public BehaviorPack Behavior;

        [JsonProperty("loot")] public LootPack Loot;
        [JsonProperty("recipe")] public RecipePack Recipe;
    }

    internal sealed class SpritePack
    {
        [JsonProperty("pixelsPerUnit")] public float PixelsPerUnit = 8f;
        [JsonProperty("scale")] public float Scale = 1f;
        [JsonProperty("inventoryIconScale")] public float InventoryIconScale = 1f;
        [JsonProperty("scaleWidth")] public float ScaleWidth;
        [JsonProperty("scaleHeight")] public float ScaleHeight;
        [JsonProperty("offsetX")] public float OffsetX;
        [JsonProperty("offsetY")] public float OffsetY;
    }

    internal sealed class ConditionPack
    {
        [JsonProperty("destroyAtZero")] public bool DestroyAtZero = true;
        [JsonProperty("decayMinutes")] public float DecayMinutes;
        // 1=需有内容物，2=需在容器外，4=需移动，0x10=耗电池。
        [JsonProperty("decayInfo")] public int DecayInfo;
        [JsonProperty("scaleWeightWithCondition")] public bool ScaleWeightWithCondition;
        [JsonProperty("combineable")] public bool Combineable;
    }

    internal sealed class UsePack
    {
        [JsonProperty("onSelf")] public bool OnSelf;
        [JsonProperty("onLimb")] public bool OnLimb;
        [JsonProperty("withLMB")] public bool WithLmb;
        [JsonProperty("autoAttack")] public bool AutoAttack;
        [JsonProperty("onlyHoldInHands")] public bool OnlyHoldInHands;
        [JsonProperty("ignoreDepression")] public bool IgnoreDepression;
    }

    internal sealed class WearablePack
    {
        [JsonProperty("limb")] public string Limb;
        [JsonProperty("slot")] public string Slot;
        [JsonProperty("armor")] public float Armor;
        [JsonProperty("isolation")] public float Isolation;
        [JsonProperty("hitDurabilityMult")] public float HitDurabilityMult = 1f;
        [JsonProperty("visualOffset")] public int VisualOffset = 5;
        [JsonProperty("wornOffsetX")] public float WornOffsetX;
        [JsonProperty("wornOffsetY")] public float WornOffsetY;
        [JsonProperty("canBeHeld")] public bool CanBeHeld = true;
    }

    internal sealed class LiquidPack
    {
        [JsonProperty("capacity")] public float Capacity;
        [JsonProperty("autoFill")] public bool AutoFill;
        [JsonProperty("contents")] public List<LiquidStackPack> Contents;
    }

    internal sealed class LiquidStackPack
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("amount")] public float Amount;
    }

    internal sealed class BehaviorPack
    {
        /// <summary>none | food | bandage | syringe | tool | container | battery | light | custom</summary>
        [JsonProperty("type")] public string Type = "none";

        /// <summary>type=custom 时，填实现了 MonoBehaviour 的完整类型名</summary>
        [JsonProperty("component")] public string Component;

        [JsonProperty("food")] public FoodPack Food;
        [JsonProperty("bandage")] public BandagePack Bandage;
        [JsonProperty("syringe")] public SyringePack Syringe;
        [JsonProperty("tool")] public ToolPack Tool;
        [JsonProperty("container")] public ContainerPack Container;
        [JsonProperty("battery")] public BatteryPack Battery;
        [JsonProperty("light")] public LightPack Light;
    }

    /// <summary>
    /// 能吃的东西。对应原版 Item.cs 里 useAction 那段 delegate（Body.Eat + 心情/患病 + 掉耐久）。
    /// 数值单位与原版一致：饥饿按点数（0~125 封顶），体重按 kg（可负），耐久 0~1。
    /// </summary>
    internal sealed class FoodPack
    {
        /// <summary>吃一口回多少饥饿。原版：动物肉 7.5、巨大肉块 14、肉排 15</summary>
        [JsonProperty("hunger")] public float Hunger = 8f;

        [JsonProperty("thirst")] public float Thirst;

        /// <summary>体重增减（kg）。正数增重，负数减重；原版一口多在 +0.2 ~ +1.6</summary>
        [JsonProperty("weightGain")] public float WeightGain = 0.3f;

        /// <summary>
        /// 食物类型，交给 Body.Eat 做种族判定：0=普通食物（无附加反应）、1=生肉、2=同类肉。
        /// 烤熟的东西填 0，免得非默认种族吃到"半饱 + 额外患病"。
        /// </summary>
        [JsonProperty("foodType")] public int FoodType;

        /// <summary>心情增减。原版：肉排 +2、黄肉 -6</summary>
        [JsonProperty("happiness")] public float Happiness;
        [JsonProperty("happinessChance")] public float HappinessChance = 1f;

        /// <summary>患病增减。原版生肉 +4 ~ +16，熟肉一般为 0</summary>
        [JsonProperty("sickness")] public float Sickness;
        [JsonProperty("sicknessChance")] public float SicknessChance = 1f;

        /// <summary>最多升温多少摄氏度，升至正常体温时停止。</summary>
        [JsonProperty("warming")] public float Warming;

        /// <summary>吃一口掉多少耐久（0~1）。0.25 = 四口，0.34 ≈ 三口，1 = 一口吃完</summary>
        [JsonProperty("conditionPerUse")] public float ConditionPerUse = 0.5f;

        /// <summary>咀嚼音效名，原版食物都用 eatFlesh / eatCrunch</summary>
        [JsonProperty("sound")] public string Sound = "eatFlesh";

        /// <summary>角色吃完的反应：good / mediocre / bad / none</summary>
        [JsonProperty("reaction")] public string Reaction = "none";

        /// <summary>
        /// 按角色分别指定反应，下标 = <c>Body.charType</c>：0 = Exp、1 = Milky、2 = 沙丘。
        /// 填了就以这里为准，某项留空（""）则回落到上面的 reaction。
        /// 原版三个角色对同一样东西的反应本来就不一样（沙丘吃什么都更高兴）。
        /// </summary>
        [JsonProperty("reactionByChar")] public List<string> ReactionByChar;
    }

    internal sealed class BandagePack
    {
        [JsonProperty("effectiveness")] public float Effectiveness = 8f;
        [JsonProperty("skinHeal")] public float SkinHeal = 8f;
        [JsonProperty("bandageSlow")] public float BandageSlow = 18f;
        [JsonProperty("pain")] public float Pain = 40f;
        [JsonProperty("boneHeal")] public float BoneHeal = 5f;
        [JsonProperty("dislocation")] public float Dislocation = 5f;
        [JsonProperty("color")] public string Color;
        [JsonProperty("wrapSprite")] public string WrapSprite;
        [JsonProperty("wrapColor")] public string WrapColor;
    }

    internal sealed class SyringePack
    {
        [JsonProperty("capacity")] public float Capacity = 100f;
        [JsonProperty("autoFill")] public bool AutoFill;
        [JsonProperty("amountPerUse")] public float AmountPerUse = 100f;
        [JsonProperty("useAverageColor")] public bool UseAverageColor = true;
        [JsonProperty("color")] public string Color;
        [JsonProperty("contents")] public List<LiquidStackPack> Contents;
    }

    internal sealed class ToolPack
    {
        [JsonProperty("damage")] public float Damage = 25f;
        [JsonProperty("structuralDamage")] public float StructuralDamage = 25f;
        [JsonProperty("attackCooldownMult")] public float AttackCooldownMult = 0.66f;
        [JsonProperty("distance")] public float Distance = 2.5f;
        [JsonProperty("knockBack")] public float KnockBack = 270f;
        [JsonProperty("cooldown")] public float Cooldown = 0.35f;
        [JsonProperty("attackAnim")] public string AttackAnim = "SwingAnim";
        [JsonProperty("staminaUse")] public float StaminaUse = 0.5f;
        [JsonProperty("piercing")] public bool Piercing;
        [JsonProperty("metalMoreDamage")] public bool MetalMoreDamage;
        [JsonProperty("conditionLossOnHit")] public float ConditionLossOnHit = 0.02f;
        [JsonProperty("volume")] public float Volume = 0.5f;
        [JsonProperty("rotateAmount")] public float RotateAmount = 15.5f;
        [JsonProperty("swingSounds")] public string[] SwingSounds;
    }

    internal sealed class ContainerPack
    {
        [JsonProperty("capacity")] public float Capacity = 10f;
        [JsonProperty("maxWeightPerItem")] public float MaxWeightPerItem = 5f;
        [JsonProperty("encumbranceReduction")] public float EncumbranceReduction = 1f;
        [JsonProperty("itemsVisible")] public bool ItemsVisible;
        [JsonProperty("tagRestriction")] public string[] TagRestriction;
    }

    internal sealed class BatteryPack
    {
        [JsonProperty("maxCharge")] public float MaxCharge = 100f;
        [JsonProperty("startCharge")] public float StartCharge = -1f;
        [JsonProperty("preset")] public string Preset = "Medium";
        [JsonProperty("batteryType")] public string BatteryType = "mediumbattery";
        [JsonProperty("spawnWithBattery")] public bool SpawnWithBattery = true;
    }

    internal sealed class LightPack
    {
        [JsonProperty("intensity")] public float Intensity = 0.75f;
        [JsonProperty("color")] public string Color;
        [JsonProperty("outerRadius")] public float OuterRadius = 7.5f;
        [JsonProperty("innerRadius")] public float InnerRadius;
        [JsonProperty("falloff")] public float Falloff = 0.5f;
        [JsonProperty("offsetX")] public float OffsetX;
        [JsonProperty("offsetY")] public float OffsetY;
        [JsonProperty("enabled")] public bool Enabled = true;
    }

    internal sealed class LootPack
    {
        /// <summary>Corpse | MedicalCrate | FoodCrate | ContainerCrate | Trader1..3 | DropCapsule | CapsuleContainer | All</summary>
        [JsonProperty("pools")] public List<string> Pools;

        /// <summary>池内权重（可小数）。0 = 不进池</summary>
        [JsonProperty("spawnFrequency")] public float SpawnFrequency = 1f;

        /// <summary>每次来源结算时独立判定的概率，取值 0 到 1。</summary>
        [JsonProperty("directChances")] public Dictionary<string, float> DirectChances;

        /// <summary>每区块自然生成数量，0 = 不自然生成</summary>
        [JsonProperty("worldSpawnPerChunk")] public float WorldSpawnPerChunk;
    }

    internal sealed class RecipePack
    {
        /// <summary>Materials | Tools | Medicine | Utilities | Food</summary>
        [JsonProperty("category")] public string Category = "Materials";
        [JsonProperty("int")] public int Int;
        [JsonProperty("resultAmount")] public int ResultAmount = 1;
        [JsonProperty("resultCondition")] public float ResultCondition = 1f;
        [JsonProperty("ingredients")] public List<IngredientPack> Ingredients;
    }

    internal sealed class IngredientPack
    {
        /// <summary>指定物品 id；留空则用 quality</summary>
        [JsonProperty("id")] public string Id;

        /// <summary>品质要求，如 cutting / hammering / dressing</summary>
        [JsonProperty("quality")] public string Quality;

        [JsonProperty("minCondition")] public float MinCondition = 0.9f;
        [JsonProperty("destroy")] public bool Destroy = true;
        [JsonProperty("isLiquid")] public bool IsLiquid;
    }
}
