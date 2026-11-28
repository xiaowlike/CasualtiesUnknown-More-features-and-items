using System;
using System.Reflection;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class BoomerangNetwork
    {
        private const string ImpactChannel = "uca_boomerang_impact_v105";
        private static Type netBodyType;
        private static FieldInfo rulesField, pvpField;
        private static PropertyInfo isPlayer;
        private static MethodInfo canAttack, damagePlayer, sendHealth;

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(ImpactChannel, ReceiveImpact);
            BoomerangBreakEffects.Install();
            netBodyType = MultiplayerApi.ResolveKrokMpType("Together.NetBody");
            if (netBodyType == null)
            {
                return;
            }
            var multiplayer = MultiplayerApi.ResolveKrokMpType("Together.Multiplayer");
            rulesField = AccessTools.Field(multiplayer, "rules");
            pvpField = AccessTools.Field(rulesField?.FieldType, "PVP");
            isPlayer = AccessTools.Property(netBodyType, "IsPlayer");
            canAttack = AccessTools.Method(netBodyType, "CanAttackThisGuy", new[] { typeof(Body) });
            var combat = MultiplayerApi.ResolveKrokMpType("Together.Body_Attack_MultiplayerPatch");
            damagePlayer = AccessTools.Method(combat, "DoPVPMeleeDamage");
            sendHealth = AccessTools.Method(MultiplayerApi.ResolveKrokMpType("Together.MedicalSync"),
                "Server_QueueSendCharacterHealth", new[] { netBodyType, typeof(bool) });
            BoomerangFlightSync.Install();

            var melee = AccessTools.Method(combat, "DamageBuilding");
            if (melee != null)
            {
                new Harmony(Plugin.Guid + ".boomerang").Patch(melee,
                    prefix: new HarmonyMethod(typeof(BoomerangNetwork), nameof(BeforeServerMelee)),
                    postfix: new HarmonyMethod(typeof(BoomerangNetwork), nameof(AfterServerMelee)));
            }
        }

        internal static bool IsPlayer(Body body)
        {
            if (!NetSync.IsHost || body == null)
            {
                return false;
            }
            if (NetSync.TryGetId(body, out _))
            {
                return true;
            }
            var net = netBodyType != null ? body.GetComponent(netBodyType) : null;
            return net != null && isPlayer?.GetValue(net) is true;
        }

        internal static bool CanAttackPlayer(Body owner, Body target)
        {
            if (!NetSync.IsHost || owner == null || target == null || owner == target || !IsPlayer(target) ||
                damagePlayer == null || canAttack == null || pvpField == null)
            {
                return false;
            }
            var rules = rulesField.GetValue(null);
            var source = owner.GetComponent(netBodyType);
            return rules != null && (bool)pvpField.GetValue(rules) && source != null &&
                (bool)canAttack.Invoke(source, new object[] { target });
        }

        internal static float DamagePlayer(Body owner, Limb target, Item weapon, float damage)
        {
            if (!CanAttackPlayer(owner, target.body))
            {
                return 0f;
            }
            var attack = new AttackInfo { damage = damage, attackCooldownMult = 1f / 3.5f };
            float dealt = (float)damagePlayer.Invoke(null, new object[] { owner, target, attack, 1f, weapon, Vector2.zero });
            SendHealth(target.body);
            return dealt;
        }

        internal static void SendHealth(Body body)
        {
            if (NetSync.IsHost && body != null && netBodyType != null && sendHealth != null)
            {
                var net = body.GetComponent(netBodyType);
                if (net != null)
                {
                    sendHealth.Invoke(null, new object[] { net, true });
                }
            }
        }

        internal static bool IsBoomerangSwing(Body body)
        {
            if (body == null) return false;
            if (BoomerangMeleeBlockPatch.ActiveSwing?.Owner == body) return true;
            int slot = body.handSlot;
            return body.slots != null && slot >= 0 && slot < body.slots.Length && body.slots[slot] != null &&
                body.GetItem(slot)?.GetComponent<BoomerangItem>() != null;
        }

        private static void BeforeServerMelee(Body __0, BuildingEntity __2, out BoomerangBreakEffects.BuildingBreak __state)
        {
            __state = default;
            if (!NetSync.IsHost || __2 == null || !IsBoomerangSwing(__0)) return;
            BoomerangItem.ArmMine(__2.GetComponent<MineScript>());
            __state = BoomerangBreakEffects.CaptureBuilding(__2);
        }

        private static void AfterServerMelee(BoomerangBreakEffects.BuildingBreak __state) =>
            BoomerangBreakEffects.ConfirmBuilding(__state);

        internal static void ReportImpact(Vector2 position, float damage, string sound, bool mine = false)
        {
            if (NetSync.IsHost)
            {
                MultiplayerApi.Broadcast(ImpactChannel, new JObject
                {
                    ["x"] = position.x, ["y"] = position.y, ["damage"] = damage, ["sound"] = sound, ["mine"] = mine
                }, reliable: mine);
            }
        }

        private static void ReceiveImpact(JToken token)
        {
            Body local = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (!NetSync.IsClient || local == null || !(token is JObject))
            {
                return;
            }
            float x = token.Value<float?>("x") ?? float.NaN;
            float y = token.Value<float?>("y") ?? float.NaN;
            var position = new Vector2(x, y);
            float damage = token.Value<float?>("damage") ?? 0f;
            if (float.IsNaN(x) || float.IsNaN(y) || Vector2.Distance(local.transform.position, position) > 65f)
            {
                return;
            }
            BoomerangItem.ShowDamage(position, damage);
            string sound = token.Value<string>("sound");
            if (!string.IsNullOrEmpty(sound))
            {
                Sound.Play(sound, position);
            }
            if (token.Value<bool?>("mine") == true)
            {
                foreach (var collider in Physics2D.OverlapCircleAll(position, 0.65f))
                {
                    var mine = collider.GetComponentInParent<MineScript>();
                    if (mine != null)
                    {
                        BoomerangItem.ShowMinePress(mine);
                    }
                }
            }
        }
    }
}
