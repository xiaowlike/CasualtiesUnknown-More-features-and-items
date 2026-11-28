using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class MiniRobotNetwork
    {
        private const string Channel = "ucb_mini_robot_pose_151";
        internal const float PoseInterval = 0.12f;
        private static MethodInfo byObject, byId, findOrRegister, retryNullObject;
        private static Func<Vector2, bool> inSimulationRange;
        private static PropertyInfo syncKey;
        private static FieldInfo idValue, syncObject;
        private static ConstructorInfo keyConstructor;
        private static WorldGeneration clientWorld;
        private static readonly Dictionary<ushort, (JToken Pose, float Time)> pending = new();

        internal static void Install()
        {
            var registry = MultiplayerApi.ResolveKrokMpType("Together.NetObjectRegistry");
            if (registry == null) return;
            var sync = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
            var key = MultiplayerApi.ResolveKrokMpType("Together.knetid");
            var combat = MultiplayerApi.ResolveKrokMpType("Together.ScavMPBuildingSynchronizer");
            if (sync == null || key == null || combat == null) return;
            byObject = AccessTools.Method(registry, "TryGetSyncInfo", new[] {typeof(GameObject), sync.MakeByRefType()});
            findOrRegister = AccessTools.Method(registry, "TryGetSyncInfoOrRegister", new[] {typeof(GameObject), sync.MakeByRefType()});
            var shared = MultiplayerApi.ResolveKrokMpType("Together.SharedMain");
            var range = shared == null ? null : AccessTools.Method(shared, "WorldInSimRange", new[] {typeof(Vector2)});
            if (range != null) inSimulationRange = (Func<Vector2, bool>)range.CreateDelegate(typeof(Func<Vector2, bool>));
            byId = AccessTools.Method(registry, "TryGetSyncInfo", new[] {key, sync.MakeByRefType()});
            syncKey = AccessTools.Property(sync, "syncId");
            idValue = AccessTools.Field(key, "id");
            syncObject = AccessTools.Field(sync, "go");
            keyConstructor = AccessTools.Constructor(key, new[] {typeof(ushort)});
            retryNullObject = AccessTools.Method(sync, "RetryNullObject");
            var netPatches = new Harmony(Plugin.Guid + ".robot");
            var instantiate = AccessTools.Method(sync, "InstantiateResource");
            if (instantiate != null)
                netPatches.Patch(instantiate, postfix: new HarmonyMethod(typeof(MiniRobotNetwork), nameof(EnsureReplica)));
            var create = AccessTools.Method(sync, "CreateObject");
            if (create != null)
                netPatches.Patch(create, postfix: new HarmonyMethod(typeof(MiniRobotNetwork), nameof(ApplyReplicaAfterCreate)));

            // Together routes damage to robots through the same authoritative path as its hostile drones.
            var hostCombat = AccessTools.Method(combat, "NeedsHostCombat", new[] {typeof(BuildingEntity)});
            if (hostCombat != null)
            {
                var patch = new HarmonyMethod(typeof(MiniRobotNetwork), nameof(RecognizeCombatant));
                netPatches.Patch(hostCombat, postfix: patch);
            }
            MultiplayerApi.RegisterClientHandler(Channel, Receive);
        }

        private static void RecognizeCombatant(BuildingEntity __0, ref bool __result)
        {
            if (!__result && MultiplayerApi.IsRunning && __0 != null && __0.id == MiniRobotWorld.Id) __result = true;
        }

        internal static bool Publish(MiniWarRobot robot, int sequence, bool reliable)
        {
            var world = WorldGeneration.world;
            if (!NetSync.IsHost || world == null || !world.worldExists || world.generatingWorld ||
                byObject == null || syncKey == null || idValue == null) return false;
            object[] args = { robot.gameObject, null };
            if (!(bool)byObject.Invoke(null, args) || args[1] == null)
            {
                // Buildings created during generation can miss Together's Start-time registration.
                // Enrol them as soon as any player's simulation reaches their chunk.
                if (findOrRegister == null || inSimulationRange == null || !inSimulationRange(robot.transform.position) ||
                    !(bool)findOrRegister.Invoke(null, args) || args[1] == null) return false;
            }
            ushort id = Convert.ToUInt16(idValue.GetValue(syncKey.GetValue(args[1])));
            if (id == 0) return false;
            Vector2 aim = robot.AimDirection, laser = robot.LaserEnd;
            MultiplayerApi.Broadcast(Channel, new JObject {
                ["id"] = (int)id, ["seq"] = sequence, ["phase"] = (int)robot.Phase, ["face"] = robot.Facing,
                ["aimX"] = aim.x, ["aimY"] = aim.y, ["endX"] = laser.x, ["endY"] = laser.y,
                ["rounds"] = robot.AmmoRemaining, ["buck"] = robot.UsesBuckshot
            }, reliable: reliable);
            return true;
        }

        private static void Receive(JToken data)
        {
            if (!NetSync.IsClient || !(data is JObject) || byId == null || keyConstructor == null || syncObject == null) return;
            int id = data.Value<int>("id");
            if (id <= 0 || id > ushort.MaxValue) return;
            RefreshClientWorld();
            ushort key = (ushort)id;
            if (pending.TryGetValue(key, out var previous) && Time.unscaledTime - previous.Time < 3f &&
                data.Value<int>("seq") <= previous.Pose.Value<int>("seq")) return;
            object[] args = { keyConstructor.Invoke(new object[] {key}), null };
            if ((bool)byId.Invoke(null, args) && args[1] != null && TryApplyPose(args[1], data))
            {
                pending.Remove(key);
                return;
            }
            pending[key] = (data, Time.unscaledTime);
            if (args[1] != null) retryNullObject?.Invoke(args[1], null);
        }

        private static void RefreshClientWorld()
        {
            if (ReferenceEquals(clientWorld, WorldGeneration.world)) return;
            clientWorld = WorldGeneration.world;
            pending.Clear();
        }

        private static void EnsureReplica(string __0, ref Vector2 __1, ref GameObject __result)
        {
            if (!NetSync.IsClient || (__0 != MiniRobotWorld.Id && __0 != "KMPSR_" + MiniRobotWorld.Id)) return;
            if (__result == null) __result = BuildingEntityRegistry.Spawn(MiniRobotWorld.Id, __1);
            if (__result == null) return;
            if (!__result.TryGetComponent<MiniWarRobot>(out _)) MiniRobotWorld.Configure(__result);
            if (!__result.activeSelf) __result.SetActive(true);
        }

        private static void ApplyReplicaAfterCreate(object __instance, bool __result)
        {
            if (!__result || !NetSync.IsClient || pending.Count == 0 || syncKey == null || idValue == null) return;
            RefreshClientWorld();
            ushort id = Convert.ToUInt16(idValue.GetValue(syncKey.GetValue(__instance)));
            if (pending.TryGetValue(id, out var state) &&
                (Time.unscaledTime - state.Time > 3f || TryApplyPose(__instance, state.Pose)))
                pending.Remove(id);
        }

        private static bool TryApplyPose(object sync, JToken data)
        {
            var go = syncObject?.GetValue(sync) as GameObject;
            if (go == null || !go.TryGetComponent<MiniWarRobot>(out var robot)) return false;
            if (!robot.AcceptReplicaSequence(data.Value<int>("seq"))) return true;
            robot.ApplyReplica(data.Value<int>("phase"), data.Value<int>("face"),
                new Vector2(data.Value<float>("aimX"), data.Value<float>("aimY")),
                new Vector2(data.Value<float>("endX"), data.Value<float>("endY")),
                data.Value<int>("rounds"), data.Value<bool>("buck"));
            return true;
        }
    }
}
