using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using CUCoreLib.Saving;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UCContentPack.Behaviors
{
    internal static class PodPurchaseOrder
    {
        internal const string RetiredItemId = "ucb_pod_purchase_order";
        private const string Channel = "ucb_pod_order_v119";
        private const string EventChannel = "ucb_pod_order_event_v119";
        private const float FirstMeetDistance = 6f;
        private const float FirstMeetPodHealth = 200f;
        private const float NetworkApproachInterval = 0.2f;
        private const int RewardBonus = 5;
        internal const float Reputation = 20f;
        private static readonly ConditionalWeakTable<TraderScript, PendingGreeting> Scheduled = new();
        private static readonly ConditionalWeakTable<TraderScript, ApproachCheck> ApproachChecks = new();
        private static readonly ConditionalWeakTable<WorldGeneration, Dictionary<string, Order>> Records = new();
        private static readonly ConditionalWeakTable<WorldGeneration, Dictionary<string, PendingEvent>> PendingEvents = new();
        private static readonly AccessTools.FieldRef<TraderScript, BuildingEntity> TraderPod =
            AccessTools.FieldRefAccess<TraderScript, BuildingEntity>("build");
        private static System.Func<TraderScript, Body, bool> ensureNetworkMeet;
        private static System.Func<Vector2, Body> closestLivingPlayer;

        private sealed class PendingGreeting { }
        private sealed class ApproachCheck { internal float NextTime; }

        private sealed class Order
        {
            internal readonly string Item;
            internal int Status;
            internal float BubbleUntil;
            internal int SpokenStatus;

            internal Order(string item, int status)
            {
                Item = item;
                Status = status;
            }
        }

        private sealed class PendingEvent
        {
            internal readonly JObject Packet;
            internal readonly float ReceivedAt = Time.time;

            internal PendingEvent(JObject packet) => Packet = packet;

            internal int Status => Packet.Value<int>("state");
            internal string Line => Packet.Value<string>("line");
            internal float Age => Time.time - ReceivedAt;
        }

        internal static void Install()
        {
            SaveRegistry.RegisterWorldProvider("ucb.podPurchaseOrders", new OrderSave());
            MultiplayerApi.RegisterClientHandler(EventChannel, packet =>
            {
                if (NetSync.IsClient && packet is JObject data) Receive(data);
            });
            NetSync.Register(Channel, (body, packet) =>
            {
                var world = WorldGeneration.world;
                if (world == null || packet.Value<int?>("depth") != world.biomeDepth) return;
                var trader = Find(packet);
                if (!ReachTrader(body, trader)) return;
                if (packet.Value<string>("op") == "submit" && packet.Value<string>("item") == Wanted(trader))
                    Submit(body, trader);
                else if (packet.Value<string>("op") == "query" && NetSync.TryGetId(body, out uint player))
                    MultiplayerApi.SendToClient(player, EventChannel, Packet(trader));
            });

            var meetType = MultiplayerApi.ResolveKrokMpType("Together.TraderScript_MeetPlayer_MultiplayerPatch");
            var meet = meetType != null ? AccessTools.Method(meetType, "EnsureFirstMeet",
                new[] { typeof(TraderScript), typeof(Body) }) : null;
            if (meet != null)
            {
                new Harmony(Plugin.Guid + ".purchase-order").Patch(meet,
                    prefix: new HarmonyMethod(typeof(PodPurchaseOrder), nameof(RequireVanillaApproach)),
                    postfix: new HarmonyMethod(typeof(PodPurchaseOrder), nameof(AfterNetworkMeet)));
                ensureNetworkMeet = (System.Func<TraderScript, Body, bool>)meet.CreateDelegate(
                    typeof(System.Func<TraderScript, Body, bool>));
                var tracker = MultiplayerApi.ResolveKrokMpType("Together.TrackerTrader");
                var closest = tracker != null ? AccessTools.Method(tracker, "ClosestLiving", new[] { typeof(Vector2) }) : null;
                closestLivingPlayer = closest?.CreateDelegate(typeof(System.Func<Vector2, Body>)) as System.Func<Vector2, Body>;
            }
        }

        private static bool RequireVanillaApproach(TraderScript __0, Body __1) => CanBeginGreeting(__0, __1);

        internal static bool CanBeginGreeting(TraderScript trader, Body visitor)
        {
            if (trader == null || visitor == null || !visitor.alive || trader.startedConvo) return false;
            var pod = TraderPod(trader);
            Vector2 offset = visitor.transform.position - trader.transform.position;
            return pod != null && pod.health > FirstMeetPodHealth &&
                offset.sqrMagnitude < FirstMeetDistance * FirstMeetDistance;
        }

        internal static void CheckNetworkApproach(TraderScript trader)
        {
            if (!NetSync.IsHost || ensureNetworkMeet == null || closestLivingPlayer == null || trader.startedConvo)
                return;
            var check = ApproachChecks.GetOrCreateValue(trader);
            if (Time.unscaledTime < check.NextTime) return;
            check.NextTime = Time.unscaledTime + NetworkApproachInterval;

            // Together can send the inventory request before the guest's position has reached the host.
            Body visitor = closestLivingPlayer(trader.transform.position);
            if (CanBeginGreeting(trader, visitor) && ensureNetworkMeet(trader, visitor))
                TraderPresentation.PublishTraderState(trader);
        }

        private static void AfterNetworkMeet(TraderScript __0, bool __result)
        {
            if (__result && NetSync.IsHost) Schedule(__0, true);
        }

        internal static string Wanted(TraderScript trader) => GetOrder(trader)?.Item;

        internal static int State(TraderScript trader) => GetOrder(trader)?.Status ?? 0;

        private static Vector2 Anchor(TraderScript trader)
        {
            var pod = trader.GetComponentInParent<BuildingEntity>();
            return pod != null ? pod.transform.position : trader.transform.position;
        }

        private static string Key(int depth, int character, Vector2 position) =>
            System.FormattableString.Invariant(
                $"{depth}:{character}:{Mathf.RoundToInt(position.x)}:{Mathf.RoundToInt(position.y)}");

        private static string Key(TraderScript trader) =>
            Key(WorldGeneration.world.biomeDepth, trader.character, Anchor(trader));

        private static Order GetOrder(TraderScript trader)
        {
            var world = WorldGeneration.world;
            return world != null && trader != null &&
                Records.GetOrCreateValue(world).TryGetValue(Key(trader), out var order) ? order : null;
        }

        private static JObject Packet(TraderScript trader, string line = null)
        {
            Vector2 point = Anchor(trader);
            var order = GetOrder(trader);
            return new JObject {
                ["depth"] = WorldGeneration.world.biomeDepth, ["key"] = Key(trader),
                ["type"] = trader.character, ["x"] = point.x, ["y"] = point.y,
                ["state"] = order?.Status ?? 0, ["item"] = order?.Item, ["line"] = line,
                ["bubble"] = order?.Status == 1 ? Mathf.Max(0f, order.BubbleUntil - Time.time) : 0f,
            };
        }

        private static void Receive(JObject packet)
        {
            var world = WorldGeneration.world;
            string key = packet.Value<string>("key");
            if (world == null || packet.Value<int?>("depth") != world.biomeDepth || string.IsNullOrEmpty(key) ||
                packet.Value<int?>("state") is not int status || status < 0 || status > 2)
                return;
            var pending = PendingEvents.GetOrCreateValue(world);
            var message = new PendingEvent(packet);
            if (pending.TryGetValue(key, out var previous) &&
                (previous.Status > status || (previous.Status == status && previous.Line != null && message.Line == null)))
                message = previous;
            var trader = Find(message.Packet);
            if (!CanApply(trader, message))
            {
                pending[key] = message;
                return;
            }
            pending.Remove(key);
            Apply(trader, message);
        }

        internal static void CheckPendingEvent(TraderScript trader)
        {
            var world = WorldGeneration.world;
            if (world == null || !PendingEvents.TryGetValue(world, out var pending) || pending.Count == 0) return;
            string key = Key(trader);
            if (!pending.TryGetValue(key, out var message) || !CanApply(trader, message)) return;
            pending.Remove(key);
            Apply(trader, message);
        }

        private static bool CanApply(TraderScript trader, PendingEvent message) =>
            trader != null && (message.Line == null || trader.talker != null || message.Age >= PurchaseOrderBubble.Duration);

        private static void Apply(TraderScript trader, PendingEvent message)
        {
            int status = message.Status;
            string item = message.Packet.Value<string>("item");
            var order = GetOrder(trader);
            int previousStatus = order?.Status ?? 0;
            if (status < previousStatus || (order != null && order.Item != item)) return;
            if (status > 0)
            {
                if (!PodPurchaseGoods.IsRegistered(item)) return;
                if (order == null)
                {
                    order = new Order(item, status);
                    Records.GetOrCreateValue(WorldGeneration.world)[Key(trader)] = order;
                }
                order.Status = status;
            }

            float remaining = message.Packet.Value<float>("bubble") - message.Age;
            if (status == 1 && remaining > 0f && order.BubbleUntil == 0f)
                ShowBubble(trader, order, remaining);
            if (message.Line == null || message.Age >= PurchaseOrderBubble.Duration ||
                (order != null && status <= order.SpokenStatus)) return;
            if (order != null) order.SpokenStatus = status;
            TraderPresentation.SpeakTraderLine(trader, message.Line);
        }

        private static TraderScript Find(JToken packet)
        {
            int type = packet.Value<int?>("type") ?? -1;
            Vector2 point = new Vector2(packet.Value<float?>("x") ?? float.NaN, packet.Value<float?>("y") ?? float.NaN);
            TraderScript closest = null;
            float distance = 2.5f;
            foreach (var candidate in Object.FindObjectsOfType<TraderScript>())
            {
                if (candidate.character != type) continue;
                float next = Vector2.Distance(Anchor(candidate), point);
                if (!(next < distance)) continue;
                closest = candidate;
                distance = next;
            }
            return closest;
        }

        internal static void Schedule(TraderScript trader, bool onlineGreeting = false)
        {
            if (NetSync.IsClient || trader == null || !PodPurchaseGoods.HasPool(trader.character) ||
                trader.talker == null || State(trader) != 0 ||
                Scheduled.TryGetValue(trader, out _))
                return;
            Scheduled.Add(trader, new PendingGreeting());
            trader.StartCoroutine(Announce(trader, onlineGreeting));
        }

        private static IEnumerator Announce(TraderScript trader, bool onlineGreeting)
        {
            if (onlineGreeting)
            {
                // Together 的首次印象分支不执行原版 Convo 协程。沿用原版问候词再接收购对白。
                yield return new WaitForSeconds(0.5f);
                if (trader == null || trader.talker == null) yield break;
                if (trader.talker.FinishedTalking())
                {
                    var greetings = Locale.GetCharacter("tradermeetnormal", trader.character);
                    if (greetings != null && greetings.Count > 0)
                        Speak(trader, greetings[Random.Range(0, greetings.Count)]);
                }
            }
            while (trader != null && trader.talker != null && !trader.talker.FinishedTalking())
                yield return null;
            yield return new WaitForSeconds(3f);
            if (WorldGeneration.world == null || trader == null || trader.talker == null ||
                trader.hostile || State(trader) != 0) yield break;

            string wanted = PodPurchaseGoods.Pick(trader.character);
            if (wanted == null) yield break;
            var order = new Order(wanted, 1);
            Records.GetOrCreateValue(WorldGeneration.world)[Key(trader)] = order;
            ShowBubble(trader, order, PurchaseOrderBubble.Duration);
            string item = Locale.GetItem(wanted);
            string line = trader.character == 2 ? $"我缺……{item}。能带……一个来吗？" : $"我正缺一件{item}。找到的话，可以拿来给我。";
            Speak(trader, line);
        }

        private static void ShowBubble(TraderScript trader, Order order, float duration)
        {
            order.BubbleUntil = Time.time + duration;
            PurchaseOrderBubble.Show(trader, order.Item, order.BubbleUntil);
        }

        private static void Speak(TraderScript trader, string line)
        {
            TraderPresentation.SpeakTraderLine(trader, line);
            if (NetSync.IsHost) MultiplayerApi.Broadcast(EventChannel, Packet(trader, line));
        }

        private static bool ReachTrader(Body body, TraderScript trader) =>
            body != null && body.conscious && trader != null && trader.startedConvo && !trader.hostile &&
            Vector2.Distance(body.transform.position, trader.transform.position) < 8f;

        internal static void Ask(TraderScript trader, string operation)
        {
            if (WorldGeneration.world == null || trader == null || !PodPurchaseGoods.HasPool(trader.character))
                return;
            if (!NetSync.IsClient)
            {
                if (operation == "submit") Submit(PlayerCamera.main?.body, trader);
                return;
            }
            var packet = Packet(trader);
            packet["op"] = operation;
            MultiplayerApi.SendToServer(Channel, packet);
        }

        private static void Submit(Body body, TraderScript trader)
        {
            if (!ReachTrader(body, trader)) return;
            var order = GetOrder(trader);
            if (order?.Status != 1) return;
            string wanted = order.Item;
            Item give = null;
            bool foundFilled = false;
            foreach (Item item in body.GetComponentsInChildren<Item>(true))
            {
                if (item == null || item.id != wanted || item.condition <= 0f) continue;
                if ((item.TryGetComponent<Container>(out var container) && container.GetActualItemCount() > 0) ||
                    BatteryTransferClip.PanelCell(item, 0) != null || BatteryTransferClip.PanelCell(item, 1) != null)
                {
                    foundFilled = true;
                    continue;
                }
                if (give == null || item.condition < give.condition) give = item;
            }
            if (give == null)
            {
                string item = Locale.GetItem(wanted);
                FieldEquipment.Tell(body, foundFilled ? $"请先取出{item}里的物品，再提交。" : $"身上没有可提交的{item}。");
                return;
            }
            // Match TraderScript.GiveItem's accounting. Purchases spend the balance, not the lifetime allowance.
            int limit = TraderScript.MAX_VALUE_GIVEN;
            int remaining = limit - trader.totalValueGiven;
            if (remaining <= 0)
            {
                FieldEquipment.Tell(body, "这位商人已经发完了能提供的交易货币。");
                return;
            }
            int credit = Mathf.Min(give.Stats.GetValue(give) + RewardBonus, remaining);
            int previousBalance = trader.valueGiven;
            order.Status = 2;
            Object.Destroy(give.gameObject);
            trader.valueGiven = Mathf.Min(limit, previousBalance + credit);
            trader.totalValueGiven += credit;
            trader.reputation += Reputation;
            if (NetSync.IsHost) TraderPresentation.PublishTraderState(trader);
            if (PlayerCamera.main != null && PlayerCamera.main.currentTrader == trader)
                PlayerCamera.main.UpdateTradeTexts();
            Speak(trader, trader.character == 2 ? "谢谢……你帮了大忙。" : "谢谢，这正是我需要的。");
            FieldEquipment.Tell(body, $"已提交。好感 +20，交易货币 +{trader.valueGiven - previousBalance}。");
        }

        private sealed class OrderSave : IWorldSaveProvider
        {
            public int GetVersion() => 2;

            public JToken Capture(WorldSaveContext context)
            {
                var data = new JObject();
                if (context.World == null) return data;
                foreach (var entry in Records.GetOrCreateValue(context.World))
                    data[entry.Key] = new JObject { ["state"] = entry.Value.Status, ["item"] = entry.Value.Item };
                return data;
            }

            public void Restore(WorldSaveContext world, JToken payload, int version, SaveRestoreContext context)
            {
                if (world.World == null) return;
                var records = Records.GetOrCreateValue(world.World);
                records.Clear();
                PendingEvents.Remove(world.World);
                if (!(payload is JObject data)) return;
                foreach (var entry in data)
                {
                    if (entry.Value is JObject saved)
                    {
                        int status = saved.Value<int?>("state") ?? 0;
                        string item = saved.Value<string>("item");
                        if (status >= 1 && status <= 2 && !string.IsNullOrEmpty(item))
                            records[entry.Key] = new Order(item, status);
                    }
                    else if (entry.Value.Type == JTokenType.Integer && version < 2)
                    {
                        int status = entry.Value.Value<int>();
                        string[] parts = entry.Key.Split(':');
                        if (status >= 1 && status <= 2 && parts.Length == 4 &&
                            int.TryParse(parts[1], out int character) && PodPurchaseGoods.HasPool(character))
                            records[entry.Key] = new Order(PodPurchaseGoods.Legacy(character), status);
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(TraderScript), "<Convo>b__69_1")]
    internal static class PurchaseOrderGreetingPatch
    {
        private static void Postfix(TraderScript __instance, bool __result)
        {
            if (__result && !MultiplayerApi.IsRunning) PodPurchaseOrder.Schedule(__instance);
        }
    }

    [HarmonyPatch(typeof(TraderScript), "Update")]
    internal static class PurchaseOrderNetworkApproachPatch
    {
        private static void Postfix(TraderScript __instance)
        {
            PodPurchaseOrder.CheckPendingEvent(__instance);
            PodPurchaseOrder.CheckNetworkApproach(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "HandleTradeMenu")]
    internal static class PurchaseOrderTradePanelPatch
    {
        private static void Postfix(PlayerCamera __instance)
        {
            if (__instance.tradeMenu == null || !__instance.tradeMenu.activeInHierarchy) return;
            var row = __instance.tradeMenu.GetComponent<PurchaseOrderRow>() ??
                __instance.tradeMenu.AddComponent<PurchaseOrderRow>();
            row.Refresh(__instance);
        }
    }

    internal sealed class PurchaseOrderRow : MonoBehaviour
    {
        private TraderScript _trader;
        private RectTransform _row;
        private Image _icon;
        private Button _submit;
        private TMP_Text _done;
        private const float ColumnWidth = 134f;
        private const float IconAreaHeight = 128f;
        private const float ButtonHeight = 40f;

        internal void Refresh(PlayerCamera camera)
        {
            TraderScript trader = camera.currentTrader;
            if (_trader != trader)
            {
                _trader = trader;
                PodPurchaseOrder.Ask(trader, "query");
            }
            int state = PodPurchaseOrder.State(trader);
            if (state == 0 || camera.traderValueText == null || camera.tradeHaggleButton == null)
            {
                if (_row != null) _row.gameObject.SetActive(false);
                return;
            }
            if (_row == null) Build(camera);
            PlaceBesideReputation(camera);
            _row.gameObject.SetActive(true);
            FieldEquipmentUi.SetIcon(_icon, PodPurchaseOrder.Wanted(trader));
            _submit.gameObject.SetActive(state == 1);
            _done.gameObject.SetActive(state == 2);
        }

        private void Build(PlayerCamera camera)
        {
            _row = FieldEquipmentUi.Rect(camera.tradeMenu.transform, "UC Pod Order",
                new Vector2(ColumnWidth, IconAreaHeight + ButtonHeight),
                Vector2.one * 0.5f, Vector2.zero);
            _icon = FieldEquipmentUi.Icon(_row, new Vector2(100f, 100f), new Vector2(0f, ButtonHeight * 0.5f));
            Vector2 buttonSize = new Vector2(ColumnWidth, ButtonHeight);
            Vector2 buttonPosition = new Vector2(0f, -IconAreaHeight * 0.5f);
            _submit = FieldEquipmentUi.Button(_row, null, camera.traderValueText, "提交",
                buttonSize, buttonPosition);
            _submit.GetComponentInChildren<TMP_Text>(true).fontSize = 24f;
            _submit.onClick.AddListener(() => PodPurchaseOrder.Ask(_trader, "submit"));
            _done = FieldEquipmentUi.Text(_row, camera.traderValueText, "已提交", buttonSize, buttonPosition, 22f);
        }

        private void PlaceBesideReputation(PlayerCamera camera)
        {
            // The stock conversation button shares the reputation panel's top edge and provides its UI scale.
            var conversation = (RectTransform)camera.tradeHaggleButton.transform;
            Vector3 topRight = _row.parent.InverseTransformPoint(conversation.TransformPoint(conversation.rect.max));
            Vector3 topLeft = _row.parent.InverseTransformPoint(conversation.TransformPoint(
                new Vector2(conversation.rect.xMin, conversation.rect.yMax)));
            float referenceWidth = topRight.x - topLeft.x;
            float scale = referenceWidth / IconAreaHeight;
            _row.localScale = new Vector3(scale, scale, 1f);
            _row.localPosition = topRight + new Vector3(
                referenceWidth * 3.18f + ColumnWidth * scale * 0.5f,
                -_row.rect.height * scale * 0.5f);
        }

        private void OnDisable() => _trader = null;
    }

    internal sealed class PurchaseOrderBubble : MonoBehaviour
    {
        internal const float Duration = 5.4f;
        private const float FadeDuration = 1.2f;
        private TraderScript _trader;
        private RectTransform _overlay;
        private RectTransform _bubble;
        private CanvasGroup _alpha;
        private Image _icon;
        private string _wanted;
        private float _until;

        internal static void Show(TraderScript trader, string item, float until)
        {
            var bubble = trader.GetComponent<PurchaseOrderBubble>() ?? trader.gameObject.AddComponent<PurchaseOrderBubble>();
            bubble._trader = trader;
            bubble._wanted = item;
            bubble._until = until;
            if (bubble._icon != null) FieldEquipmentUi.SetIcon(bubble._icon, item);
        }

        private void LateUpdate()
        {
            float remaining = _until - Time.time;
            var worldCamera = Camera.main;
            if (remaining <= 0f || _trader == null || worldCamera == null)
            {
                OnDisable();
                return;
            }
            Vector3 head = _trader.head != null ? _trader.head.position : transform.position + Vector3.up;
            Vector3 screen = worldCamera.WorldToScreenPoint(head);
            bool visible = screen.z > 0f && screen.x >= 0f && screen.x < Screen.width &&
                screen.y >= 0f && screen.y < Screen.height;
            if (!visible)
            {
                OnDisable();
                return;
            }
            if (_overlay == null) Build();
            _overlay.gameObject.SetActive(true);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_overlay, (Vector2)screen, null, out Vector2 position);
            _bubble.anchoredPosition = position + new Vector2(41f, 0f);
            _alpha.alpha = Mathf.Clamp01(remaining / FadeDuration);
        }

        private void Build()
        {
            // A screen-space root stays visible when the inventory and its drag image are hidden.
            var root = new GameObject("UC Merchant Request Overlay", typeof(RectTransform), typeof(Canvas));
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            canvas.pixelPerfect = true;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            _overlay = (RectTransform)root.transform;
            _bubble = FieldEquipmentUi.Rect(_overlay, "UC Merchant Request Bubble", new Vector2(56, 47),
                Vector2.one * 0.5f, Vector2.zero);
            _alpha = _bubble.gameObject.AddComponent<CanvasGroup>();
            _alpha.blocksRaycasts = false;
            _alpha.interactable = false;
            Color white = new Color(0.98f, 0.98f, 0.95f);
            PixelFrame.AddBox(_bubble, "White center", 4, 0, 48, 47, white, false);
            PixelFrame.AddBox(_bubble, "White sides", 0, 4, 56, 39, white, false);
            PixelFrame.AddBox(_bubble, "Tail", -6, 15, 9, 6, white, false);
            PixelFrame.AddBox(_bubble, "Tail point", -10, 17, 4, 2, white, false);
            _icon = FieldEquipmentUi.Icon(_bubble, new Vector2(32, 32), Vector2.zero);
            FieldEquipmentUi.SetIcon(_icon, _wanted);
        }

        private void OnDisable()
        {
            if (_overlay != null) _overlay.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_overlay != null) Destroy(_overlay.gameObject);
        }
    }
}
