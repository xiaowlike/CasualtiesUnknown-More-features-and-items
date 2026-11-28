using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class FieldEquipment
    {
        private const string NoticeChannel = "ucb_field_equipment_notice";

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(NoticeChannel, packet =>
            {
                if (NetSync.IsClient && packet is JObject && packet.Value<string>("text") is string text)
                    PlayerCamera.main?.DoAlert(text);
            });
            BatteryTransferClip.Install();
            ToolTether.Install();
            PodPurchaseOrder.Install();
            ConsoleCommandRegistry.Register("ucbkit", "测试用：生成工具系绳与电池转存夹", delegate { SpawnKit(); });
        }

        internal static void Tell(Body target, string text)
        {
            if (target == null) return;
            if (PlayerCamera.main != null && PlayerCamera.main.body == target)
                PlayerCamera.main.DoAlert(text);
            else if (NetSync.IsHost && NetSync.TryGetId(target, out uint id))
                MultiplayerApi.SendToClient(id, NoticeChannel, new JObject { ["text"] = text });
        }

        private static void SpawnKit()
        {
            var cam = PlayerCamera.main;
            if (cam == null || cam.body == null || NetSync.IsClient) return;
            Vector3 position = cam.body.transform.position;
            Utils.Create(ToolTether.Id, position + new Vector3(0.6f, 0.5f), 1f);
            Utils.Create(BatteryTransferClip.Id, position + new Vector3(-0.6f, 0.5f), 1f);
        }
    }
}
