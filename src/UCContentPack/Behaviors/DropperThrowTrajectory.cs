using HarmonyLib;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    [HarmonyPatch(typeof(PlayerCamera), "HandleThrowLine")]
    internal static class DropperThrowTrajectory
    {
        private const float AirDrag = 0.02f;
        private const float WindDriftStrength = 0.35f;
        private const float LaunchClearance = 0.18f;

        private static bool Prefix(PlayerCamera __instance)
        {
            Body body = __instance.body;
            Item held = body != null ? TetherHandRelease.HandItem(body, body.handSlot) : null;
            if (!RaisedThrowPose.IsDropper(held)) return true;

            LineRenderer line = __instance.throwRenderer;
            if (line == null) return false;
            line.enabled = __instance.timeHeldThrow >= DropperThrowCharge.DropThreshold;
            if (!line.enabled || line.positionCount == 0) return false;

            float power = Mathf.Clamp01(__instance.timeHeldThrow * 2f);
            Vector2 grip = RaisedThrowPose.Grip(body, held, body.handSlot, useDrawnPose: true);
            Vector2 velocity = ThrowableStalactiteItem.BoostLaunch(VelocityFromAim(body, held, grip, power), power);
            Vector2 release = ReleasePosition(grip, velocity);
            Draw(line, release, velocity, held.rb);
            return false;
        }

        internal static Vector2 VelocityFromAim(Body body, Item item, Vector2 grip, float power)
        {
            Vector2 aim = BoomerangFlightSync.AimAt(grip, body.targetLookPos, body.isRight);
            return BoomerangFlightSync.ThrowVelocityInDirection(body, item, aim, power);
        }

        internal static Vector2 ReleasePosition(Vector2 grip, Vector2 velocity) =>
            velocity.sqrMagnitude > 0.25f ? grip + velocity.normalized * LaunchClearance : grip;

        // Sample wind at the same launch point in the aim line and in the actual flight.
        internal static float WindSeed(Vector2 release) => Mathf.Repeat(release.x * 0.137f + release.y * 0.167f, 100f);

        internal static Vector2 AirborneVelocity(Vector2 velocity, float elapsed, float delta, float windSeed)
        {
            if (velocity.sqrMagnitude <= 6.25f) return velocity;
            Vector2 dir = velocity.normalized;
            Vector2 side = new Vector2(-dir.y, dir.x);
            float noise = (Mathf.PerlinNoise(windSeed, elapsed * 2.8f) - 0.5f) * 2f;
            return velocity + (-velocity * AirDrag + side * (noise * WindDriftStrength)) * delta;
        }

        private static void Draw(LineRenderer line, Vector2 release, Vector2 velocity, Rigidbody2D body)
        {
            float delta = Time.fixedDeltaTime;
            float gravityScale = body != null && body.gravityScale > 0.01f ? body.gravityScale : 1f;
            Vector2 gravity = Physics2D.gravity * (gravityScale * delta);
            float damping = body != null ? 1f / (1f + body.drag * delta) : 1f;
            float windSeed = WindSeed(release);
            Vector2 position = release;
            line.SetPosition(0, position);
            for (int i = 1; i < line.positionCount; i++)
            {
                velocity = (AirborneVelocity(velocity, i * delta, delta, windSeed) + gravity) * damping;
                position += velocity * delta;
                line.SetPosition(i, position);
            }
        }
    }
}
