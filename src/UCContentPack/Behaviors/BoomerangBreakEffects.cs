using System;
using System.Collections.Generic;
using System.Reflection;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

namespace UCContentPack.Behaviors
{
    internal static class BoomerangBreakEffects
    {
        private const string Channel = "uca_boomerang_break_v150";
        private static MethodInfo lookupObject, lookupId;
        private static FieldInfo objectField, idField, damagingBody;
        private static PropertyInfo syncId, playerBody;
        private static ConstructorInfo makeKey;
        private static Action<BuildingEntity> playNativeDeath;
        private static WorldGeneration fxWorld;
        private static readonly Dictionary<ushort, float> recentEntityFx = new();
        private static readonly Dictionary<Vector2Int, float> recentTileFx = new();
        [ThreadStatic] private static bool damagingWithBoomerang;

        internal struct BuildingBreak
        {
            internal BuildingEntity Building;
            internal ushort Id;
            internal string Resource;
            internal Vector2 Position;
            internal float Rotation;
        }

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(Channel, Receive);
            var registry = MultiplayerApi.ResolveKrokMpType("Together.NetObjectRegistry");
            var sync = MultiplayerApi.ResolveKrokMpType("Together.SyncInfo");
            var key = MultiplayerApi.ResolveKrokMpType("Together.knetid");
            if (registry != null && sync != null && key != null)
            {
                lookupObject = AccessTools.Method(registry, "TryGetSyncInfo", new[] { typeof(GameObject), sync.MakeByRefType() });
                lookupId = AccessTools.Method(registry, "TryGetSyncInfo", new[] { key, sync.MakeByRefType() });
                objectField = AccessTools.Field(sync, "go");
                syncId = AccessTools.Property(sync, "syncId");
                idField = AccessTools.Field(key, "id");
                makeKey = AccessTools.Constructor(key, new[] { typeof(ushort) });
            }

            var tile = MultiplayerApi.ResolveKrokMpType("Together.WorldGenerationDamageBlockAnnouncePatch");
            damagingBody = tile == null ? null : AccessTools.Field(tile, "cur_damaging_netbody");
            playerBody = damagingBody == null ? null : AccessTools.Property(damagingBody.FieldType, "body");
            var building = MultiplayerApi.ResolveKrokMpType("Together.BuildingEntity_Update_MultiplayerPatch");
            var death = building == null ? null : AccessTools.Method(building, "PlayDeathOnce", new[] { typeof(BuildingEntity) });
            if (death != null)
            {
                playNativeDeath = (Action<BuildingEntity>)death.CreateDelegate(typeof(Action<BuildingEntity>));
                new Harmony(Plugin.Guid + ".boomerang-fx").Patch(death,
                    prefix: new HarmonyMethod(typeof(BoomerangBreakEffects), nameof(BeforeNativeDeath)));
            }
        }

        internal static BuildingBreak CaptureBuilding(BuildingEntity building)
        {
            if (!NetSync.IsHost || building == null || building.indestructible || building.health < 0.5f) return default;
            return new BuildingBreak
            {
                Building = building, Id = GetId(building.gameObject), Resource = building.id,
                Position = building.transform.position, Rotation = building.transform.eulerAngles.z
            };
        }

        internal static void ConfirmBuilding(BuildingBreak hit)
        {
            if (string.IsNullOrEmpty(hit.Resource) || (hit.Building != null && hit.Building.health >= 0.5f)) return;
            MultiplayerApi.Broadcast(Channel, new JObject
            {
                ["id"] = (int)hit.Id, ["resource"] = hit.Resource, ["angle"] = hit.Rotation,
                ["x"] = hit.Position.x, ["y"] = hit.Position.y
            }, reliable: true);
        }

        internal static void DamageTile(WorldGeneration world, Vector2Int tile, float damage)
        {
            bool previous = damagingWithBoomerang;
            damagingWithBoomerang = true;
            try { world.DamageBlock(tile, damage); }
            finally { damagingWithBoomerang = previous; }
        }

