using System.Collections;
using System.Collections.Generic;
using CUCoreLib.Registries;
using CUCoreLib.Saving;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal sealed class MiniRobotSave : IWorldSaveProvider
    {
        private static WorldGeneration restoring;
        private static Dictionary<Vector2, Queue<JObject>> pending;

        public int GetVersion() => 1;

        public JToken Capture(WorldSaveContext context)
        {
            if (NetSync.IsClient || context.World == null) return null;
            var entries = new JArray();
            foreach (var actor in MiniRobotEntity.Active)
            {
                var robot = actor.Robot;
                if (robot == null || robot.GetComponent<BuildingEntity>().health < 0.5f) continue;
                Vector2 p = robot.transform.position;
                entries.Add(new JObject {
                    ["x"] = p.x, ["y"] = p.y, ["rounds"] = robot.AmmoRemaining,
                    ["buck"] = robot.UsesBuckshot, ["face"] = robot.Facing, ["cycle"] = robot.SaveCycle()
                });
            }
            return new JObject { ["depth"] = context.World.biomeDepth, ["robots"] = entries };
        }

        public void Restore(WorldSaveContext context, JToken data, int version, SaveRestoreContext restore)
        {
            var world = context.World;
            if (NetSync.IsClient || world == null || !(data?["robots"] is JArray entries) ||
                data.Value<int?>("depth") != world.biomeDepth) return;
            var batch = new Dictionary<Vector2, Queue<JObject>>();
            foreach (var entry in entries)
            {
                if (!(entry is JObject loadout)) continue;
                Vector2 p = new Vector2(loadout.Value<float>("x"), loadout.Value<float>("y"));
                if (!batch.TryGetValue(p, out var queue)) batch.Add(p, queue = new Queue<JObject>());
                queue.Enqueue(loadout);
            }
            restoring = world;
            pending = batch;
            restore.Defer(() => Plugin.Instance.StartCoroutine(ReleaseAfterRestore(batch)));
        }

        private static IEnumerator ReleaseAfterRestore(Dictionary<Vector2, Queue<JObject>> batch)
        {
            // CUCoreLib runs every deferred building restore in the same frame.
            yield return null;
            if (pending == batch) { pending = null; restoring = null; }
        }

        // This is the final per-instance operation in CUCoreLib's building restore. The position
        // matches the save exactly and the instance cannot have walked or fired between reads.
        [HarmonyPatch(typeof(BuildingEntityRegistry), "RestoreSeating")]
        private static class LoadRobot
        {
            private static void Postfix(GameObject __0, WorldGeneration __1)
            {
                if (pending == null || __1 != restoring || __0 == null ||
                    !__0.TryGetComponent<MiniWarRobot>(out var robot)) return;
                if (!pending.TryGetValue(__0.transform.position, out var queue) || queue.Count == 0) return;
                JObject loadout = queue.Dequeue();
                robot.RestoreLoadout(Mathf.Clamp(loadout.Value<int>("rounds"), 0, 5),
                    loadout.Value<bool>("buck"), loadout.Value<int>("face"));
                robot.RestoreCycle(loadout["cycle"] as JObject);
            }
        }
    }
}
