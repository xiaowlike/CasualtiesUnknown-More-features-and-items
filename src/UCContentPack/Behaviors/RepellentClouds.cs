using System.Collections.Generic;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal sealed class RepellentClouds : MonoBehaviour
    {
        private const float TickSeconds = 0.1f;
        private const float InsectDamagePerTick = 10f;
        private static readonly HashSet<string> Creatures = new()
        {
            "cavetick", "overgrowntick", "shadecrawler", "thornbackyoung", "thornbackelder", "snowstrider", "wallbiter",
        };

        private static RepellentClouds instance;
        private readonly List<Cloud> clouds = new();
        private readonly List<Collider2D> contacts = new(64);
        private readonly SprayPlume.Sample[] puffs = new SprayPlume.Sample[SprayPlume.MaxPuffs];
        private readonly Dictionary<BuildingEntity, float> creatureContacts = new();
        private readonly Dictionary<Body, float> duneContacts = new();
        private readonly Dictionary<BuildingEntity, float> creatureProgress = new();
        private readonly Dictionary<Body, float> duneProgress = new();
        private readonly List<BuildingEntity> detachedCreatures = new();
        private readonly List<Body> detachedDunes = new();
        private float lastStep;

        private readonly struct Cloud
        {
            internal readonly SprayPlume Plume;
            internal readonly WorldGeneration World;

            internal Cloud(SprayPlume plume)
            {
                Plume = plume;
                World = WorldGeneration.world;
            }
        }

        private void Awake() => instance = this;

        internal static void Add(SprayPlume plume)
        {
            if (instance == null || NetSync.IsClient) return;
            if (instance.clouds.Count == 0) instance.lastStep = plume.Start;
            instance.clouds.Add(new Cloud(plume));
        }

        private void FixedUpdate()
        {
            if (clouds.Count == 0 || NetSync.IsClient) return;
            var world = WorldGeneration.world;
            if (world != null && (world.generatingWorld || world.cutsceneActive))
            {
                clouds.Clear();
                creatureProgress.Clear();
                duneProgress.Clear();
                return;
            }

            Advance(Time.fixedTime);
        }

        private void Advance(float now)
        {
            if (now <= lastStep) return;
            creatureContacts.Clear();
            duneContacts.Clear();
            foreach (Cloud cloud in clouds)
            {
                SprayPlume plume = cloud.Plume;
                float sampleTime = Mathf.Min(now, plume.End);
                float seconds = sampleTime - Mathf.Max(lastStep, plume.Start);
                if (seconds > 0f && cloud.World == WorldGeneration.world)
                {
                    // At expiry the puff is transparent. Sample within the last live slice instead.
                    float age = sampleTime - plume.Start;
                    if (sampleTime >= plume.End) age -= seconds * 0.5f;
                    Collect(plume, seconds, age);
                }
            }
            lastStep = now;
            clouds.RemoveAll(c => c.Plume.End <= now || c.World != WorldGeneration.world);

            DropEnded(creatureProgress, creatureContacts, detachedCreatures);
            DropEnded(duneProgress, duneContacts, detachedDunes);
            foreach (var target in creatureContacts)
            {
                BuildingEntity creature = target.Key;
                if (creature == null || creature.health <= 0f) continue;
                int ticks = Dose(creatureProgress, creature, target.Value);
                if (ticks == 0) continue;

                float damage = Mathf.Min(creature.health, InsectDamagePerTick * ticks);
                creature.health -= damage;
                Vector2 label = (Vector2)creature.transform.position + Vector2.up * 0.4f;
                BoomerangItem.ShowDamage(label, damage);
                BoomerangNetwork.ReportImpact(label, damage, null);
            }

            foreach (var target in duneContacts)
            {
                Body body = target.Key;
                if (body == null || !body.alive) continue;
                int ticks = Dose(duneProgress, body, target.Value);
                DuneSprayExposure.Touch(body, now, ticks);
            }

            if (clouds.Count == 0)
            {
                creatureProgress.Clear();
                duneProgress.Clear();
            }
        }

        private void Collect(SprayPlume plume, float seconds, float age)
        {
            float searchRadius = 0f;
            for (int i = 0; i < plume.Count; i++)
            {
                var puff = plume.At(i, age);
                puffs[i] = puff;
                if (puff.Visible)
                    searchRadius = Mathf.Max(searchRadius, Vector2.Distance(plume.Origin, puff.Center) + puff.Radius);
            }
            if (searchRadius <= 0f) return;
            contacts.Clear();
            Physics2D.OverlapCircle(plume.Origin, searchRadius, new ContactFilter2D().NoFilter(), contacts);
            foreach (Collider2D contact in contacts)
            {
                if (contact == null) continue;
                BuildingEntity creature = contact.GetComponentInParent<BuildingEntity>();
                if (creature != null && creature.animal && !creature.indestructible && creature.health > 0f &&
                    Creatures.Contains(creature.id))
                {
                    if (TouchesPuff(contact, plume.Count)) KeepLongest(creatureContacts, creature, seconds);
                    continue;
                }

                Limb limb = contact.GetComponentInParent<Limb>();
                Body body = limb != null ? limb.body : contact.GetComponentInParent<Body>();
                if (body != null && body.charType == 2 && body.alive &&
                    (NetSync.IsHost ? BoomerangNetwork.IsPlayer(body) : body == PlayerCamera.main?.body) && TouchesPuff(contact, plume.Count))
                    KeepLongest(duneContacts, body, seconds);
            }
        }

        private bool TouchesPuff(Collider2D contact, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var puff = puffs[i];
                if (!puff.Visible) continue;

                // Test the nearest point on the actual collider from the puff center, so an exposed edge counts.
                Vector2 edge = contact.ClosestPoint(puff.Center);
                float radiusSquared = puff.Radius * puff.Radius;
                if ((edge - puff.Center).sqrMagnitude > radiusSquared) continue;
                if (SprayPlume.Reaches(puff.Center, edge)) return true;

                // The closest edge can sit behind a corner while a different part of the same collider is exposed.
                float span = puff.Radius * 0.75f;
                if (ReachableEdge(contact, puff, Vector2.up * span, radiusSquared) ||
                    ReachableEdge(contact, puff, Vector2.down * span, radiusSquared) ||
                    ReachableEdge(contact, puff, Vector2.left * span, radiusSquared) ||
                    ReachableEdge(contact, puff, Vector2.right * span, radiusSquared)) return true;
            }
            return false;
        }

        private static bool ReachableEdge(Collider2D contact, SprayPlume.Sample puff, Vector2 offset, float radiusSquared)
        {
            Vector2 point = contact.ClosestPoint(puff.Center + offset);
            return (point - puff.Center).sqrMagnitude <= radiusSquared && SprayPlume.Reaches(puff.Center, point);
        }

        private static int Dose<T>(Dictionary<T, float> progress, T target, float seconds)
        {
            progress.TryGetValue(target, out float existing);
            float accumulated = existing + seconds;
            int ticks = Mathf.FloorToInt((accumulated + 0.00001f) / TickSeconds);
            progress[target] = Mathf.Max(0f, accumulated - ticks * TickSeconds);
            return ticks;
        }

        private static void KeepLongest<T>(Dictionary<T, float> targets, T target, float seconds)
        {
            if (!targets.TryGetValue(target, out float previous) || seconds > previous) targets[target] = seconds;
        }

        private static void DropEnded<T>(Dictionary<T, float> progress, Dictionary<T, float> current, List<T> detached)
        {
            detached.Clear();
            foreach (T target in progress.Keys)
                if (!current.ContainsKey(target)) detached.Add(target);
            foreach (T target in detached) progress.Remove(target);
        }
    }
}
