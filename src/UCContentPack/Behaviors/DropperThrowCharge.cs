using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(PlayerCamera), "HandleInput")]
    internal static class DropperThrowCharge
    {
        private const float NativeRate = 0.8f;
        internal const float DropThreshold = 0.15f;
        private const float FullCharge = 0.5f;
        private const float FullChargeSeconds = 1.6f;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var heldTime = AccessTools.Field(typeof(PlayerCamera), "timeHeldThrow");
            var deltaTime = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            var advance = AccessTools.Method(typeof(DropperThrowCharge), nameof(Advance));
            for (int i = 0; i + 5 < code.Count; i++)
            {
                if (!code[i].LoadsField(heldTime) || !code[i + 1].Calls(deltaTime) ||
                    code[i + 2].opcode != OpCodes.Ldc_R4 || !Equals(code[i + 2].operand, NativeRate) ||
                    code[i + 3].opcode != OpCodes.Mul || code[i + 4].opcode != OpCodes.Add ||
                    !code[i + 5].StoresField(heldTime)) continue;

                code[i + 1].opcode = OpCodes.Ldarg_0;
                code[i + 1].operand = null;
                code[i + 2].opcode = OpCodes.Call;
                code[i + 2].operand = advance;
                code[i + 3].opcode = OpCodes.Nop;
                code[i + 4].opcode = OpCodes.Nop;
                return code;
            }
            Plugin.Log?.LogWarning("[下坠物] 无法接入原版投掷蓄力计时。");
            return code;
        }

        private static float Advance(float previous, PlayerCamera camera)
        {
            Body body = camera.body;
            Item held = body != null ? TetherHandRelease.HandItem(body, body.handSlot) : null;
            if (held == null || !StalactiteFeature.TryGetByItemId(held.id, out _))
                return previous + Time.deltaTime * NativeRate;
            return AdvanceDropper(previous, Time.unscaledDeltaTime);
        }

        internal static float AdvanceDropper(float previous, float seconds)
        {
            // Keep the stock tap-to-drop window; extend the charge from the first throw to full power.
            float tapSeconds = Mathf.Clamp((DropThreshold - previous) / NativeRate, 0f, seconds);
            const float chargeRate = (FullCharge - DropThreshold) / (FullChargeSeconds - DropThreshold / NativeRate);
            return Mathf.Min(FullCharge, previous + tapSeconds * NativeRate + (seconds - tapSeconds) * chargeRate);
        }
    }
}
