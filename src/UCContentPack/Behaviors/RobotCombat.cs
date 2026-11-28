using System;
using System.Collections.Generic;
using CUCoreLib.Networking;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace UCContentPack.Behaviors
{
    internal static class RobotCombat
    {
        internal const float SightRange = 32f;
        private const string EffectsChannel = "ucb_robot_fx_v145";
        private const string ImpactChannel = "ucb_robot_player_impact_v148";
        private const string Shot = "rifleshot", Jammed = "gunjam", Loaded = "reload", Footstep = "robotstep";
        private const string Warning = "turretsee";
        private static readonly int Ground = LayerMask.GetMask("Ground");
        private delegate bool FindLocalBody(out Body body);
        private static FindLocalBody findLocalBody;
        private static Func<List<KeyValuePair<string, Body>>> getPlayers;
        private static List<KeyValuePair<string, Body>> players;
        private static float rosterTime;
        private static GunScript pistol, shotgun;
        private static ParticleSystem sparksPrefab;
        private static GameObject tracePrefab;
        private static AudioClip[] metalSteps;
        private static int nextStep;

        // Together normally leaves remote character injuries to their owner for unrecognized turrets.
        // Robot shots are simulated only on the host, just like the ending guards.
        private static bool simulatingHostShot;
        private static readonly Dictionary<Body, Vector2> hitPlayers = new();

        internal static void Install()
        {
            MultiplayerApi.RegisterClientHandler(EffectsChannel, ReceiveEffects);
            MultiplayerApi.RegisterClientHandler(ImpactChannel, ReceiveImpact);
            var patch = MultiplayerApi.ResolveKrokMpType("Together.TurretScript_Shoot_MultiplayerPatch");
            if (patch == null) return;
            var method = AccessTools.Method(typeof(MultiplayerApi), "EnumeratePlayers");
            if (method != null)
                getPlayers = (Func<List<KeyValuePair<string, Body>>>)method.CreateDelegate(typeof(Func<List<KeyValuePair<string, Body>>>));
            var hit = AccessTools.Method(patch, "Shoot_DidHitABody");
            if (hit != null)
                new Harmony(Plugin.Guid).Patch(hit, prefix: new HarmonyMethod(typeof(RobotCombat), nameof(AllowHostHit)));
            var localUtil = MultiplayerApi.ResolveKrokMpType("CasualtiesTogetherUtils.Util");
            var local = localUtil != null ? AccessTools.Method(localUtil, "TryGetLocalBody", new[] {typeof(Body).MakeByRefType()}) : null;
            if (local != null) findLocalBody = (FindLocalBody)local.CreateDelegate(typeof(FindLocalBody));
        }

        private static bool AllowHostHit(RaycastHit2D __0, ref bool __result)
        {
            if (!simulatingHostShot || __0.collider == null) return true;
            var body = __0.collider.GetComponent<Limb>()?.body ?? __0.collider.GetComponent<Body>();
            if (body == null || !BoomerangNetwork.IsPlayer(body)) return true;
            if (!hitPlayers.ContainsKey(body)) hitPlayers.Add(body, body.lastTimeStepVelocity);
            __result = false; // Run the native turret's limb damage at this hit.
            return false;
        }

        internal static bool Visible(Body target, Vector2 from, int facing, out Vector2 point)
        {
            point = default;
            if (target == null || !target.gameObject.activeInHierarchy || !target.alive) return false;
            point = target.baseLimb != null ? (Vector2)target.baseLimb.transform.position : (Vector2)target.transform.position;
            if (InSight(from, facing, point)) return true;
            if (target.limbs == null || target.limbs.Length == 0 || target.limbs[0] == null) return false;
            point = target.limbs[0].transform.position;
            return InSight(from, facing, point);
        }

        private static bool InSight(Vector2 from, int facing, Vector2 point)
        {
            Vector2 offset = point - from;
            return facing * offset.x > 0f && offset.sqrMagnitude <= SightRange * SightRange &&
                Physics2D.Linecast(from, point, Ground).collider == null;
        }

        internal static bool TryTarget(Vector2 pivot, int facing, out Body target, out Vector2 point)
        {
            target = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (!Visible(target, pivot, facing, out point)) target = null;
            if (!NetSync.IsHost || getPlayers == null) return target != null;

            if (players == null || Time.unscaledTime - rosterTime >= 0.2f)
            {
                players = getPlayers();
                rosterTime = Time.unscaledTime;
            }
            float nearest = target != null ? (point - pivot).sqrMagnitude : float.PositiveInfinity;
            foreach (var player in players)
            {
                Body candidate = player.Value;
                if (candidate == target || !Visible(candidate, pivot, facing, out var visible)) continue;
                float distance = (visible - pivot).sqrMagnitude;
                if (distance >= nearest) continue;
                nearest = distance;
                target = candidate;
                point = visible;
            }
            return target != null;
        }

        private static GunScript Weapon(bool buckshot)
        {
            if (buckshot)
                return shotgun != null ? shotgun : shotgun = Resources.Load<GameObject>("shotgun").GetComponent<GunScript>();
            return pistol != null ? pistol : pistol = Resources.Load<GameObject>("pistol").GetComponent<GunScript>();
        }

        internal static void Fire(Transform shooter, Vector2 muzzle, Vector2 direction, Vector2 ejectionPort, bool buckshot, Vector2 traceOrigin)
        {
            if (NetSync.IsClient || direction.sqrMagnitude < 0.0001f) return;
            direction.Normalize();
            GunScript gun = Weapon(buckshot);
            bool host = NetSync.IsHost;
            var traces = host ? new JArray() : null;
            simulatingHostShot = host;
            try
            {
                for (int i = 0; i < gun.shotsPerFire; i++)
                {
                    float spread = Random.Range(-gun.verticalSpread, gun.verticalSpread);
                    var ray = (direction + Vector2.Perpendicular(direction) * spread).normalized;
                    if (host)
                    {
                        // Capture before shooting. The impact itself may remove the blocking tile.
                        var hit = Physics2D.Raycast(traceOrigin, ray, 200f, Ground);
                        Vector2 end = hit.collider != null ? hit.point : traceOrigin + ray * 200f;
                        traces.Add(end.x);
                        traces.Add(end.y);
                    }
                    TurretScript.Shoot(new FireInfo
                    {
                        pos = traceOrigin, dir = ray, ignoreTrans = shooter, doTinnitus = false,
                        structureDamage = gun.structureDamage, animalDamage = gun.animalDamage,
                        playerDamageMultiplier = 0.35f
                    });
                }
            }
            finally
            {
                simulatingHostShot = false;
                foreach (var hit in hitPlayers)
                    if (hit.Key != null) FinishPlayerImpact(hit.Key, hit.Key.lastTimeStepVelocity - hit.Value);
                hitPlayers.Clear();
            }

            float back = -Mathf.Sign(direction.x) * Random.Range(1.8f, 6.8f);
            Drop("casing", ejectionPort, new Vector2(back, Random.Range(2f, 5f)));
            Effects(Shot, muzzle, direction, traces);
        }

        internal static void Jam(Vector2 point) => Effects(Jammed, point, Vector2.zero, null);
        internal static void Reload(Vector2 point) => Effects(Loaded, point, Vector2.zero, null);
        internal static void Step(Vector2 point) => Effects(Footstep, point, Vector2.zero, null);
        internal static void Warn(Vector2 point) => Effects(Warning, point, Vector2.zero, null);

        private static void FinishPlayerImpact(Body body, Vector2 impulse)
        {
            if (impulse.sqrMagnitude > .0001f)
            {
                if (LocalBody() == body)
                    ApplyOwnerImpact(body, impulse, true);
                else if (NetSync.TryGetId(body, out uint id))
                {
                    // Only the owning client can push its simulated character and limbs.
                    body.shock = Mathf.Max(20f, body.shock);
                    MultiplayerApi.SendToClient(id, ImpactChannel,
                        new JObject { ["x"] = impulse.x, ["y"] = impulse.y }, reliable: true);
                }
            }
            BoomerangNetwork.SendHealth(body);
        }

        private static void ReceiveImpact(JToken token)
        {
            if (!NetSync.IsClient || !(token is JObject)) return;
            var impulse = new Vector2(token.Value<float>("x"), token.Value<float>("y"));
            if (float.IsNaN(impulse.sqrMagnitude) || impulse.sqrMagnitude > 2000f) return;
            ApplyOwnerImpact(LocalBody(), impulse, false);
        }

        private static Body LocalBody()
            => findLocalBody != null ? (findLocalBody(out Body body) ? body : null) : PlayerCamera.main?.body;

        private static void ApplyOwnerImpact(Body body, Vector2 impulse, bool rootAlreadyPushed)
        {
            if (body == null || body.rb == null || body.col == null || body.limbs == null) return;
            if (!rootAlreadyPushed)
            {
                body.rb.velocity += impulse;
                body.lastTimeStepVelocity += impulse;
            }
            bool wasStanding = body.standing;
            body.Ragdoll();
            if (!wasStanding)
                foreach (var limb in body.limbs)
                    if (limb != null && limb.rb != null && limb.rb.simulated) limb.rb.velocity += impulse;
        }

        private static void Effects(string sound, Vector2 point, Vector2 direction, JArray traces)
        {
            if (NetSync.IsClient) return;
            Play(sound, point, direction);
            if (!NetSync.IsHost) return;
            MultiplayerApi.Broadcast(EffectsChannel, new JObject
            {
                ["sound"] = sound, ["x"] = point.x, ["y"] = point.y,
                ["dx"] = direction.x, ["dy"] = direction.y, ["traces"] = traces
            });
        }

        private static void ReceiveEffects(JToken data)
        {
            if (!NetSync.IsClient || !(data is JObject)) return;
            string sound = data.Value<string>("sound");
            if (sound != Shot && sound != Jammed && sound != Loaded && sound != Footstep && sound != Warning) return;
            var point = new Vector2(data.Value<float>("x"), data.Value<float>("y"));
            var direction = new Vector2(data.Value<float>("dx"), data.Value<float>("dy"));
            Play(sound, point, direction);
            if (sound != Shot || !(data["traces"] is JArray ends)) return;
            if (tracePrefab == null) tracePrefab = Resources.Load<GameObject>("Special/TurretLine");
            for (int i = 0; i + 1 < ends.Count; i += 2)
            {
                var trace = Object.Instantiate(tracePrefab).GetComponent<LineRenderer>();
                trace.SetPosition(0, point);
                trace.SetPosition(1, new Vector3((float)ends[i], (float)ends[i + 1]));
                Object.Destroy(trace.gameObject, 0.05f);
            }
        }

        private static void Play(string sound, Vector2 point, Vector2 direction)
        {
            if (sound == Footstep)
            {
                metalSteps ??= new[] { MakeFootstep(0), MakeFootstep(1), MakeFootstep(2) };
                var clip = metalSteps[nextStep++ % metalSteps.Length];
                PlaySpatial(clip, point, .78f, 9f, 36f);
                return;
            }
            var effect = Resources.Load<AudioClip>("Sounds/" + sound);
            if (sound == Shot) PlaySpatial(effect, point, 1f, 16f, 52f);
            else if (sound == Warning) PlaySpatial(effect, point, 1f, 11f, 52f);
            else if (sound == Loaded) PlaySpatial(effect, point, 1f, 12f, 39f);
            else PlaySpatial(effect, point, .85f, 8f, 32f);
            if (sound != Shot) return;
            if (sparksPrefab == null)
                sparksPrefab = Resources.Load<GameObject>("turret").GetComponentInChildren<ParticleSystem>(true);
            Quaternion angle = Quaternion.Euler(0f, 0f, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);
            var sparks = Object.Instantiate(sparksPrefab, point, angle * sparksPrefab.transform.rotation);
            sparks.Play(true);
            Object.Destroy(sparks.gameObject, sparks.main.duration + sparks.main.startLifetime.constantMax + 0.1f);
        }

        private static void PlaySpatial(AudioClip clip, Vector2 point, float volume, float near, float far)
        {
            // Together already relays these effects explicitly. The clip overload keeps one local source.
            var source = Sound.Play(clip, point, false, false, volume: volume, noReverb: true);
            if (source == null) return;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = near;
            source.maxDistance = far;
            source.spread = 130f;
        }

        private static AudioClip MakeFootstep(int variant)
        {
            const int rate = 22050;
            var samples = new float[rate * 18 / 100];
            var noise = new System.Random(4126 + variant);
            for (int i = 0; i < samples.Length; i++)
            {
                float time = (float)i / rate;
                float shaft = 2f * Mathf.PI * ((118f + 8f * variant) * time + 720f * time * time);
                float motor = .24f * Mathf.Sin(shaft) + .11f * Mathf.Sin(shaft * 3f);
                float detent = Mathf.Exp(-10f * Mathf.Repeat(shaft * (3f / (2f * Mathf.PI)), 1f));
                float travel = Mathf.Clamp01(time * 125f) * (1f - Mathf.SmoothStep(.0f, 1f, Mathf.InverseLerp(.067f, .11f, time)));
                float white = (float)(noise.NextDouble() * 2.0 - 1.0);
                float latchTime = Mathf.Max(0f, time - (.073f + .003f * variant));
                float latch = Mathf.Clamp01(latchTime * 1050f) * Mathf.Exp(-52f * latchTime) *
                    (.53f * Mathf.Sin(2f * Mathf.PI * 248f * latchTime) + .21f * Mathf.Sin(2f * Mathf.PI * 731f * latchTime) +
                    .34f * white * Mathf.Exp(-130f * latchTime));
                samples[i] = travel * (motor + detent * .16f * white) + latch;
            }
            var clip = AudioClip.Create("Mini War Robot Footstep " + variant, samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        internal static void DropLoot(Vector2 point, bool buckshot, int rounds)
        {
            if (NetSync.IsClient) return;
            int scrap = Random.Range(1, 3);
            for (int i = 0; i < scrap; i++) Scatter("scrapmetal", point);
            Scatter("circuitboard", point);
            string ammo = buckshot ? "12gauge" : "9mmround";
            for (int i = 0; i < Mathf.Clamp(rounds, 0, 5); i++) Scatter(ammo, point);
        }

        private static void Scatter(string id, Vector2 point)
        {
            Drop(id, point, new Vector2(Random.Range(-2.5f, 2.5f), Random.Range(1.5f, 3f)));
        }

        private static void Drop(string id, Vector2 point, Vector2 velocity)
        {
            var item = Utils.Create(id, point, Random.Range(0f, 360f));
            item.GetComponent<Item>().SetCondition(1f);
            if (item.TryGetComponent<Rigidbody2D>(out var body))
            {
                body.velocity = velocity;
                body.angularVelocity = Random.Range(-250f, 250f);
            }
        }
    }
}
