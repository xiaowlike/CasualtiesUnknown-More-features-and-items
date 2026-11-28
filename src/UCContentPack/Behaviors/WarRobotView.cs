using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Part = UCContentPack.Behaviors.WarRobotArt.Part;

namespace UCContentPack.Behaviors
{
    // Place this transform at the feet. The body never flips: only the turret projection changes handedness.
    internal sealed class WarRobotView : MonoBehaviour
    {
        private const float TurnSeconds = 0.52f;
        private const float AntennaHaloScale = .78f;
        private readonly Transform[] hips = new Transform[4];
        private readonly Transform[] knees = new Transform[4];
        private readonly List<SpriteRenderer> bodyParts = new List<SpriteRenderer>(12);
        private static Material laserMaterial;
        private static Light2D spikeLight;
        private static readonly System.Reflection.FieldInfo LightLayers = AccessTools.Field(typeof(Light2D), "m_ApplyToSortingLayers");
        private Material surfaceMaterial;
        private Transform carriage, mount, side, endFace, cap;
        private SpriteRenderer redLamp, endLamp, loaderLamp;
        private SpriteRenderer dot;
        private Light2D antennaLight, loaderLight;
        private LineRenderer beam;
        private float yaw, elevation, stride, stepWeight, reloadLampTime, restLampTime;
        private bool hasFacing, built, wasResting, wasReloading, highlighted;
        private int lastHoverFrame;

        internal Vector2 Pivot => PointAt(WarRobotArt.Bore);
        internal Vector2 Muzzle => PointAt(WarRobotArt.BarrelTip);
        internal Vector2 EjectionPort => PointAt(WarRobotArt.YellowPort);
        internal Vector2 BarrelDirection
        {
            get
            {
                Vector2 axis = Muzzle - Pivot;
                return axis.sqrMagnitude > 0.000001f ? axis.normalized : Vector2.zero;
            }
        }

        private Vector2 PointAt(Vector2 point) => side != null
            ? (Vector2)side.TransformPoint(WarRobotArt.Offset(point, WarRobotArt.Swivel))
            : (Vector2)transform.TransformPoint(WarRobotArt.ModelScale * WarRobotArt.Offset(point, WarRobotArt.Feet));

        private void Awake()
        {
            if (!WarRobotArt.Load()) return;
            var reference = GetComponentInParent<SpriteRenderer>();
            surfaceMaterial = reference != null ? reference.sharedMaterial : null;
            int layer = reference != null ? reference.sortingLayerID : 0;
            int order = reference != null ? reference.sortingOrder : 1;
            carriage = Child(transform, "Chassis");
            carriage.localScale = Vector3.one * WarRobotArt.ModelScale;
            Paint(carriage, Part.Hull, layer, order + 2);
            loaderLamp = Paint(carriage, Part.LoaderLamp, layer, order + 4);
            for (int i = 0; i < 4; i++)
            {
                int hipPart = (int)Part.LeftHip + i * 2;
                int depth = i == 0 || i == 2 ? 3 : 0;
                hips[i] = Child(carriage, ((Part)hipPart).ToString());
                hips[i].localPosition = WarRobotArt.Offset(WarRobotArt.Hips[i], WarRobotArt.Feet);
                Paint(hips[i], (Part)hipPart, layer, order + depth);
                knees[i] = Child(hips[i], ((Part)(hipPart + 1)).ToString());
                knees[i].localPosition = WarRobotArt.Offset(WarRobotArt.Knees[i], WarRobotArt.Hips[i]);
                Paint(knees[i], (Part)(hipPart + 1), layer, order + depth);
            }

            mount = Child(carriage, "Turret bearing");
            mount.localPosition = WarRobotArt.Offset(WarRobotArt.Swivel, WarRobotArt.Feet);
            side = Child(mount, "Turret side");
            Paint(side, Part.Turret, layer, order + 5);
            redLamp = Paint(side, Part.AntennaLamp, layer, order + 7);
            endFace = Child(mount, "Turret front");
            Paint(endFace, Part.Front, layer, order + 6);
            endLamp = Paint(endFace, Part.FrontLamp, layer, order + 8);
            cap = Child(mount, "Muzzle rim");
            Paint(cap, Part.MuzzleFace, layer, order + 8);
            endFace.localScale = cap.localScale = new Vector3(0f, 1f, 1f);
            MakeBeam(layer, order + 9);
            dot = MakeDot(transform, "Red targeting dot", layer, order + 10, 1f);
            dot.enabled = false;
            if (spikeLight == null)
                spikeLight = Resources.Load<GameObject>("spikestabber")?.GetComponent<Light2D>();
            float antennaRadius = (spikeLight != null ? spikeLight.pointLightOuterRadius : 20f) * AntennaHaloScale;
            antennaLight = MakeLight("Antenna light", spikeLight != null ? spikeLight.color : Color.red, antennaRadius);
            loaderLight = MakeLight("Reload light", new Color(1f, .96f, .9f), .7f);
            built = true;
        }

