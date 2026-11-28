using UnityEngine;

namespace UCContentPack.Behaviors
{
    // Rendering and contact queries both sample this trajectory in world space.
    internal sealed class SprayPlume
    {
        internal const float Lifetime = 6f;
        internal const float FadeSeconds = 0.4f;
        internal const int MaxPuffs = 13;
        private const int MinPuffs = 10;
        private const float JetSeconds = 0.55f;
        private const float ExpansionRate = 0.40f;
        private static readonly System.Random Seeds = new();
        private static readonly int Walls = LayerMask.GetMask("Ground");
        private readonly Puff[] puffs;

        internal Vector2 Origin { get; }
        internal float Start { get; } = Time.time;
        internal int Count => puffs.Length;
        internal float End => Start + Lifetime;

        private struct Puff
        {
            internal Vector2 EndOffset, Drift, Eddy;
            internal float Delay, Size, Spin, Phase, Frequency, Tint, Opacity;
        }

        internal readonly struct Sample
        {
            internal readonly Vector2 Center;
            internal readonly float Diameter, Rotation, Tint, Opacity;
            internal float Radius => Diameter * 0.5f;
            internal bool Visible => Opacity > 0f;

            internal Sample(Vector2 center, float diameter, float rotation, float tint, float opacity)
            {
                Center = center;
                Diameter = diameter;
                Rotation = rotation;
                Tint = tint;
                Opacity = opacity;
            }
        }

        internal static int NewSeed() => Seeds.Next(1, int.MaxValue);

        internal SprayPlume(Vector2 origin, Vector2 direction, int seed)
        {
            Origin = origin;
            var random = new System.Random(seed);
            puffs = new Puff[random.Next(MinPuffs, MaxPuffs + 1)];
            Vector2 side = Vector2.Perpendicular(direction);
            for (int i = 0; i < puffs.Length; i++)
            {
                float spread = i == 0 ? 0f : (i % 2 == 1 ? -1f : 1f) * Between(random, 0.13f, 0.42f);
                float depth = i == 0 ? 10.4f : Mathf.Lerp(1.7f, 10.6f, (i - 1f) / (puffs.Length - 2));
                Vector2 heading = (direction + side * spread).normalized;
                Vector2 end = Clip(origin, origin + heading * depth) - origin;
                float windAngle = Between(random, 0f, 2f * Mathf.PI);
                Vector2 wind = new Vector2(Mathf.Cos(windAngle), Mathf.Sin(windAngle));
                puffs[i] = new Puff
                {
                    EndOffset = end,
                    Drift = direction * Between(random, 0.58f, 0.80f) + wind * Between(random, 0.10f, 0.34f),
                    Eddy = Vector2.Perpendicular(wind) * Between(random, 0.07f, 0.19f),
                    Delay = i == 0 ? 0f : Between(random, 0.01f, 0.11f),
                    Size = Between(random, 2.8f, 4.2f),
                    Spin = Between(random, -32f, 32f),
                    Phase = Between(random, 0f, 2f * Mathf.PI),
                    Frequency = Between(random, 0.95f, 2.45f),
                    Tint = Between(random, 0.11f, 0.35f),
                    Opacity = Between(random, 0.64f, 0.86f),
                };
            }
        }

        internal Sample At(int index, float elapsed)
        {
            Puff puff = puffs[index];
            float age = Mathf.Max(0f, elapsed - puff.Delay);
            float jet = 1f - Mathf.Pow(1f - Mathf.Clamp01(age / JetSeconds), 2f);
            float expansion = 1f - Mathf.Exp(-age * ExpansionRate);
            Vector2 center = Origin + puff.EndOffset * jet;
            float driftAge = Mathf.Max(0f, age - 0.17f);
            float swirl = Mathf.Sin(puff.Phase + driftAge * puff.Frequency) - Mathf.Sin(puff.Phase);
            center = Clip(center, center + puff.Drift * driftAge + puff.Eddy * swirl);
            float remainingFade = Mathf.Clamp01((Lifetime - elapsed) / FadeSeconds);
            float fade = remainingFade * remainingFade * (3f - 2f * remainingFade);
            float opacity = puff.Opacity * Mathf.Lerp(1f, 0.78f, expansion) * fade * Mathf.Clamp01(age / 0.12f);
            float diameter = puff.Size * (0.16f + 0.32f * jet + 0.57f * expansion);
            return new Sample(center, diameter, puff.Spin * age, puff.Tint, opacity);
        }

        internal static bool Reaches(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            return delta.sqrMagnitude < 0.0001f || Physics2D.Raycast(from, delta.normalized, delta.magnitude, Walls).collider == null;
        }

        private static Vector2 Clip(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            if (delta.sqrMagnitude < 0.0001f) return to;
            Vector2 direction = delta.normalized;
            var hit = Physics2D.Raycast(from, direction, delta.magnitude, Walls);
            return hit.collider == null ? to : from + direction * Mathf.Max(0f, hit.distance - 0.06f);
        }

        private static float Between(System.Random random, float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
    }
}
