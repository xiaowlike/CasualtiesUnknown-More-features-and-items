using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using CUCoreLib.Data;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    public sealed class BatteryTransferClip : MonoBehaviour, ICustomItemSetup
    {
        public const string Id = "ucb_battery_transfer_clip";
        internal const float UnitsPerSecond = 0.5f;
        private const string Channel = "ucb_transfer_clip_v102";
        private const string DragChannel = "ucb_transfer_clip_drag_v102";
        private const string LegacyMarker = "\u2063[ucbclip:";
        private const string StateMarker = "\u2063[ucbclip2:";

        internal sealed class Cell
        {
            [JsonProperty("i")] public string Id;
            [JsonProperty("c")] public float Charge;
            [JsonProperty("f", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Favorite;
            [JsonProperty("n", NullValueHandling = NullValueHandling.Ignore)] public string Label;
            [JsonProperty("s", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Swatch;

            internal static Cell FromItem(Item battery) => new Cell
            {
                Id = battery.id, Charge = Mathf.Clamp01(battery.condition), Favorite = battery.favourited,
                Label = string.IsNullOrEmpty(battery.label) ? null : battery.label, Swatch = battery.colorSwatch,
            };
        }

        private sealed class SocketState
        {
            [JsonProperty("a", NullValueHandling = NullValueHandling.Ignore)] public Cell Donor;
            [JsonProperty("b", NullValueHandling = NullValueHandling.Ignore)] public Cell Receiver;
            [JsonProperty("t", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Locked;

            public Cell At(int slot) => slot == 0 ? Donor : Receiver;
            public void Set(int slot, Cell cell)
            {
                if (slot == 0) Donor = cell;
                else Receiver = cell;
            }
        }

        private Item _item;
        private string _encoded;
        private SocketState _sockets = new SocketState();
        private float _tick;
        private int _legacyMask = -1;

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(DragChannel, packet =>
            {
                if (NetSync.IsClient && packet is JObject && PlayerCamera.main != null)
                    PlayerCamera.main.GetComponent<BatteryTransferPanel>()?.SyncDrag(
                        packet.Value<ushort?>("clip") ?? 0, packet.Value<int?>("drag") ?? 0,
                        packet.Value<ushort?>("battery") ?? 0);
            });
            NetSync.Register(Channel, (body, packet) =>
            {
                Item clip = MainHand(body);
                if (clip == null || clip.id != Id || !body.conscious ||
                    !NetSync.TryGetItemId(clip, out ushort clipId) || packet.Value<int?>("clip") != clipId)
                    return;
                var state = clip.GetComponent<BatteryTransferClip>();
                if (state == null) return;
                int slot = packet.Value<int?>("slot") ?? -1;
                string operation = packet.Value<string>("op");
                if (operation == "drag")
                {
                    if (!NetSync.TryGetId(body, out uint player)) return;
                    int drag = packet.Value<int?>("drag") ?? 0;
                    if (drag <= 0) return;
                    Item battery = state.Extract(body, slot);
                    Plugin.Instance.StartCoroutine(PublishDrag(player, clipId, drag, battery));
                    return;
                }

                var batteryId = packet.Value<ushort?>("battery") ?? 0;
                NetSync.TryGetNetworkItem(batteryId, out Item input);
                state.Operate(body, operation, slot, input);
            });
        }

        private static IEnumerator PublishDrag(uint player, ushort clip, int drag, Item battery)
        {
            ushort id = 0;
            float deadline = Time.unscaledTime + 2f;
            while (battery != null && !NetSync.TryGetItemId(battery, out id) && Time.unscaledTime < deadline)
                yield return null;
            MultiplayerApi.SendToClient(player, DragChannel, new JObject
            {
                ["clip"] = clip, ["drag"] = drag, ["battery"] = id,
            });
        }

        public void OnSetup(CustomItemInfo info)
        {
            info.usable = true;
            info.usableOnLimb = false;
            info.useAction = (_, _) => { };
        }

        private void Awake() => _item = GetComponent<Item>();

        internal static void Use(PlayerCamera camera, Item item)
        {
            if (camera == null) return;
            if (MainHand(camera.body) != item)
            {
                camera.DoAlert("请拿在主手使用");
                return;
            }
            BatteryTransferPanel.Open(camera, item);
        }

        internal static Item MainHand(Body body) =>
            body != null && body.slots != null && body.handSlot >= 0 && body.handSlot < body.slots.Length &&
            body.slots[body.handSlot]?.isHand == true ? body.GetItem(body.handSlot) : null;

        internal static float Capacity(string id)
        {
            if ((id == "smallbattery" || id == "mediumbattery" || id == "largebattery") &&
                Item.GlobalItems != null && Item.GlobalItems.TryGetValue(id, out ItemInfo info) && info is BatteryInfo battery)
                return battery.maxCharge;
            return 0f;
        }

        internal static bool IsStateLabel(string label) =>
            label != null && (label.StartsWith(StateMarker, StringComparison.Ordinal) ||
                label.StartsWith(LegacyMarker, StringComparison.Ordinal));

        private SocketState Read()
        {
            string label = _item.label;
            if (string.Equals(label, _encoded, StringComparison.Ordinal)) return _sockets;
            _encoded = label;
            _sockets = new SocketState();
            if (label == null || !label.StartsWith(StateMarker, StringComparison.Ordinal)) return _sockets;
            try
            {
                _sockets = JsonConvert.DeserializeObject<SocketState>(label.Substring(StateMarker.Length)) ?? _sockets;
                if (Capacity(_sockets.Donor?.Id) <= 0f) _sockets.Donor = null;
                if (Capacity(_sockets.Receiver?.Id) <= 0f) _sockets.Receiver = null;
                _sockets.Locked &= _sockets.Donor != null && _sockets.Receiver != null;
            }
            catch (JsonException) { }
            return _sockets;
        }

        private void Store()
        {
            _encoded = _sockets.Donor == null && _sockets.Receiver == null
                ? "" : StateMarker + JsonConvert.SerializeObject(_sockets);
            _item.label = _encoded;
        }

        internal static Cell PanelCell(Item clip, int slot) =>
            clip != null ? clip.GetComponent<BatteryTransferClip>()?.Read().At(slot) : null;

        internal static bool PanelLocked(Item clip) =>
            clip != null && clip.GetComponent<BatteryTransferClip>()?.Read().Locked == true;

        internal static bool CanStart(Item clip) =>
            !PanelLocked(clip) && PanelCell(clip, 0)?.Charge > 0f && PanelCell(clip, 1)?.Charge < 1f;

        internal static bool Request(Body body, Item clip, string operation, int slot = -1,
            Item battery = null, int drag = 0)
        {
            if (clip == null || MainHand(body) != clip) return false;
            if (!NetSync.IsClient)
                return clip.GetComponent<BatteryTransferClip>()?.Operate(body, operation, slot, battery) == true;
            if (!NetSync.TryGetItemId(clip, out ushort clipId)) return false;
            ushort batteryId = 0;
            if (battery != null && !NetSync.TryGetItemId(battery, out batteryId)) return false;
            return MultiplayerApi.SendToServer(Channel, new JObject
            {
                ["clip"] = clipId, ["op"] = operation, ["slot"] = slot, ["battery"] = batteryId, ["drag"] = drag,
            });
        }

        private bool Operate(Body body, string operation, int slot, Item battery)
        {
            if (!body.conscious || MainHand(body) != _item) return false;
            var sockets = Read();
            if (operation == "start")
            {
                if (!CanStart(_item)) return false;
                sockets.Locked = true;
                _tick = 0f;
                Store();
                return true;
            }
            if (slot < 0 || slot > 1) return false;
            if (operation != "load" || sockets.Locked || sockets.At(slot) != null ||
                Capacity(battery?.id) <= 0f || !battery.gameObject.activeInHierarchy ||
                (!battery.transform.IsChildOf(body.transform) &&
                    (battery.transform.parent != null || !body.DoPickupCheck(battery, true))))
                return false;

            sockets.Set(slot, Cell.FromItem(battery));
            Store();
            // A second request can arrive before Unity processes Destroy at the end of the frame.
            battery.gameObject.SetActive(false);
            Destroy(battery.gameObject);
            return true;
        }

        internal Item Extract(Body body, int slot)
        {
            if (NetSync.IsClient || body == null || !body.conscious || MainHand(body) != _item ||
                slot < 0 || slot > 1) return null;
            var sockets = Read();
            var cell = sockets.At(slot);
            if (cell == null) return null;
            var prefab = Resources.Load<GameObject>(cell.Id);
            if (prefab == null || !prefab.TryGetComponent<Item>(out _)) return null;
            var battery = Instantiate(prefab, body.transform.position, Quaternion.identity).GetComponent<Item>();
            battery.condition = cell.Charge;
            battery.favourited = cell.Favorite;
            battery.label = cell.Label ?? "";
            battery.colorSwatch = cell.Swatch;
            sockets.Set(slot, null);
            sockets.Locked = false;
            _tick = 0f;
            Store();
            return battery;
        }

        private void Update()
        {
            if (NetSync.IsClient || _item == null) return;
            var sockets = Read();
            if (!sockets.Locked || sockets.Donor.Charge <= 0f || sockets.Receiver.Charge >= 1f) return;
            _tick += Time.deltaTime;
            if (_tick < 0.2f) return;
            if (TransferStep(sockets.Donor, sockets.Receiver, _tick * UnitsPerSecond)) Store();
            _tick = 0f;
        }

        internal static bool TransferStep(Cell donor, Cell receiver, float step)
        {
            float source = Capacity(donor?.Id), destination = Capacity(receiver?.Id);
            if (source <= 0f || destination <= 0f || donor == receiver ||
                !(donor.Charge > 0f) || !(receiver.Charge < 1f) || !(step > 0f)) return false;
            float available = donor.Charge * source;
            float room = (1f - receiver.Charge) * destination;
            float spent = Mathf.Min(step, Mathf.Min(available, room));
            donor.Charge = spent >= available ? 0f : donor.Charge - spent / source;
            receiver.Charge = spent >= room ? 1f : receiver.Charge + spent / destination;
            return true;
        }

        internal bool ImportLegacyBattery(Item battery)
        {
            if (Capacity(battery?.id) <= 0f) return false;
            if (_legacyMask < 0)
            {
                string label = _item.label;
                if (label == null || !label.StartsWith(LegacyMarker, StringComparison.Ordinal) ||
                    label.Length != LegacyMarker.Length + 2 || label[label.Length - 1] != ']' ||
                    label[LegacyMarker.Length] < '0' || label[LegacyMarker.Length] > '7')
                    return false;
                _legacyMask = label[LegacyMarker.Length] - '0';
            }

            var sockets = Read();
            int slot = (_legacyMask & 1) != 0 && sockets.Donor == null ? 0 :
                (_legacyMask & 2) != 0 && sockets.Receiver == null ? 1 : -1;
            if (slot < 0) return false;
            sockets.Set(slot, Cell.FromItem(battery));
            sockets.Locked = (_legacyMask & 4) != 0 && sockets.Donor != null && sockets.Receiver != null;
            Store();
            Destroy(battery.gameObject);
            return true;
        }
    }

    [HarmonyPatch(typeof(SaveSystem), "TryLoadGame")]
    internal static class BatteryClipSaveMigration
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var load = AccessTools.Method(typeof(Container), nameof(Container.LoadItem));
            var restore = AccessTools.Method(typeof(BatteryClipSaveMigration), nameof(RestoreChild));
            var codes = new List<CodeInstruction>(instructions);
            for (int i = 2; i < codes.Count; i++)
            {
                if (!codes[i].Calls(load) || !(codes[i - 2].operand is MethodInfo get) ||
                    get.Name != "GetComponent" || !get.IsGenericMethod ||
                    get.GetGenericArguments()[0] != typeof(Container)) continue;
                // Keep the parent Item on the stack so a legacy clip can restore its sockets without a Container.
                codes[i - 2].opcode = OpCodes.Nop;
                codes[i - 2].operand = null;
                codes[i].opcode = OpCodes.Call;
                codes[i].operand = restore;
            }
            return codes;
        }

        private static void RestoreChild(Item parent, Item child)
        {
            if (parent != null && parent.GetComponent<BatteryTransferClip>()?.ImportLegacyBattery(child) == true) return;
            if (parent != null && parent.TryGetComponent<Container>(out var container)) container.LoadItem(child);
        }
    }

    [HarmonyPatch(typeof(Item), "get_totalWeight")]
    internal static class BatteryClipWeightPatch
    {
        private static void Postfix(Item __instance, ref float __result)
        {
            if (__instance.id != BatteryTransferClip.Id) return;
            for (int i = 0; i < 2; i++)
            {
                var cell = BatteryTransferClip.PanelCell(__instance, i);
                if (cell != null) __result += Item.GetItem(cell.Id).weight;
            }
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.OpenItemCustomizer))]
    internal static class BatteryClipLabelGuard
    {
        private static bool Prefix(Item item) => item == null || item.id != BatteryTransferClip.Id;
    }
}
