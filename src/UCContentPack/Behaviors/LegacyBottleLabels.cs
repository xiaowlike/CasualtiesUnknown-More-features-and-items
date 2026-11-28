using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace UCContentPack.Behaviors
{
    // 旧存档的瓶名可能还带来源后缀。界面只读取原来的玩家标签，改名时由原版写回纯文本。
    [HarmonyPatch]
    internal static class LegacyBottleLabels
    {
        private const string Suffix = "\u2063[ucb-source:";
        private const int IdLength = 32;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(Item), nameof(Item.fullName));
            yield return AccessTools.Method(typeof(PlayerCamera), nameof(PlayerCamera.OpenItemCustomizer));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source)
        {
            var field = AccessTools.Field(typeof(Item), nameof(Item.label));
            var readLabel = AccessTools.Method(typeof(LegacyBottleLabels), nameof(ReadLabel));
            foreach (var instruction in source)
            {
                if (instruction.LoadsField(field))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = readLabel;
                }
                yield return instruction;
            }
        }

        private static string ReadLabel(Item item)
        {
            if (item.id == PodPurchaseOrder.RetiredItemId || BatteryTransferClip.IsStateLabel(item.label))
            {
                return null;
            }

            string label = item.label;
            int index = label == null ? -1 : label.Length - Suffix.Length - IdLength - 1;
            if (index >= 0 && label[label.Length - 1] == ']' &&
                string.CompareOrdinal(label, index, Suffix, 0, Suffix.Length) == 0 &&
                Guid.TryParseExact(label.Substring(index + Suffix.Length, IdLength), "N", out _))
            {
                return label.Substring(0, index);
            }

            return label;
        }
    }
}