        private Light2D MakeLight(string name, Color color, float radius)
        {
            var go = Child(transform, name).gameObject;
            go.SetActive(false);
            var light = go.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = color;
            light.intensity = spikeLight != null ? spikeLight.intensity : .25f;
            light.blendStyleIndex = spikeLight != null ? spikeLight.blendStyleIndex : 0;
            light.falloffIntensity = spikeLight != null ? spikeLight.falloffIntensity : 1f;
            light.pointLightOuterRadius = radius;
            light.pointLightInnerRadius = 0f;
            light.pointLightInnerAngle = spikeLight != null ? spikeLight.pointLightInnerAngle : 360f;
            light.pointLightOuterAngle = spikeLight != null ? spikeLight.pointLightOuterAngle : 360f;
            light.shadowsEnabled = false;
            if (spikeLight != null)
            {
                light.overlapOperation = spikeLight.overlapOperation;
                light.lightOrder = spikeLight.lightOrder;
            }
            // The trap uses volumetric light as well as surface lighting. This is the
            // soft halo visible in dark air around the pixel rather than only on walls.
            light.volumeIntensity = spikeLight != null ? spikeLight.volumeIntensity : .4f;
            light.volumeIntensityEnabled = true;
            var layers = spikeLight != null ? LightLayers?.GetValue(spikeLight) : null;
            if (layers != null) LightLayers.SetValue(light, layers);
            light.enabled = false;
            go.SetActive(true);
            return light;
        }

        internal void MarkHovered()
        {
            lastHoverFrame = Time.frameCount;
            Highlight(true);
        }

        private void LateUpdate()
        {
            if (highlighted && lastHoverFrame < Time.frameCount) Highlight(false);
        }

        private void Highlight(bool active)
        {
            if (active == highlighted || laserMaterial == null) return;
            highlighted = active;
            foreach (var part in bodyParts)
                part.sharedMaterial = active ? laserMaterial : surfaceMaterial;
        }

        internal void Pose(int facing, Vector2 aimDirection, bool walking, bool resting,
            bool reloading, bool showLaser, Vector2 laserEnd, float dt)
        {
            if (!built) return;
            float targetYaw = facing < 0 ? 0f : 1f;
            yaw = hasFacing ? Mathf.MoveTowards(yaw, targetYaw, dt / TurnSeconds) : targetYaw;
            hasFacing = true;
            // The slender side projection and the front plate exchange width as the turret swivels past head-on.
            float profile = Mathf.Cos(yaw * Mathf.PI);
            float front = yaw <= 0f || yaw >= 1f ? 0f : Mathf.Sin(yaw * Mathf.PI);
            side.localScale = new Vector3(profile, 1f, 1f);
            endFace.localScale = cap.localScale = new Vector3(front, 1f, 1f);
            Vector3 tip = WarRobotArt.Offset(WarRobotArt.BarrelTip, WarRobotArt.Swivel);
            cap.localPosition = new Vector3(tip.x * profile, tip.y, 0f);

            float goal = resting ? -13f : reloading ? -19f :
                Mathf.Atan2(aimDirection.y, Mathf.Abs(aimDirection.x)) * Mathf.Rad2Deg;
            elevation = showLaser && !resting && !reloading ? goal : Mathf.MoveTowards(elevation, goal, 95f * dt);
            mount.localRotation = Quaternion.Euler(0f, 0f, -profile * elevation);
            Walk(facing, walking, dt);

            restLampTime = resting && wasResting ? restLampTime + dt : 0f;
            reloadLampTime = reloading && wasReloading ? reloadLampTime + dt : 0f;
            wasResting = resting;
            wasReloading = reloading;
            bool redOn = !resting || Mathf.Repeat(restLampTime, 1.55f) < .78f;
            bool whiteOn = reloading && Mathf.Repeat(reloadLampTime, .46f) < .23f;
            float red = redOn ? 1f : .17f;
            redLamp.color = endLamp.color = new Color(red, red, red, 1f);
            Vector3 sideLamp = side.TransformPoint(WarRobotArt.Offset(WarRobotArt.SideLampCenter, WarRobotArt.Swivel));
            Vector3 frontLamp = endFace.TransformPoint(WarRobotArt.Offset(WarRobotArt.FrontLampCenter, WarRobotArt.Swivel));
            antennaLight.transform.position = Vector3.Lerp(sideLamp, frontLamp, front);
            antennaLight.enabled = redOn;
            loaderLight.enabled = whiteOn;
            loaderLight.transform.position = carriage.TransformPoint(WarRobotArt.Offset(new Vector2(29.5f, 22.5f), WarRobotArt.Feet));
            float white = whiteOn ? 1f : .3f;
            loaderLamp.color = new Color(white, white, white, 1f);
            bool visible = showLaser && !resting && !reloading;
            dot.enabled = visible;
            if (visible) dot.transform.position = new Vector3(laserEnd.x, laserEnd.y, transform.position.z);
            if (beam != null)
            {
                beam.enabled = visible;
                if (beam.enabled)
                {
                    Vector2 muzzle = Muzzle;
                    beam.SetPosition(0, Vector2.Dot(laserEnd - muzzle, BarrelDirection) >= 0f ? muzzle : Pivot);
                    beam.SetPosition(1, laserEnd);
                }
            }
        }

