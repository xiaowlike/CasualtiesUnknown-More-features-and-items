using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal sealed class SprayMistView : MonoBehaviour
    {
        private static Material mistMaterial;
        private static Sprite mistSprite;

        private SprayPlume plume;
        private Color32 liquid;
        private ParticleSystem.Particle[] frame;
        private ParticleSystem particles;

        internal static void Show(SprayPlume plume, Color32 color, int layer, int order)
        {
            var cloud = new GameObject("Spray bottle mist");
            cloud.transform.position = plume.Origin;
            cloud.AddComponent<SprayMistView>().Initialize(plume, color, layer, order);
        }

        private void Initialize(SprayPlume trajectory, Color32 color, int layer, int order)
        {
            plume = trajectory;
            liquid = color;
            frame = new ParticleSystem.Particle[plume.Count];
            if (mistMaterial == null)
            {
                var shower = Resources.Load<GameObject>("lifepodshower");
                var showerMist = shower != null ? shower.GetComponentInChildren<ParticleSystem>(true) : null;
                if (showerMist != null)
                {
                    mistMaterial = showerMist.GetComponent<ParticleSystemRenderer>()?.sharedMaterial;
                    var showerSheet = showerMist.textureSheetAnimation;
                    if (showerSheet.enabled && showerSheet.spriteCount > 0) mistSprite = showerSheet.GetSprite(0);
                }
            }

            particles = gameObject.AddComponent<ParticleSystem>();
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = particles.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = plume.Count;
            var emission = particles.emission;
            emission.enabled = false;
            if (mistSprite != null)
            {
                var sheet = particles.textureSheetAnimation;
                sheet.enabled = true;
                sheet.mode = ParticleSystemAnimationMode.Sprites;
                sheet.AddSprite(mistSprite);
            }
            var renderer = GetComponent<ParticleSystemRenderer>();
            if (mistMaterial != null) renderer.sharedMaterial = mistMaterial;
            renderer.sortingLayerID = layer;
            renderer.sortingOrder = order;
            particles.Play(false);
            particles.Pause(false);
            Draw(0f);
        }

        private void Update()
        {
            float elapsed = Time.time - plume.Start;
            if (elapsed >= SprayPlume.Lifetime) Destroy(gameObject);
            else Draw(elapsed);
        }

        private void Draw(float elapsed)
        {
            for (int i = 0; i < plume.Count; i++)
            {
                var puff = plume.At(i, elapsed);
                Color tint = Color.Lerp(liquid, Color.white, puff.Tint);
                tint.a = puff.Visible ? Mathf.Max(puff.Opacity, 1f / 255f) : 0f;
                frame[i] = new ParticleSystem.Particle
                {
                    position = puff.Center - plume.Origin,
                    startSize = puff.Diameter,
                    startColor = tint,
                    rotation = puff.Rotation,
                    startLifetime = 1f,
                    remainingLifetime = 1f,
                    randomSeed = (uint)i + 1,
                };
            }
            particles.SetParticles(frame, frame.Length);
        }
    }
}
