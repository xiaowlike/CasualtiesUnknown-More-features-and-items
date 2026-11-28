using System.Collections.Generic;
using System.Reflection.Emit;
using CUCoreLib.Data;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    public sealed class SprayBottle : ICustomItemSetup
    {
        internal const string Id = "ucb_insect_spray";
        internal const string VanillaSprayer = "spraybottle";
        internal const string VanillaDisinfectant = "disinfectant";
        private const float DoseMl = 2f;
        private const float WeightPerMl = 0.001f;
        private const string UseChannel = "ucb_spray_use_v141";
        private const string MistChannel = "ucb_spray_mist_v141";
        private const string SpraySound = "spray";

        public void OnSetup(CustomItemInfo info)
        {
            info.usable = true;
            info.usableWithLMB = true;
            info.autoAttack = false;
            info.useAction = Use;
            info.AddSpawnComponent(typeof(SprayHoldPose));
        }

        internal static void Install()
        {
            EnableVanillaLeftClick();
            Plugin.Instance.gameObject.AddComponent<RepellentClouds>();
            NetSync.Register(UseChannel, ReceiveUse);
            MultiplayerApi.RegisterClientHandler(MistChannel, ReceiveMist);
            DuneSprayExposure.Install();
        }

        internal static bool IsVanillaSprayer(string id) => id == VanillaSprayer || id == VanillaDisinfectant;

        private static bool CanSpray(Item item) => item != null && (item.id == Id || IsVanillaSprayer(item.id));

        private static void EnableVanillaLeftClick()
        {
            if (Item.GlobalItems == null) return;
            EnableLeftClick(VanillaSprayer);
            EnableLeftClick(VanillaDisinfectant);
        }

        private static void EnableLeftClick(string id)
        {
            if (!Item.GlobalItems.TryGetValue(id, out ItemInfo info)) return;
            // UseItemInHand handles the world spray. Keep the native inventory and limb-use callbacks.
            info.usableWithLMB = true;
            info.autoAttack = false;
        }

        private static void Use(Body body, Item item)
        {
            if (body == null || !body.conscious || item == null ||
                TetherHandRelease.HandItem(body, body.handSlot) != item) return;

            Vector2? target = AimPoint(body);

            if (NetSync.IsClient)
            {
                if (PlayerCamera.main?.body == body && NetSync.TryGetItemId(item, out ushort id))
                {
                    var request = new JObject { ["item"] = id, ["slot"] = body.handSlot };
                    WriteTarget(request, target);
                    MultiplayerApi.SendToServer(UseChannel, request);
                }
                return;
            }

            Spray(body, body.handSlot, item, target);
        }

        internal static Vector2? AimPoint(Body body)
        {
            // PlayerCamera.HandleInput stores the native cursor projection in targetLookPos, including for gun aim.
            Vector2 point = body.targetLookPos;
            return ValidPoint(point) && (point != Vector2.zero || Camera.main != null) ? point : (Vector2?)null;
        }

        private static void ReceiveUse(Body body, JToken packet)
        {
            if (!body.conscious) return;

            int slot = packet.Value<int?>("slot") ?? -1;
            ushort expectedId = packet.Value<ushort?>("item") ?? 0;
            Item item = TetherHandRelease.HandItem(body, slot);
            if (expectedId == 0 || !CanSpray(item) ||
                !NetSync.TryGetItemId(item, out ushort currentId) || currentId != expectedId) return;

            Spray(body, slot, item, ReadTarget(packet));
        }

        private static void Spray(Body body, int slot, Item item, Vector2? target)
        {
            if (!TryDrain(item, out Color32 liquid, out bool repellent)) return;

            var shot = SprayHoldPose.AimForUse(body, slot, item, target);
            var renderer = item.GetComponent<SpriteRenderer>();
            int sortingLayer = renderer != null ? renderer.sortingLayerID : 0;
            int sortingOrder = renderer != null ? renderer.sortingOrder + 1 : 1;
            int seed = SprayPlume.NewSeed();
            var plume = new SprayPlume(shot.Origin, shot.Direction, seed);
            if (repellent) RepellentClouds.Add(plume);
            SprayMistView.Show(plume, liquid, sortingLayer, sortingOrder);
            Sound.Play(SpraySound, shot.Origin);
            if (NetSync.IsHost)
            {
                NetSync.TryGetItemId(item, out ushort id);
                var mist = new JObject
                {
                    ["x"] = shot.Origin.x, ["y"] = shot.Origin.y, ["dx"] = shot.Direction.x, ["dy"] = shot.Direction.y,
                    ["r"] = liquid.r, ["g"] = liquid.g, ["b"] = liquid.b,
                    ["layer"] = sortingLayer, ["order"] = sortingOrder, ["item"] = id, ["seed"] = seed,
                };
                WriteTarget(mist, target);
                MultiplayerApi.Broadcast(MistChannel, mist);
            }
        }

        internal static bool TryDrain(Item item, out Color32 liquid, out bool repellent)
        {
            liquid = default;
            repellent = false;
            if (item == null || !item.TryGetComponent<WaterContainerItem>(out var container) ||
                container.CurrentTotal <= 0f) return false;

            liquid = container.AverageColor();
            repellent = container.AmountOf(InsectRepellent.Id) > 0f;
            // The same proportional drain used by vanilla preserves a mixed liquid's composition.
            container.Drain(container.CalculateDrain(DoseMl));
            return true;
        }

        private static Vector2 ReadDirection(JToken packet) => new Vector2(
            packet.Value<float?>("dx") ?? 0f, packet.Value<float?>("dy") ?? 0f);

        private static bool ValidDirection(Vector2 direction) =>
            direction.sqrMagnitude > 0.0001f && direction.sqrMagnitude < float.PositiveInfinity;

        private static bool ValidPoint(Vector2 point) => point.sqrMagnitude < float.PositiveInfinity;

        private static Vector2? ReadTarget(JToken packet)
        {
            Vector2 target = new Vector2(packet.Value<float?>("tx") ?? float.NaN, packet.Value<float?>("ty") ?? float.NaN);
            return ValidPoint(target) ? target : (Vector2?)null;
        }

        private static void WriteTarget(JObject packet, Vector2? target)
        {
            if (!target.HasValue) return;
            packet["tx"] = target.Value.x;
            packet["ty"] = target.Value.y;
        }

        private static void ReceiveMist(JToken packet)
        {
            if (!NetSync.IsClient || !(packet is JObject)) return;
            Vector2 direction = ReadDirection(packet);
            if (!ValidDirection(direction)) return;

            ushort id = packet.Value<ushort?>("item") ?? 0;
            if (NetSync.TryGetNetworkItem(id, out Item bottle) && bottle.TryGetComponent<SprayHoldPose>(out var hold))
                hold.RecordShot(direction.normalized, ReadTarget(packet));

            var plume = new SprayPlume(new Vector2(packet.Value<float>("x"), packet.Value<float>("y")), direction.normalized,
                packet.Value<int?>("seed") ?? 1);
            SprayMistView.Show(plume,
                new Color32(packet.Value<byte>("r"), packet.Value<byte>("g"), packet.Value<byte>("b"), 255),
                packet.Value<int>("layer"), packet.Value<int>("order"));
            Sound.Play(SpraySound, plume.Origin);
        }

        [HarmonyPatch(typeof(Item), "SetupItems")]
        private static class VanillaSprayerDataPatch
        {
            private static void Postfix() => EnableVanillaLeftClick();
        }

        [HarmonyPatch(typeof(Item), "Start")]
        private static class VanillaSprayerPosePatch
        {
            private static void Postfix(Item __instance)
            {
                if (IsVanillaSprayer(__instance.id) && !__instance.TryGetComponent<SprayHoldPose>(out _))
                    __instance.gameObject.AddComponent<SprayHoldPose>();
            }
        }

        [HarmonyPatch(typeof(Body), nameof(Body.UseItemInHand))]
        private static class HeldSprayPatch
        {
            [HarmonyPrefix]
            [HarmonyBefore("CasualtiesMP")]
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(Body __instance)
            {
                Item item = TetherHandRelease.HandItem(__instance, __instance.handSlot);
                if (!CanSpray(item) || (item.id == Id && !NetSync.IsClient)) return true;

                // Vanilla bottles have no native world-use callback. Clients also use the dedicated spray request.
                Use(__instance, item);
                return false;
            }
        }

        [HarmonyPatch(typeof(Item), "get_totalWeight")]
        private static class LiquidWeightPatch
        {
            private static void Postfix(Item __instance, ref float __result)
            {
                if (__instance.id == Id && __instance.TryGetComponent<WaterContainerItem>(out var container))
                    __result += container.CurrentTotal * WeightPerMl;
            }
        }

        [HarmonyPatch(typeof(ItemInfo), nameof(ItemInfo.GetValue))]
        private static class EmptyValuePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var condition = AccessTools.Field(typeof(Item), nameof(Item.condition));
                foreach (var instruction in instructions)
                {
                    if (instruction.LoadsField(condition))
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(EmptyValuePatch), nameof(ValueCondition));
                    }
                    yield return instruction;
                }
            }

            // Keep the vanilla liquid pricing and rounding. Fill level does not depreciate this bottle.
            private static float ValueCondition(Item item) => item.id == Id ? 1f : item.condition;
        }
    }
}