        private void Walk(int facing, bool walking, float dt)
        {
            stepWeight = Mathf.MoveTowards(stepWeight, walking ? 1f : 0f, 8f * dt);
            if (walking) stride = Mathf.Repeat(stride + dt * 9.5f * facing, 2f * Mathf.PI);
            for (int i = 0; i < hips.Length; i++)
            {
                // Diagonally opposite pairs alternate support and swing. Knee flexion lifts the airborne foot.
                float phase = stride + (i == 1 || i == 2 ? Mathf.PI : 0f) + (i >= 2 ? 0.13f : 0f);
                float step = Mathf.Sin(phase);
                float lift = Mathf.Max(0f, Mathf.Cos(phase) * facing);
                float bend = i < 2 ? -1f : 1f;
                hips[i].localRotation = Quaternion.Euler(0f, 0f, (13f * step + bend * 8f * lift) * stepWeight);
                knees[i].localRotation = Quaternion.Euler(0f, 0f, (7f * step - bend * 23f * lift) * stepWeight);
            }
        }

        private static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.layer = parent.gameObject.layer;
            child.transform.SetParent(parent, false);
            return child.transform;
        }

        private SpriteRenderer Paint(Transform parent, Part part, int layer, int order)
        {
            var renderer = Child(parent, part + " pixels").gameObject.AddComponent<SpriteRenderer>();
            renderer.sprite = WarRobotArt.Get(part);
            if (surfaceMaterial != null && part != Part.AntennaLamp && part != Part.FrontLamp && part != Part.LoaderLamp)
            {
                renderer.sharedMaterial = surfaceMaterial;
                bodyParts.Add(renderer);
            }
            renderer.sortingLayerID = layer;
            renderer.sortingOrder = order;
            return renderer;
        }

        private void MakeBeam(int layer, int order)
        {
            if (laserMaterial == null)
            {
                var shader = Shader.Find("Sprites/Default");
                if (shader == null) return;
                laserMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            beam = Child(transform, "Red targeting laser").gameObject.AddComponent<LineRenderer>();
            beam.enabled = false;
            beam.useWorldSpace = true;
            beam.sharedMaterial = laserMaterial;
            beam.sortingLayerID = layer;
            beam.sortingOrder = order;
            beam.widthMultiplier = 0.15f;
            beam.startColor = new Color32(255, 53, 42, 230);
            beam.endColor = new Color32(255, 43, 34, 224);
            beam.positionCount = 2;
        }

        private static SpriteRenderer MakeDot(Transform parent, string name, int layer, int order, float scale)
        {
            var renderer = Child(parent, name).gameObject.AddComponent<SpriteRenderer>();
            renderer.transform.localScale = Vector3.one * scale;
            renderer.sprite = WarRobotArt.LightDot;
            renderer.sortingLayerID = layer;
            renderer.sortingOrder = order;
            return renderer;
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "HandleBuildingHover")]
    internal static class RobotBuildingHover
    {
        private static void Postfix(BuildingEntity __0, SpriteRenderer ___hoverSquare)
        {
            if (__0.id != MiniRobotWorld.Id) return;
            ___hoverSquare.enabled = false;
            if (__0.TryGetComponent<WarRobotView>(out var view)) view.MarkHovered();
        }
    }
}