        private static bool IsBoomerangTileDamage()
        {
            if (damagingWithBoomerang || BoomerangMeleeBlockPatch.ActiveSwing != null) return true;
            var netBody = damagingBody?.GetValue(null);
            return netBody != null && BoomerangNetwork.IsBoomerangSwing(playerBody?.GetValue(netBody) as Body);
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.DamageBlock),
            new[] { typeof(Vector2Int), typeof(float), typeof(bool), typeof(bool), typeof(bool) })]
        private static class TileDamage
        {
            private static void Prefix(WorldGeneration __instance, Vector2Int __0, out ushort __state)
            {
                __state = NetSync.IsClient || (NetSync.IsHost && IsBoomerangTileDamage()) ? __instance.GetBlock(__0) : (ushort)0;
            }

            private static void Postfix(WorldGeneration __instance, Vector2Int __0, ushort __state)
            {
                if (__state == 0 || __instance.GetBlock(__0) != 0) return;
                if (NetSync.IsClient)
                {
                    RefreshWorld(__instance);
                    Remember(recentTileFx, __0);
                }
                else if (NetSync.IsHost)
                {
                    Vector2 position = __instance.BlockToWorldPos(__0);
                    MultiplayerApi.Broadcast(Channel, new JObject
                    {
                        ["tile"] = (int)__state, ["tx"] = __0.x, ["ty"] = __0.y,
                        ["x"] = position.x, ["y"] = position.y
                    }, reliable: true);
                }
            }
        }

        private static ushort GetId(GameObject go)
        {
            if (lookupObject == null || syncId == null || idField == null) return 0;
            object[] args = { go, null };
            return (bool)lookupObject.Invoke(null, args) && args[1] != null
                ? (ushort)idField.GetValue(syncId.GetValue(args[1])) : (ushort)0;
        }

        private static BuildingEntity FindBuilding(ushort id, string resource)
        {
            if (id == 0 || lookupId == null || makeKey == null || objectField == null) return null;
            object[] args = { makeKey.Invoke(new object[] { id }), null };
            return (bool)lookupId.Invoke(null, args) && args[1] != null &&
                objectField.GetValue(args[1]) is GameObject go && go != null &&
                go.TryGetComponent<BuildingEntity>(out var building) && building.id == resource ? building : null;
        }

        private static bool BeforeNativeDeath(BuildingEntity __0)
        {
            if (!NetSync.IsClient || __0 == null) return true;
            RefreshWorld(WorldGeneration.world);
            ushort id = GetId(__0.gameObject);
            if (id == 0) return true;
            if (RecentlyPlayed(recentEntityFx, id)) return false;
            Remember(recentEntityFx, id);
            return true;
        }

        private static void RefreshWorld(WorldGeneration world)
        {
            if (ReferenceEquals(fxWorld, world)) return;
            fxWorld = world;
            recentEntityFx.Clear();
            recentTileFx.Clear();
        }

        private static bool RecentlyPlayed<T>(Dictionary<T, float> history, T key) =>
            history.TryGetValue(key, out float until) && Time.unscaledTime < until;

        private static void Remember<T>(Dictionary<T, float> history, T key)
        {
            if (history.Count >= 256) history.Clear();
            history[key] = Time.unscaledTime + 3f;
        }

        private static void Receive(JToken packet)
        {
            var world = WorldGeneration.world;
            var local = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (!NetSync.IsClient || world == null || !world.worldExists || world.generatingWorld || local == null ||
                !(packet is JObject)) return;
            Vector2 position = new Vector2(packet.Value<float>("x"), packet.Value<float>("y"));
            if (!((position - (Vector2)local.transform.position).sqrMagnitude < 65f * 65f)) return;
            RefreshWorld(world);
            if (packet.Value<int?>("tile") is int tile)
            {
                var cell = new Vector2Int(packet.Value<int>("tx"), packet.Value<int>("ty"));
                if (tile <= 0 || world.tiles == null || tile >= world.tiles.Length || RecentlyPlayed(recentTileFx, cell)) return;
                Remember(recentTileFx, cell);
                var sprite = (world.tiles[tile] as Tile)?.sprite;
                PlayParticles(world.blockBreakPrefab, position, Quaternion.identity, sprite, useSprite: false);
                PlayDust(position);
                return;
            }

            string resource = packet.Value<string>("resource");
            ushort id = packet.Value<ushort?>("id") ?? 0;
            if (string.IsNullOrEmpty(resource) || (id != 0 && RecentlyPlayed(recentEntityFx, id))) return;
            var building = FindBuilding(id, resource);
            if (building != null && playNativeDeath != null)
            {
                playNativeDeath(building);
                return;
            }

            if (id != 0) Remember(recentEntityFx, id);
            var prefab = Resources.Load<GameObject>(resource);
            var renderer = prefab != null ? prefab.GetComponentInChildren<SpriteRenderer>() : null;
            if (renderer != null)
                PlayParticles(Resources.Load<GameObject>("BuildingBreakParticle"), position,
                    Quaternion.Euler(0f, 0f, packet.Value<float>("angle")), renderer.sprite, useSprite: true);
            PlayDust(position);
        }

        private static bool PlayParticles(GameObject prefab, Vector2 position, Quaternion rotation, Sprite sprite, bool useSprite)
        {
            if (prefab == null || sprite == null || !prefab.TryGetComponent<ParticleSystem>(out var particles)) return false;
            var effect = Object.Instantiate(particles, position, rotation);
            var shape = effect.shape;
            shape.texture = sprite.texture;
            if (useSprite) shape.sprite = sprite;
            effect.Play();
            return true;
        }

        private static void PlayDust(Vector2 position)
        {
            var dust = Resources.Load<GameObject>("DustBig");
            if (dust != null) Object.Instantiate(dust, position, Quaternion.identity);
        }
    }
}
