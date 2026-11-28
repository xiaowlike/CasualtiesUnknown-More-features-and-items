using System;
using System.Collections.Generic;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class DirectLoot
    {
        internal const string CorpseNearbySource = "corpse_nearby";
        private const string ElderSource = "thornbackelder";
        private static readonly Dictionary<string, Dictionary<string, float>> Chances =
            new Dictionary<string, Dictionary<string, float>>(StringComparer.OrdinalIgnoreCase);
        private static Action<Vector3, string, float, float, bool> spawnDrop;

        internal static void Register(string itemId, Dictionary<string, float> sources)
        {
            if (sources == null)
            {
                return;
            }

            foreach (var source in sources)
            {
                if (string.IsNullOrWhiteSpace(source.Key) || !(source.Value > 0f && source.Value <= 1f))
                {
                    Plugin.Log?.LogWarning($"[掉落] 忽略 {itemId} 的来源概率 {source.Key}={source.Value}");
                    continue;
                }

                if (!Chances.TryGetValue(source.Key, out var items))
                {
                    items = new Dictionary<string, float>(StringComparer.Ordinal);
                    Chances.Add(source.Key, items);
                }
                items[itemId] = source.Value;
            }
        }

        internal static void Install()
        {
            var dropHooks = typeof(CustomInstantiate).Assembly.GetType("CUCoreLib.Patches.BuildingEntityDropPoolPatches");
            var resolve = AccessTools.Method(dropHooks, "TryResolveBuiltInSource");
            var produce = AccessTools.Method(dropHooks, "SpawnDropPoolEntries");
            var spawn = AccessTools.Method(dropHooks, "SpawnSingleDrop");
            if (resolve == null || produce == null || spawn == null)
            {
                Plugin.Log?.LogWarning("[掉落] 当前 CUCoreLib 版本缺少掉落接口。");
                return;
            }

            spawnDrop = (Action<Vector3, string, float, float, bool>)spawn.CreateDelegate(
                typeof(Action<Vector3, string, float, float, bool>));
            var harmony = new Harmony(Plugin.Guid + ".direct-loot");
            harmony.Patch(resolve, postfix: new HarmonyMethod(typeof(DirectLoot), nameof(ResolveElder)));
            harmony.Patch(produce, postfix: new HarmonyMethod(typeof(DirectLoot), nameof(AfterBuildingRolls)));
        }

        private static void ResolveElder(string __0, ref DropPool __1, ref bool __result)
        {
            if (!__result && string.Equals(__0, ElderSource, StringComparison.OrdinalIgnoreCase))
            {
                // 长老使用原版类别表，由 CUCoreLib 生成物品并登记联机同步。
                __1 = DropPool.None;
                __result = true;
            }
        }

        private static void AfterBuildingRolls(BuildingEntity __0, bool __2)
        {
            if (__0 != null && !__0.indestructible)
            {
                Spawn(__0.id, __0.transform.position, __2);
            }
        }

        internal static IEnumerable<string> Roll(string source, Func<float> random)
        {
            if (string.IsNullOrEmpty(source) || !Chances.TryGetValue(source, out var items))
            {
                yield break;
            }

            foreach (var candidate in items)
            {
                if (random() < candidate.Value)
                {
                    yield return candidate.Key;
                }
            }
        }

        internal static void Spawn(string source, Vector3 position, bool nearPlayer)
        {
            if (spawnDrop == null || NetSync.IsClient)
            {
                return;
            }

            foreach (string itemId in Roll(source, () => UnityEngine.Random.value))
            {
                Vector3 point = source == CorpseNearbySource
                    ? position + new Vector3(UnityEngine.Random.Range(-3f, 3f), 3f)
                    : position;
                spawnDrop(point, itemId, 1f, 1f, nearPlayer);
            }
        }
    }

    [HarmonyPatch(typeof(CorpseScript), "Start")]
    internal static class CorpseDirectLootPatch
    {
        private static void Postfix(CorpseScript __instance)
        {
            if (!__instance.animalCorpse && __instance.categories?.Length > 0)
            {
                DirectLoot.Spawn(DirectLoot.CorpseNearbySource, __instance.transform.position, false);
            }
        }
    }
}
