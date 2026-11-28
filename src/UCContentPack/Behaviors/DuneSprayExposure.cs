using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class DuneSprayExposure
    {
        private const float RecoveryDelay = 5f;
        private const string Channel = "ucb_spray_dune_v135";
        private static readonly ConditionalWeakTable<Body, Exposure> Exposures = new();

        private sealed class Exposure
        {
            internal WorldGeneration World;
            internal float RecoverAt;
            internal float InMistThrough;
            internal float NextSync;
            public Exposure() { }
        }

        internal static void Install() => MultiplayerApi.RegisterClientHandler(Channel, ReceiveTouch);

        private static Exposure Mark(Body body, float now, float contactGrace)
        {
            var exposure = Exposures.GetOrCreateValue(body);
            if (exposure.World != WorldGeneration.world || now >= exposure.RecoverAt) exposure.NextSync = 0f;
            exposure.World = WorldGeneration.world;
            exposure.RecoverAt = now + RecoveryDelay;
            exposure.InMistThrough = now + contactGrace;
            return exposure;
        }

        internal static void Touch(Body body, float now, int ticks)
        {
            Exposure exposure = Mark(body, now, 1.5f * Time.fixedDeltaTime);
            if (ticks > 0)
            {
                float dose = 0.1f * ticks;
                body.venomTotal = Mathf.Min(100f, body.venomTotal + dose);
                body.venomCurrent = Mathf.Min(100f, body.venomCurrent + dose);
                body.sicknessAmount = Mathf.Min(100f, body.sicknessAmount + 0.2f * ticks);
                body.consciousness = Mathf.Max(0f, body.consciousness - 0.2f * ticks);
            }

            if (!NetSync.IsHost) return;
            if (NetSync.TryGetId(body, out uint id) && (ticks > 0 || now >= exposure.NextSync))
            {
                // Notify the owning client before it runs another physiology update.
                MultiplayerApi.SendToClient(id, Channel, new JObject
                {
                    ["venomTotal"] = body.venomTotal, ["venomCurrent"] = body.venomCurrent,
                    ["sickness"] = body.sicknessAmount, ["consciousness"] = body.consciousness,
                });
                exposure.NextSync = now + 0.1f;
            }
            if (ticks > 0) BoomerangNetwork.SendHealth(body);
        }

        private static void ReceiveTouch(JToken token)
        {
            Body body = PlayerCamera.main?.body;
            if (!NetSync.IsClient || !(token is JObject) || body == null || body.charType != 2 || !body.alive) return;
            Mark(body, Time.time, 0.16f);
            body.venomTotal = token.Value<float?>("venomTotal") ?? body.venomTotal;
            body.venomCurrent = token.Value<float?>("venomCurrent") ?? body.venomCurrent;
            body.sicknessAmount = token.Value<float?>("sickness") ?? body.sicknessAmount;
            body.consciousness = token.Value<float?>("consciousness") ?? body.consciousness;
        }

        private static bool SuppressRecovery(Body body) => body.charType == 2 && Exposures.TryGetValue(body, out var exposure) &&
            exposure.World == WorldGeneration.world && Time.time < exposure.RecoverAt;

        private static float ConstrainRise(float rate, Body body) => SuppressRecovery(body) ? 0f : rate;

        private static void ResetNausea(Body body, float value)
        {
            if (!SuppressRecovery(body)) body.sicknessAmount = value;
        }

        private static float ConstrainNauseaDecay(float rate, Body body) =>
            SuppressRecovery(body) && Exposures.TryGetValue(body, out var exposure) && Time.time <= exposure.InMistThrough ? 0f : rate;

        [HarmonyPatch(typeof(Body), "HandleBody")]
        private static class BodyPhysiologyPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = new List<CodeInstruction>(instructions);
                var rise = AccessTools.Field(typeof(Body), "consciousnessRiseRate");
                var nausea = AccessTools.Field(typeof(Body), nameof(Body.sicknessAmount));
                for (int i = 0; i < code.Count; i++)
                {
                    CodeInstruction op = code[i];
                    if (op.LoadsField(rise))
                    {
                        yield return op;
                        yield return new CodeInstruction(OpCodes.Ldarg_0);
                        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DuneSprayExposure), nameof(ConstrainRise)));
                    }
                    else if (i > 0 && op.StoresField(nausea) && code[i - 1].opcode == OpCodes.Ldc_R4 && (float)code[i - 1].operand == 0f)
                    {
                        op.opcode = OpCodes.Call;
                        op.operand = AccessTools.Method(typeof(DuneSprayExposure), nameof(ResetNausea));
                        yield return op;
                    }
                    else if (i >= 2 && op.opcode == OpCodes.Ldc_R4 && (float)op.operand == 0.06f && code[i - 2].LoadsField(nausea))
                    {
                        yield return op;
                        yield return new CodeInstruction(OpCodes.Ldarg_0);
                        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DuneSprayExposure), nameof(ConstrainNauseaDecay)));
                    }
                    else yield return op;
                }
            }
        }
    }
}
