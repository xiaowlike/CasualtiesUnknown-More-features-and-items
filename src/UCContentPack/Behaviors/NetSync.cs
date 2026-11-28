using System;
using System.Reflection;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class NetSync
    {
        private const string BathChannel = "ucb_v75_bath";
        private const string BathPoseChannel = "ucb_v75_bath_pose";
        private const string TotemChannel = "ucb_v75_totem_self_destruct";

        private delegate bool FindPlayerBody(uint id, out Body body);
        private delegate bool FindPlayerId(Body body, out uint id);
        private delegate void RegisterWithSender(string channel, Func<uint, JToken, JToken> handler);

        private static FindPlayerBody findBody;
        private static FindPlayerId findId;
        private static RegisterWithSender register;
        private static MethodInfo findItemSync;
        private static MethodInfo writeObjectState;
        private static PropertyInfo itemSyncId;
        private static FieldInfo itemId;
        private static ConstructorInfo networkItemKey;
        private static MethodInfo findNetworkItem;
        private static PropertyInfo networkItem;

        internal static bool IsClient => MultiplayerApi.IsRunning && MultiplayerApi.IsClient && !MultiplayerApi.IsServer;
        internal static bool IsHost => MultiplayerApi.IsRunning && MultiplayerApi.IsServer;

        internal static void EnsureInstalled()
        {
            // CUCoreLib 1.1 的公开处理器缺发送者身份。这三个绑定集中在这里。
            var api = typeof(MultiplayerApi);
            var bridge = api.Assembly.GetType("CUCoreLib.Networking.MultiplayerBridge", throwOnError: true);
            findBody = (FindPlayerBody)AccessTools.Method(api, "TryGetBodyFromClientId").CreateDelegate(typeof(FindPlayerBody));
            findId = (FindPlayerId)AccessTools.Method(api, "TryGetClientIdFromBody").CreateDelegate(typeof(FindPlayerId));
            register = (RegisterWithSender)AccessTools.Method(bridge, "RegisterServerHandler",
                new[] { typeof(string), typeof(Func<uint, JToken, JToken>) }).CreateDelegate(typeof(RegisterWithSender));

            Register(BathChannel, HandleBath);
            Register(TotemChannel, (sender, _) => TotemDriverB.TryTrigger(sender, "自爆按钮"));
            MultiplayerApi.RegisterClientHandler(BathPoseChannel, HandleBathPose);
            Plugin.Log?.LogInfo("[联机] 玩家 ID 同步已注册。");
        }

        internal static void Register(string channel, Action<Body, JToken> handler)
        {
            if (register == null)
            {
                return;
            }

            register(channel, (senderId, token) =>
            {
                if (IsHost && token is JObject && TryGetBody(senderId, out var sender))
                {
                    handler(sender, token);
                }

                return null;
            });
        }

        internal static bool TryGetId(Body body, out uint id)
        {
            id = 0;
            return body != null && findId != null && findId(body, out id);
        }

        internal static bool TryGetBody(uint id, out Body body)
        {
            body = null;
            return findBody != null && findBody(id, out body) && body != null;
        }

        internal static Body ReadTarget(JToken token)
        {
            var id = token.Value<uint?>("target");
            return id.HasValue && TryGetBody(id.Value, out var body) ? body : null;
        }

        private static float ReadSeconds(JToken token)
        {
            float seconds = token.Value<float?>("dt") ?? 0f;
            return seconds > 0f && seconds <= 1f ? seconds : 0f;
        }

        internal static bool CanReachTarget(Body actor, Body target)
        {
            return actor != null && actor.conscious && target != null && target.alive &&
                (actor == target || Vector2.Distance(actor.transform.position, target.transform.position) <= 9f);
        }

        internal static bool TryGetItemId(Item item, out ushort id)
        {
            id = 0;
            if (!TryGetItemSync(item, out var sync) || itemId == null) return false;
            id = Convert.ToUInt16(itemId.GetValue(itemSyncId.GetValue(sync)));
            return id != 0;
        }

        internal static void PublishItemState(Item item)
        {
            if (!IsHost || !TryGetItemSync(item, out var sync)) return;
            writeObjectState ??= AccessTools.Method(sync.GetType(), "WriteObjectIntoPacket", Type.EmptyTypes);
            writeObjectState?.Invoke(sync, null);
        }

        internal static bool TryGetItemSync(Item item, out object sync)
        {
            sync = null;
            if (item == null)
            {
                return false;
            }

            if (findItemSync == null)
            {
                var type = MultiplayerApi.ResolveKrokMpType("Together.ItemSync");
                findItemSync = type?.GetMethod("TryGetSyncInfo", BindingFlags.Public | BindingFlags.Static);
                if (findItemSync == null)
                {
                    return false;
                }

                var infoType = findItemSync.GetParameters()[1].ParameterType.GetElementType();
                itemSyncId = infoType?.GetProperty("syncId");
                itemId = itemSyncId?.PropertyType.GetField("id");
            }

            object[] args = { item, null };
            if (!(bool)findItemSync.Invoke(null, args) || args[1] == null)
            {
                return false;
            }

            sync = args[1];
            return true;
        }

        internal static bool TryGetNetworkItem(ushort id, out Item item)
        {
            item = null;
            if (id == 0 || !MultiplayerApi.IsRunning)
            {
                return false;
            }

            if (findNetworkItem == null)
            {
                var key = MultiplayerApi.ResolveKrokMpType("Together.knetid");
                var info = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
                var sync = MultiplayerApi.ResolveKrokMpType("Together.ItemSync");
                if (key == null || info == null || sync == null)
                {
                    return false;
                }
                networkItemKey = AccessTools.Constructor(key, new[] { typeof(ushort) });
                networkItem = AccessTools.Property(info, "item");
                findNetworkItem = AccessTools.Method(sync, "TryGetItemSyncInfo", new[] { key, info.MakeByRefType() });
            }

            if (networkItemKey == null || findNetworkItem == null || networkItem == null)
            {
                return false;
            }
            object[] args = { networkItemKey.Invoke(new object[] { id }), null };
            if (findNetworkItem.Invoke(null, args) is bool found && found && args[1] != null)
            {
                item = networkItem.GetValue(args[1]) as Item;
            }
            return item != null;
        }

        internal static bool RequestTotemForSelfDestruct()
        {
            return MultiplayerApi.SendToServer(TotemChannel, new JObject());
        }

        internal static bool ReportBath(int slot, ushort item, float seconds, bool active)
        {
            return MultiplayerApi.SendToServer(BathChannel, new JObject
            {
                ["slot"] = slot, ["item"] = (int)item, ["dt"] = seconds, ["active"] = active
            });
        }

        private static void HandleBath(Body sender, JToken token)
        {
            int slot = token.Value<int?>("slot") ?? -1;
            ushort id = token.Value<ushort?>("item") ?? 0;
            bool active = token.Value<bool?>("active") ?? false;
            if (sender.slots == null || slot < 0 || slot >= sender.slots.Length || sender.slots[slot]?.isHand != true)
            {
                return;
            }

            Item item = sender.GetItem(slot);
            if (id == 0 || !TryGetItemId(item, out ushort found) || found != id ||
                !item.TryGetComponent<WaterContainerItem>(out var container) || !sender.conscious)
            {
                if (!active)
                {
                    SetBathPose(sender, slot, false);
                }
                return;
            }

            float seconds = ReadSeconds(token);
            if (seconds > 0f && container.CurrentTotal > 0.01f)
            {
                BathPourDriver.ApplyPour(sender, container, BathFeature.DominantLiquid(container), seconds);
            }

            SetBathPose(sender, slot, active && container.CurrentTotal > 0.01f);
        }

        internal static void SetBathPose(Body body, int slot, bool active)
        {
            if (!IsHost || !TryGetId(body, out uint id))
            {
                return;
            }

            BathPourDriver.SetRemotePose(body, slot, active);
            MultiplayerApi.Broadcast(BathPoseChannel,
                new JObject { ["target"] = id, ["slot"] = slot, ["active"] = active });
        }

        private static void HandleBathPose(JToken token)
        {
            if (IsClient && token != null)
            {
                BathPourDriver.SetRemotePose(ReadTarget(token), token.Value<int>("slot"), token.Value<bool>("active"));
            }
        }
    }
}
